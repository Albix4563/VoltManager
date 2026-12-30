using System.Globalization;
using System.IO;
using System.Text.Json;
using VoltManager.Models;
using VoltManager.Host;

namespace VoltManager.Features.Settings;

internal sealed class SettingsStore(string path, Action<string, string, string> replaceFile)
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private bool _mainKnownGood;
    private bool _backupKnownGood;
    private string BackupPath => path + ".bak";

    internal AppSettings Load(out bool needsThemeMigrationSave)
    {
        needsThemeMigrationSave = false;
        SettingsLoadResult main = TryLoadSettings(path, out AppSettings? loaded, out bool needsMigration, out Exception? error);
        if (main == SettingsLoadResult.Loaded)
        {
            _mainKnownGood = true;
            needsThemeMigrationSave = needsMigration;
            SettingsLoadResult backupStatus = TryLoadSettings(BackupPath, out _, out _, out _, retryTransient: false);
            _backupKnownGood = backupStatus == SettingsLoadResult.Loaded;
            if (backupStatus is SettingsLoadResult.Missing or SettingsLoadResult.Corrupt)
                RefreshBackupFromKnownGoodMain();
            return loaded!;
        }

        // A locked file (antivirus, sync client) is not corruption: never quarantine
        // or overwrite it, it may be newer than the backup.
        bool mainUnreadable = main == SettingsLoadResult.Unreadable;
        if (main != SettingsLoadResult.Missing)
        {
            Logger.Error("Failed to load settings from " + path + "; trying last-known-good backup.", error ?? new InvalidDataException("Invalid settings file."));
            if (!mainUnreadable)
                BackupCorruptSettings();
        }

        if (TryLoadSettings(BackupPath, out AppSettings? backup, out bool backupNeedsMigration, out _) == SettingsLoadResult.Loaded)
        {
            _backupKnownGood = true;
            Logger.Warn("Loaded settings from last-known-good backup: " + BackupPath);
            if (mainUnreadable)
                return backup!;
            needsThemeMigrationSave = backupNeedsMigration;
            RestoreMainFromBackup();
            return backup!;
        }

        return new AppSettings().Normalize();
    }

    internal enum SettingsLoadResult { Loaded, Missing, Corrupt, Unreadable }

    private static readonly TimeSpan[] TransientReadRetryDelays =
    [
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(150),
        TimeSpan.FromMilliseconds(300),
    ];

    private static SettingsLoadResult TryLoadSettings(
        string path,
        out AppSettings? settings,
        out bool needsThemeMigration,
        out Exception? error,
        bool retryTransient = true)
    {
        settings = null;
        needsThemeMigration = false;
        error = null;
        if (!File.Exists(path)) return SettingsLoadResult.Missing;

        string json;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                json = File.ReadAllText(path);
                break;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return SettingsLoadResult.Missing;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!retryTransient || attempt >= TransientReadRetryDelays.Length)
                {
                    error = ex;
                    return SettingsLoadResult.Unreadable;
                }
                Thread.Sleep(TransientReadRetryDelays[attempt]);
            }
        }

        try
        {
            needsThemeMigration = InspectThemeMigration(json);
            settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)
                ?? throw new JsonException("Settings payload deserialized to null.");
            settings = settings.Normalize();
            return SettingsLoadResult.Loaded;
        }
        catch (Exception ex)
        {
            error = ex;
            settings = null;
            needsThemeMigration = false;
            return SettingsLoadResult.Corrupt;
        }
    }

    private void BackupCorruptSettings()
    {
        try
        {
            if (!File.Exists(path)) return;
            var backup = path + ".corrupt";
            File.Copy(path, backup, overwrite: true);
            Logger.Warn("Backed up unreadable settings to " + backup);
        }
        catch (Exception ex)
        {
            // Best-effort: a failed backup must not block startup.
            Logger.Warn("Could not back up corrupt settings: " + ex.Message);
        }
    }

    private void RefreshBackupFromKnownGoodMain()
    {
        if (!_mainKnownGood || !File.Exists(path)) return;
        if (TryCopyAtomically(path, BackupPath))
            _backupKnownGood = true;
    }

    private void RestoreMainFromBackup()
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string restore = path + ".restore.tmp";
            File.Copy(BackupPath, restore, overwrite: true);
            File.Move(restore, path, overwrite: true);
            _mainKnownGood = true;
        }
        catch (Exception ex)
        {
            _mainKnownGood = false;
            Logger.Warn("Could not restore settings from backup: " + ex.Message);
        }
    }

    private static bool InspectThemeMigration(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return true;

        var root = document.RootElement;
        bool hasLegacyTheme = root.TryGetProperty("theme", out _)
            || root.TryGetProperty("customThemeColor", out _);
        bool hasThemeColor = root.TryGetProperty("themeColor", out var themeColorElement);
        bool validThemeColor = hasThemeColor
            && themeColorElement.ValueKind == JsonValueKind.String
            && AppThemeColorExtensions.TryParse(themeColorElement.GetString(), out _);

        return hasLegacyTheme || !validThemeColor;
    }

    internal const string ImportBackupFolder = VoltManagerArtifacts.SettingsImportBackupDirectoryName;

    internal string BackUpBeforeImport(AppSettings previous, CancellationToken cancellationToken)
    {
        // Keep the previous settings independently of the rotating recovery .bak.
        string? temporary = null;
        bool stagingCreated = false;
        try
        {
            string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ImportBackupFolder);
            Directory.CreateDirectory(folder);
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
            string backup = Path.Combine(folder, $"settings-before-import-{stamp}-{Guid.NewGuid():N}.json");
            temporary = backup + ".tmp";
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(previous, JsonOptions);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stagingCreated = true;
                stream.Write(json);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, backup);
            return backup;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SettingsImportBackupException(ex);
        }
        finally
        {
            if (stagingCreated)
            {
                try { File.Delete(temporary!); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Logger.Warn("Could not remove temporary settings import backup: " + ex.Message);
                }
            }
        }
    }

    internal void Persist(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        bool hadKnownGoodMain = _mainKnownGood && File.Exists(path);
        if (hadKnownGoodMain)
        {
            try
            {
                replaceFile(tmp, path, BackupPath);
                _mainKnownGood = true;
                _backupKnownGood = true;
                return;
            }
            catch (Exception ex)
            {
                Logger.Warn("Atomic settings replace unavailable; using copy/move fallback: " + ex.Message);
                if (TryCopyAtomically(path, BackupPath))
                    _backupKnownGood = true;
            }
        }

        File.Move(tmp, path, overwrite: true);
        _mainKnownGood = true;
        if (!_backupKnownGood && TryCopyAtomically(path, BackupPath))
            _backupKnownGood = true;
    }

    private static bool TryCopyAtomically(string source, string destination)
    {
        string temporary = destination + ".tmp";
        try
        {
            File.Copy(source, temporary, overwrite: true);
            File.Move(temporary, destination, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { /* best-effort: temporary settings cleanup must not mask save failure. */ }
            Logger.Warn("Could not refresh settings backup: " + ex.Message);
            return false;
        }
    }
}

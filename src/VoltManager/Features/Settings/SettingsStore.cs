using System.Globalization;
using System.IO;
using System.Text;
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
    private bool _backupNeedsPreservation;
    private Guid? _backupRecoveryMarker;
    private string BackupPath => path + ".bak";

    internal AppSettings Load(out bool needsThemeMigrationSave)
    {
        needsThemeMigrationSave = false;
        SettingsLoadResult main = TryLoadSettings(path, out AppSettings? loaded, out bool needsMigration, out Exception? error);
        if (main == SettingsLoadResult.Loaded)
        {
            _mainKnownGood = true;
            SettingsLoadResult backupStatus = ReadBackup(out _, out _, retryTransient: false);
            // Do not turn a locked backup into a failing save from the constructor.
            needsThemeMigrationSave = needsMigration && !_backupNeedsPreservation;
            if (!_backupNeedsPreservation && backupStatus is (SettingsLoadResult.Missing or SettingsLoadResult.Corrupt))
                RefreshBackupFromKnownGoodMain();
            return loaded!;
        }

        // A locked file (antivirus, sync client) is not corruption. Keep it
        // untouched at startup; a later commit must preserve what it displaces.
        if (main != SettingsLoadResult.Missing)
        {
            Logger.Error("Failed to load settings from " + path + "; trying last-known-good backup.", error ?? new InvalidDataException("Invalid settings file."));
            if (main == SettingsLoadResult.Corrupt)
                BackupCorruptSettings();
        }

        if (ReadBackup(out AppSettings? backup, out bool backupNeedsMigration) == SettingsLoadResult.Loaded)
        {
            Logger.Warn("Loaded settings from last-known-good backup: " + BackupPath);
            if (main != SettingsLoadResult.Unreadable && RestoreMainFromBackup())
                needsThemeMigrationSave = backupNeedsMigration && !_backupNeedsPreservation;
            return backup!;
        }

        return new AppSettings().Normalize();
    }

    private SettingsLoadResult ReadBackup(out AppSettings? backup, out bool needsMigration, bool retryTransient = true)
    {
        SettingsLoadResult result = TryLoadSettings(BackupPath, out backup, out needsMigration, out _, retryTransient);
        _backupKnownGood = result == SettingsLoadResult.Loaded;
        _backupNeedsPreservation = result == SettingsLoadResult.Unreadable;
        try
        {
            _backupRecoveryMarker = ReadBackupRecoveryMarker();
            _backupNeedsPreservation |= _backupRecoveryMarker != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An inaccessible marker is not evidence that protection was never set.
            _backupNeedsPreservation = true;
            Logger.Warn("Could not read settings backup recovery marker: " + ex.Message);
        }
        return result;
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

    private bool RestoreMainFromBackup()
    {
        try
        {
            CommitUnconfirmedMain(stream =>
            {
                using var backup = File.OpenRead(BackupPath);
                backup.CopyTo(stream);
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Logger.Warn("Could not restore settings from backup: " + ex.Message);
            return false;
        }
    }

    private void CommitUnconfirmedMain(Action<Stream> stage)
        => WithStagedFile("recovery", stage, temporary =>
        {
            try
            {
                // A main may have appeared since Load, even when it was missing then.
                File.Move(temporary, path, overwrite: false);
            }
            catch (IOException)
            {
                // Capture the exact file replaced, not a copy taken before another
                // writer could change it. Never fall back to an unprotected overwrite.
                string recovery = CreateBackupPath("before-recovery");
                replaceFile(temporary, path, recovery);
                Logger.Warn("Preserved previous settings in recovery backup: " + recovery);
            }

            _mainKnownGood = true;
        });

    private void CommitWithUnreadBackup(AppSettings settings)
        => WithStagedFile("recovery", stream => JsonSerializer.Serialize(stream, settings, JsonOptions), temporary =>
        {
            bool rotated = false;
            WithStagedFile("recovery-backup", stream =>
            {
                using var main = File.OpenRead(path);
                main.CopyTo(stream);
            }, stagedBackup => rotated = TryRotateUnreadBackup(stagedBackup));

            if (!rotated)
            {
                // A blocked .bak can stay in place. Commit only if the previous
                // main is saved by the same replacement; keep .bak pending.
                Guid marker = EnsureBackupRecoveryMarker();
                string recovery = Path.Combine(SettingsBackupFolder, $"settings-before-recovery-main-{marker:N}.json");
                replaceFile(temporary, path, recovery);
                return;
            }

            // The previous main is already in .bak. Do not have File.Replace
            // write to .bak again: another writer might have made a new backup.
            File.Move(temporary, path, overwrite: true);
        });

    private bool TryRotateUnreadBackup(string stagedBackup)
    {
        try
        {
            File.Move(stagedBackup, BackupPath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string? archived = null;
            try
            {
                // Preserve the actual backup being displaced before committing the main.
                FileAttributes attributes = File.GetAttributes(BackupPath);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new IOException("The unread settings backup is not a regular file.");

                string recovery = CreateBackupPath("before-recovery-backup");
                File.Move(BackupPath, recovery, overwrite: false);
                archived = recovery;
            }
            catch (FileNotFoundException)
            {
                // It disappeared after the first move attempt. Still never overwrite.
            }
            catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException)
            {
                Logger.Warn("Settings backup rotation deferred: " + backupError.Message);
                return false;
            }
            if (archived != null)
                Logger.Warn("Preserved unread settings backup in recovery backup: " + archived);

            // If another writer placed a backup here, this fails without changing
            // either the new backup or the main. Keep the pending protection for a retry.
            File.Move(stagedBackup, BackupPath, overwrite: false);
        }

        ConfirmBackupRotation();
        return true;
    }

    private void WithStagedFile(string purpose, Action<Stream> stage, Action<string> commit)
    {
        string temporary = path + $".{purpose}-{Guid.NewGuid():N}.tmp";
        bool stagingCreated = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stagingCreated = true;
                stage(stream);
                stream.Flush(flushToDisk: true);
            }
            commit(temporary);
        }
        finally
        {
            if (stagingCreated)
                DeleteTemporaryFile(temporary);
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

    // This profile directory also survives uninstall when the user keeps data.
    private string SettingsBackupFolder => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ImportBackupFolder);
    private string BackupRecoveryMarkerPath => Path.Combine(SettingsBackupFolder, "settings-backup-preservation.pending");

    private Guid? ReadBackupRecoveryMarker()
    {
        try
        {
            string value = File.ReadAllText(BackupRecoveryMarkerPath);
            if (value.Length != 32 || !Guid.TryParseExact(value, "N", out Guid marker) || marker == Guid.Empty)
                throw new IOException("Invalid settings backup recovery marker.");
            return marker;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private Guid EnsureBackupRecoveryMarker()
    {
        if (ReadBackupRecoveryMarker() is Guid existing)
        {
            _backupRecoveryMarker = existing;
            return existing;
        }

        Directory.CreateDirectory(SettingsBackupFolder);
        Guid marker = Guid.NewGuid();
        // Persist the intent before replacing the main so unlock + restart cannot
        // discard the original backup. The marker owns one rotating main slot.
        WithStagedFile("recovery-marker", stream => stream.Write(Encoding.ASCII.GetBytes(marker.ToString("N"))),
            temporary => File.Move(temporary, BackupRecoveryMarkerPath, overwrite: false));
        _backupRecoveryMarker = marker;
        return marker;
    }

    private void ConfirmBackupRotation()
    {
        _backupKnownGood = true;
        _backupNeedsPreservation = false;
        if (_backupRecoveryMarker is not Guid expected) return;

        try
        {
            Guid? current = ReadBackupRecoveryMarker();
            if (current == expected)
                File.Delete(BackupRecoveryMarkerPath); // Never remove any of the archived settings.
            else if (current != null)
                _backupNeedsPreservation = true;

            _backupRecoveryMarker = current == expected ? null : current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _backupNeedsPreservation = true;
            Logger.Warn("Could not clear settings backup recovery marker: " + ex.Message);
        }
    }

    private string CreateBackupPath(string purpose)
    {
        string folder = SettingsBackupFolder;
        Directory.CreateDirectory(folder);
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
        return Path.Combine(folder, $"settings-{purpose}-{stamp}-{Guid.NewGuid():N}.json");
    }

    private static void DeleteTemporaryFile(string temporary)
    {
        try { File.Delete(temporary); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("Could not remove temporary settings file: " + ex.Message);
        }
    }

    internal string BackUpBeforeImport(AppSettings previous, CancellationToken cancellationToken)
    {
        // Keep the previous settings independently of the rotating recovery .bak.
        string? temporary = null;
        bool stagingCreated = false;
        try
        {
            string backup = CreateBackupPath("before-import");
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
                DeleteTemporaryFile(temporary!);
        }
    }

    internal void Persist(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (!_mainKnownGood || !File.Exists(path))
        {
            CommitUnconfirmedMain(stream => JsonSerializer.Serialize(stream, settings, JsonOptions));
            // Do not rotate (or overwrite) the backup that recovery may depend on.
            if (!_backupKnownGood && TryCopyAtomically(path, BackupPath, overwrite: false))
                ConfirmBackupRotation();
            return;
        }

        if (_backupNeedsPreservation)
        {
            CommitWithUnreadBackup(settings);
            return;
        }

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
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

        File.Move(tmp, path, overwrite: true);
        _mainKnownGood = true;
        if (!_backupKnownGood && TryCopyAtomically(path, BackupPath))
            _backupKnownGood = true;
    }

    private static bool TryCopyAtomically(string source, string destination, bool overwrite = true)
    {
        string temporary = destination + ".tmp";
        try
        {
            File.Copy(source, temporary, overwrite: true);
            File.Move(temporary, destination, overwrite);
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

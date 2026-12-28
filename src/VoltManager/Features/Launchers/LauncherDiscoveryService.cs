#pragma warning disable CA1416
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VoltManager.Models;

namespace VoltManager.Services;

/// <summary>
/// Finds the well-known game launchers installed on this PC and merges them with the
/// user's custom apps. Launching only ever accepts an id from that merged list, never a
/// path coming from the web UI.
/// </summary>
internal sealed partial class LauncherDiscoveryService
{
    public const string LimitReachedMessage = "limit";

    private readonly SettingsService _settings;
    private readonly ILauncherEnvironment _environment;
    private readonly Func<string, string?> _iconLoader;
    private readonly Action<string, string?> _launcher;
    private readonly IReadOnlyList<LauncherDefinition> _catalog;
    private readonly ConcurrentDictionary<string, string> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _unrepairablePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _detectGate = new(1, 1);
    private IReadOnlyList<(LauncherDefinition Definition, string Path)>? _detected;

    public event Action? Changed;
    internal LauncherShortcutStore ShortcutStore { get; }

    public LauncherDiscoveryService(SettingsService settings)
        : this(settings, new SystemLauncherEnvironment(), ShellIconLoader.TryGetPngDataUrl, StartProcess, DefaultCatalog)
    {
    }

    internal LauncherDiscoveryService(
        SettingsService settings,
        ILauncherEnvironment environment,
        Func<string, string?> iconLoader,
        Action<string, string?> launcher,
        IReadOnlyList<LauncherDefinition> catalog)
    {
        _settings = settings;
        _environment = environment;
        _iconLoader = iconLoader;
        _launcher = launcher;
        _catalog = catalog;
        ShortcutStore = new LauncherShortcutStore();
    }

    public async Task<IReadOnlyList<LauncherEntry>> GetLaunchersAsync(bool refresh, CancellationToken ct = default)
    {
        var detected = await EnsureDetectedAsync(refresh, ct).ConfigureAwait(false);
        if (refresh)
            _unrepairablePaths.Clear();
        RepairTransientCustomApps();
        return await BuildEntriesAsync(detected, ct).ConfigureAwait(false);
    }

    public async Task<LaunchResult> LaunchAsync(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
            return new LaunchResult(false, "unknown");

        var detected = await EnsureDetectedAsync(false, ct).ConfigureAwait(false);
        string? path = null;
        string? args = null;
        bool isCustom = false;

        var match = detected.FirstOrDefault(d => string.Equals(d.Definition.Id, id, StringComparison.OrdinalIgnoreCase));
        if (match.Definition != null)
        {
            path = match.Path;
        }
        else
        {
            var custom = _settings.ReadSnapshot.Launcher.CustomApps
                .FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
            if (custom != null)
            {
                path = custom.Path;
                isCustom = true;
            }
        }

        if (path == null)
            return new LaunchResult(false, "unknown");

        if (isCustom)
        {
            string? validatedPath = ValidateCustomLaunchPath(path, _environment.FileExists, out string? validationError);
            if (validatedPath == null)
            {
                Logger.Warn("Launcher custom path " + validationError + " at launch: " + id);
                return new LaunchResult(false, validationError);
            }
            path = validatedPath;
        }

        if (!_environment.FileExists(path))
        {
            return new LaunchResult(false, "missing");
        }

        try
        {
            await Task.Run(() => _launcher(path, args), ct).ConfigureAwait(false);
            return new LaunchResult(true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Error("Launcher start failed: " + id, ex);
            return new LaunchResult(false, "failed");
        }
    }

    public LauncherEntry AddCustom(string path, string? name, string? category = null)
        => AddCustomCore(path, name, category, notify: true);

    internal LauncherEntry AddCustomFromDrop(string path, string? category)
        => AddCustomCore(path, null, category, notify: false);

    internal void NotifyChanged() => RaiseChanged();

    private LauncherEntry AddCustomCore(string path, string? name, string? category, bool notify)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Path cannot be empty.", nameof(path));

        string fullPath = Path.GetFullPath(path.Trim());
        if (!LauncherSettings.IsAllowedCustomPath(fullPath))
            throw new ArgumentException("Unsupported executable extension.", nameof(path));
        if (!_environment.FileExists(fullPath))
            throw new FileNotFoundException(fullPath);

        string id = LauncherSettings.CustomIdFor(fullPath);
        string normalizedCategory = LauncherSettings.NormalizeCategory(category);
        string displayName = string.IsNullOrWhiteSpace(name)
            ? Path.GetFileNameWithoutExtension(fullPath)
            : name.Trim();

        _settings.Update(s =>
        {
            s.Launcher ??= new LauncherSettings();
            if (s.Launcher.CustomApps.Any(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)))
                return;
            if (s.Launcher.CustomApps.Count(a =>
                    string.Equals(LauncherSettings.NormalizeCategory(a.Category), normalizedCategory, StringComparison.Ordinal))
                >= LauncherSettings.MaxPerCategory)
                throw new InvalidOperationException(LimitReachedMessage);
            if (s.Launcher.CustomApps.Count >= LauncherSettings.MaxCustomApps)
                throw new InvalidOperationException(LimitReachedMessage);
            s.Launcher.CustomApps.Add(new CustomLauncherApp
            {
                Id = id,
                Name = displayName,
                Path = fullPath,
                Category = normalizedCategory,
            });
        });

        if (notify) RaiseChanged();
        var stored = _settings.ReadSnapshot.Launcher.CustomApps.First(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
        return ToEntry(stored, _settings.ReadSnapshot.Launcher.HiddenIds);
    }

    public bool RemoveCustom(string id)
    {
        bool removed = false;
        _settings.Update(s =>
        {
            removed = s.Launcher.CustomApps.RemoveAll(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
                s.Launcher.HiddenIds.RemoveAll(h => string.Equals(h, id, StringComparison.OrdinalIgnoreCase));
        });
        if (removed)
            RaiseChanged();
        return removed;
    }

    public bool SetHidden(string id, bool hidden)
    {
        if (string.IsNullOrWhiteSpace(id) || !IsKnownId(id))
            return false;

        _settings.Update(s =>
        {
            s.Launcher.HiddenIds.RemoveAll(h => string.Equals(h, id, StringComparison.OrdinalIgnoreCase));
            if (hidden)
                s.Launcher.HiddenIds.Add(id);
        });
        RaiseChanged();
        return true;
    }

    private bool IsKnownId(string id)
        => _catalog.Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
           || _settings.ReadSnapshot.Launcher.CustomApps.Any(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

    private async Task<IReadOnlyList<(LauncherDefinition Definition, string Path)>> EnsureDetectedAsync(bool refresh, CancellationToken ct)
    {
        var cached = _detected;
        if (cached != null && !refresh)
            return cached;

        await _detectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_detected != null && !refresh)
                return _detected;

            var result = await Task.Run(Detect, ct).ConfigureAwait(false);
            _detected = result;
            if (refresh)
                _icons.Clear();
            return result;
        }
        finally
        {
            _detectGate.Release();
        }
    }

    internal IReadOnlyList<(LauncherDefinition Definition, string Path)> Detect()
    {
        var found = new List<(LauncherDefinition, string)>();
        var environment = new UninstallSnapshotEnvironment(_environment);
        foreach (var definition in _catalog)
        {
            try
            {
                string? path = definition.Candidates(environment)
                    .Select(NormalizeCandidate)
                    .FirstOrDefault(p => p != null && _environment.FileExists(p));
                if (path != null)
                    found.Add((definition, path));
            }
            catch (Exception ex)
            {
                Logger.Warn("Launcher detection failed: " + definition.Id + " - " + ex.Message);
            }
        }
        return found;
    }

    private async Task<IReadOnlyList<LauncherEntry>> BuildEntriesAsync(
        IReadOnlyList<(LauncherDefinition Definition, string Path)> detected,
        CancellationToken ct)
    {
        var launcher = _settings.ReadSnapshot.Launcher;
        var entries = new List<LauncherEntry>();
        foreach (var (definition, path) in detected)
        {
            ct.ThrowIfCancellationRequested();
            entries.Add(new LauncherEntry(
                definition.Id,
                definition.Name,
                path,
                null,
                await GetIconAsync(path, ct).ConfigureAwait(false),
                "detected",
                true,
                IsHidden(launcher.HiddenIds, definition.Id),
                "games"));
        }

        foreach (var app in launcher.CustomApps)
        {
            ct.ThrowIfCancellationRequested();
            bool available = _environment.FileExists(app.Path);
            entries.Add(new LauncherEntry(
                app.Id,
                app.Name,
                app.Path,
                null,
                available ? await GetIconAsync(app.Path, ct).ConfigureAwait(false) : null,
                "custom",
                available,
                IsHidden(launcher.HiddenIds, app.Id),
                LauncherSettings.NormalizeCategory(app.Category)));
        }

        return entries;
    }

    private void RepairTransientCustomApps()
    {
        // Unrecoverable paths are remembered so widget refreshes don't rescan the Start menu.
        var broken = _settings.ReadSnapshot.Launcher.CustomApps
            .Where(app => IsShortcutPath(app.Path) &&
                          LauncherShortcutStore.IsTransientPath(app.Path) &&
                          !_unrepairablePaths.ContainsKey(app.Path) &&
                          !_environment.FileExists(app.Path))
            .ToList();
        if (broken.Count == 0)
            return;

        var repairs = new List<(string OldPath, string NewPath)>();
        foreach (var app in broken)
        {
            string fileName = Path.GetFileName(app.Path);
            if (string.IsNullOrWhiteSpace(fileName))
                continue;

            string? replacement = FindShortcut(fileName);
            if (replacement != null)
                repairs.Add((app.Path, replacement));
            else
                _unrepairablePaths.TryAdd(app.Path, 0);
        }
        if (repairs.Count == 0)
            return;

        bool changed = false;
        _settings.Update(settings =>
        {
            foreach (var (oldPath, newPath) in repairs)
            {
                var apps = settings.Launcher.CustomApps;
                var current = apps.FirstOrDefault(app =>
                    string.Equals(app.Path, oldPath, StringComparison.OrdinalIgnoreCase));
                if (current == null)
                    continue;

                string newId = LauncherSettings.CustomIdFor(newPath);
                bool duplicate = apps.Any(app =>
                    !ReferenceEquals(app, current) &&
                    string.Equals(LauncherSettings.CustomIdFor(app.Path), newId, StringComparison.OrdinalIgnoreCase));
                if (duplicate)
                    apps.Remove(current);
                else
                    current.Path = newPath;
                changed = true;
            }
        });

        if (changed)
            RaiseChanged();
    }

    private string? FindShortcut(string fileName)
    {
        var locations = new[]
        {
            (Environment.SpecialFolder.Programs, true),
            (Environment.SpecialFolder.CommonPrograms, true),
            (Environment.SpecialFolder.DesktopDirectory, false),
            (Environment.SpecialFolder.CommonDesktopDirectory, false),
        };
        foreach (var (folder, recursive) in locations)
        {
            string directory = _environment.GetFolderPath(folder);
            if (string.IsNullOrWhiteSpace(directory))
                continue;
            string? match = _environment.FindFiles(directory, fileName, recursive).FirstOrDefault();
            if (match != null)
                return match;
        }
        return null;
    }

    private static bool IsShortcutPath(string path)
    {
        string extension = Path.GetExtension(path);
        return string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase);
    }

    private LauncherEntry ToEntry(CustomLauncherApp app, List<string> hiddenIds)
    {
        bool available = _environment.FileExists(app.Path);
        return new LauncherEntry(
            app.Id,
            app.Name,
            app.Path,
            null,
            available ? GetIcon(app.Path) : null,
            "custom",
            available,
            IsHidden(hiddenIds, app.Id),
            LauncherSettings.NormalizeCategory(app.Category));
    }

    private static bool IsHidden(List<string> hiddenIds, string id)
        => hiddenIds.Any(h => string.Equals(h, id, StringComparison.OrdinalIgnoreCase));

    private string? GetIcon(string path)
    {
        if (_icons.TryGetValue(path, out string? cached))
            return cached;

        string? icon;
        try { icon = _iconLoader(path); }
        catch { return null; }

        // Shell icon extraction can fail transiently during Windows/app startup.
        // Never cache that failure: a later widget refresh must be able to retry.
        if (string.IsNullOrWhiteSpace(icon))
            return null;

        return _icons.GetOrAdd(path, icon);
    }

    private async Task<string?> GetIconAsync(string path, CancellationToken ct)
    {
        if (_icons.TryGetValue(path, out string? cached))
            return cached;

        return await LauncherIconStaDispatcher.InvokeAsync(() => GetIcon(path), ct).ConfigureAwait(false);
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Logger.Error("launchersChanged handler failed", ex); }
    }

    internal static string? NormalizeCandidate(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return null;

        string value = candidate.Trim();
        // DisplayIcon values look like "\"C:\\x\\app.exe\",0".
        int comma = value.LastIndexOf(',');
        if (comma > 0 && int.TryParse(value[(comma + 1)..].Trim(), out _))
            value = value[..comma];
        value = value.Trim().Trim('"').Replace('/', '\\');

        try
        {
            return Path.IsPathFullyQualified(value) ? Path.GetFullPath(value) : null;
        }
        catch
        {
            return null;
        }
    }

    internal static string? NormalizeCustomLaunchPath(string? path)
    {
        if (!LauncherSettings.IsAllowedCustomPath(path))
            return null;
        try
        {
            string fullPath = Path.GetFullPath(path!.Trim());
            return LauncherSettings.IsAllowedCustomPath(fullPath) ? fullPath : null;
        }
        catch
        {
            return null;
        }
    }

    internal static string? ValidateCustomLaunchPath(
        string? path,
        Func<string, bool> fileExists,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(fileExists);
        string? fullPath = NormalizeCustomLaunchPath(path);
        if (fullPath == null)
        {
            error = "invalid";
            return null;
        }
        if (!fileExists(fullPath))
        {
            error = "missing";
            return null;
        }

        error = null;
        return fullPath;
    }

    private static void StartProcess(string path, string? args)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(path) ?? "",
        };
        if (!string.IsNullOrWhiteSpace(args))
            info.Arguments = args;
        using var _ = Process.Start(info);
    }
}

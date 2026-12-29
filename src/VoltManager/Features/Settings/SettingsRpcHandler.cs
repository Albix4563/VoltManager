using System.IO;
using System.Text.Json;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.WebView.Rpc;

namespace VoltManager.Features.Settings;

public sealed record SettingsRpcActions(
    Func<object> GetWebTheme,
    Func<object> GetWebThemeCatalog,
    Action RefreshAppPowerProfiles,
    Action RefreshHeavyAppDetection,
    Action RebuildJumpList,
    Func<bool> IsStartWithWindowsEnabled,
    Func<bool, bool> SetStartWithWindows,
    Func<DateTime> UtcNow);

public sealed class SettingsRpcHandler : IBridgeRpcHandler
{
    private static readonly string[] RegisteredMethods =
    [
        "getSettings", "setThemeColor", "saveSettings", "setLanguage",
        "setStartWithWindows", "setStartMaximized", "setCloseToTray", "exportSettings", "importSettings",
    ];

    private readonly SettingsService _settings;
    private readonly LocalizationService _loc;
    private readonly SettingsRpcActions _actions;
    private readonly IBridgeFileDialogService _dialogs;

    public SettingsRpcHandler(
        SettingsService settings,
        LocalizationService loc,
        SettingsRpcActions actions,
        IBridgeFileDialogService dialogs)
    {
        _settings = settings;
        _loc = loc;
        _actions = actions;
        _dialogs = dialogs;
    }

    public static IReadOnlyCollection<string> MethodNames => RegisteredMethods;
    public IReadOnlyCollection<string> Methods => MethodNames;

    public async Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "getSettings":
                return new
                {
                    settings = _settings.Current,
                    startWithWindows = await Task.Run(_actions.IsStartWithWindowsEnabled, cancellationToken),
                    theme = _actions.GetWebTheme(),
                    themeCatalog = _actions.GetWebThemeCatalog(),
                    resolvedLanguage = _loc.CurrentLanguage,
                    resolvedLocale = _loc.CurrentCulture.Name,
                };

            case "setThemeColor":
            {
                var themeColor = ReadThemeSelection(payload);
                _settings.Update(state => state.ThemeColor = themeColor);
                AppSettings saved = _settings.Current;
                return ThemeService.CreateWebTheme(saved.ThemeColor);
            }

            case "saveSettings":
            {
                AppSettings settings = BridgePayload.Deserialize<AppSettings>(
                    payload, _loc.T("Error_InvalidSettings"));
                PreserveRuntimeOwnedSettings(settings, _settings.Current);
                _settings.Update(settings);
                _actions.RefreshAppPowerProfiles();
                _actions.RefreshHeavyAppDetection();
                return new { success = true };
            }

            case "setLanguage":
            {
                string lang = BridgePayload.RequiredString(
                    payload, "language", _loc.T("Error_InvalidLanguage"));
                if (!LanguageResolver.IsSupported(lang))
                    throw new ArgumentException(_loc.T("Error_InvalidLanguage"));
                string normalized = LanguageResolver.Normalize(lang);
                _settings.Update(state => state.Language = normalized);
                _loc.SetLanguage(normalized);
                try { _actions.RebuildJumpList(); } catch { /* best-effort: Jump List refresh is optional after settings save. */ }
                return new { success = true, language = normalized, locale = _loc.CurrentCulture.Name };
            }

            case "setStartWithWindows":
            {
                bool enable = BridgePayload.RequiredBoolean(payload, "enabled", "Missing enabled");
                bool okStart = await Task.Run(() => _actions.SetStartWithWindows(enable), cancellationToken);
                bool actualEnabled = okStart
                    ? enable
                    : await Task.Run(_actions.IsStartWithWindowsEnabled, cancellationToken);
                _settings.Update(state => state.StartWithWindows = actualEnabled);
                return new { success = okStart, enabled = actualEnabled };
            }

            case "setStartMaximized":
            {
                bool enabled = BridgePayload.RequiredBoolean(payload, "enabled", "Missing enabled");
                _settings.Update(state => state.StartMaximized = enabled);
                return new { success = true };
            }

            case "setCloseToTray":
            {
                bool enabled = BridgePayload.RequiredBoolean(payload, "enabled", "Missing enabled");
                _settings.Update(state => state.CloseToTray = enabled);
                return new { success = true };
            }

            case "exportSettings":
                return await ExportSettingsAsync(cancellationToken);

            case "importSettings":
                return await ImportSettingsAsync(cancellationToken);

            default:
                throw new ArgumentException($"Handler cannot process RPC method '{method}'.");
        }
    }

    private static AppThemeColor ReadThemeSelection(JsonElement payload)
    {
        string? requested = payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("themeColor", out JsonElement themeColorElement)
            && themeColorElement.ValueKind == JsonValueKind.String
                ? themeColorElement.GetString()
                : null;

        return AppThemeColorExtensions.TryParse(requested, out AppThemeColor themeColor)
            ? themeColor
            : AppThemeColor.Blue;
    }

    private async Task<object> ExportSettingsAsync(CancellationToken cancellationToken)
    {
        DateTime now = _actions.UtcNow().ToLocalTime();
        string? path = await _dialogs.SaveFileAsync(
            new BridgeSaveFileRequest(
                _loc.T("FilePicker_ExportTitle"),
                _loc.T("FilePicker_JsonFilter"),
                $"voltmanager-settings-{now:yyyyMMdd}.json"),
            cancellationToken);
        if (path == null)
            return new { success = false, cancelled = true };

        string json = JsonSerializer.Serialize(_settings.ReadSnapshot, SettingsStore.JsonOptions);
        await File.WriteAllTextAsync(path, json, cancellationToken);
        return new { success = true, path };
    }

    private async Task<object> ImportSettingsAsync(CancellationToken cancellationToken)
    {
        string? path = await _dialogs.OpenFileAsync(
            new BridgeOpenFileRequest(
                _loc.T("FilePicker_ImportTitle"),
                _loc.T("FilePicker_JsonFilter")),
            cancellationToken);
        if (path == null)
            return new { success = false, cancelled = true };

        string json = await File.ReadAllTextAsync(path, cancellationToken);
        AppSettings imported = JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.JsonOptions)
            ?? throw new ArgumentException(_loc.T("Error_InvalidBackupFile"));
        PreserveRuntimeOwnedSettings(imported, _settings.Current);
        _settings.Update(imported);
        _actions.RefreshAppPowerProfiles();
        _actions.RefreshHeavyAppDetection();
        return new { success = true, path };
    }

    internal static void PreserveRuntimeOwnedSettings(AppSettings settings, AppSettings current)
    {
        settings.PlanGuidMap = current.PlanGuidMap;
        settings.DismissedExtraPlanGuids = current.DismissedExtraPlanGuids;
        settings.Override = current.Override;
        settings.AutostartTaskSchemaVersion = current.AutostartTaskSchemaVersion;
        // Preserve authoritative non-UI state owned by dedicated RPC handlers.
        settings.AutoShutdown ??= new AutoShutdownSettings();
        settings.AutoUpdates ??= new AutoUpdateSettings();
        settings.HeavyAppDetection ??= new HeavyAppDetectionSettings();
        settings.AppPowerProfiles ??= new AppPowerProfileSettings();
        settings.CpuAutomation ??= new CpuAutomationSettings();
        current.AutoShutdown ??= new AutoShutdownSettings();
        current.AutoUpdates ??= new AutoUpdateSettings();
        settings.AutoShutdown = current.AutoShutdown;
        settings.AutoUpdates.SnoozedUntilUtc = current.AutoUpdates.SnoozedUntilUtc;
        settings.AutoUpdates.SkippedVersion = current.AutoUpdates.SkippedVersion;
        if (string.IsNullOrWhiteSpace(settings.Language) || !LanguageResolver.IsSupported(settings.Language))
            settings.Language = current.Language ?? "";
        else
            settings.Language = LanguageResolver.Normalize(settings.Language);
    }
}

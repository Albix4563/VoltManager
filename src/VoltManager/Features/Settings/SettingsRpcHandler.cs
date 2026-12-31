using System.IO;
using System.Text.Json;
using VoltManager.Features.SystemTools;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Features.Settings;

public sealed record SettingsRpcActions(
    Func<object> GetWebTheme,
    Func<object> GetWebThemeCatalog,
    Action RefreshAppPowerProfiles,
    Action RefreshHeavyAppDetection,
    Action RebuildJumpList,
    Func<bool?> IsStartWithWindowsEnabled,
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
                bool? observed = await Task.Run(_actions.IsStartWithWindowsEnabled, cancellationToken);
                return new
                {
                    settings = _settings.Current,
                    startWithWindows = observed,
                    startWithWindowsNotice = observed.HasValue ? null : _loc.T("Startup_StatusUnknown"),
                    startWithWindowsNoticeCode = observed.HasValue ? null : "statusUnknown",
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
                    payload, BridgeRpc.ErrorCode.InvalidSettings);
                SettingsImport.PreserveRuntimeOwnedSettings(settings, _settings.Current);
                _settings.Update(settings);
                _actions.RefreshAppPowerProfiles();
                _actions.RefreshHeavyAppDetection();
                return new { success = true };
            }

            case "setLanguage":
            {
                string lang = BridgePayload.RequiredString(
                    payload, "language", BridgeRpc.ErrorCode.InvalidLanguage);
                if (!LanguageResolver.IsSupported(lang))
                    throw BridgeRpc.WithPublicError(new ArgumentException("Unsupported language."),
                        BridgeRpc.ErrorCode.InvalidLanguage);
                string normalized = LanguageResolver.Normalize(lang);
                _settings.Update(state => state.Language = normalized);
                ApplyRuntimeLanguage(normalized);
                return new { success = true, language = normalized, locale = _loc.CurrentCulture.Name };
            }

            case "setStartWithWindows":
            {
                bool enable = BridgePayload.RequiredBoolean(payload, "enabled", "Missing enabled");
                bool okStart;
                string? noticeCode = null;
                try { okStart = await Task.Run(() => _actions.SetStartWithWindows(enable), cancellationToken); }
                catch (StartupService.LocationRefusedException)
                {
                    okStart = false;
                    noticeCode = "useInstaller";
                }
                bool? actualEnabled = okStart
                    ? enable
                    : await Task.Run(_actions.IsStartWithWindowsEnabled, cancellationToken);
                if (actualEnabled is bool confirmed) _settings.Update(state => state.StartWithWindows = confirmed);
                if (!actualEnabled.HasValue && noticeCode == null) noticeCode = "statusUnknown";
                string? message = noticeCode switch
                {
                    "useInstaller" => _loc.T("Startup_UseInstaller"),
                    "statusUnknown" => _loc.T("Startup_StatusUnknown"),
                    _ => null,
                };
                return new { success = okStart, enabled = actualEnabled, noticeCode, message };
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
        AppSettings imported;
        try { imported = SettingsImport.Parse(json, "Settings backup validation failed."); }
        catch (ArgumentException ex)
        {
            throw BridgeRpc.WithPublicError(ex, BridgeRpc.ErrorCode.InvalidBackupFile);
        }
        string backupPath;
        try { backupPath = _settings.Import(imported, _loc.CurrentLanguage, cancellationToken); }
        catch (SettingsImportBackupException ex)
        {
            throw BridgeRpc.WithPublicError(new IOException("Settings backup could not be saved.", ex),
                BridgeRpc.ErrorCode.ImportBackupNotSaved);
        }

        if (LanguageResolver.IsSupported(imported.Language))
            ApplyRuntimeLanguage(imported.Language);

        _actions.RefreshAppPowerProfiles();
        _actions.RefreshHeavyAppDetection();
        return new { success = true, path, backupPath };
    }

    private void ApplyRuntimeLanguage(string language)
    {
        _loc.SetLanguage(language);
        try { _actions.RebuildJumpList(); } catch { /* Best effort; settings already saved. */ }
    }
}

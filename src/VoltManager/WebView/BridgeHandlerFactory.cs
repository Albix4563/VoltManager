using System.Diagnostics;
using VoltManager.Bridge.Handlers;
using VoltManager.Bridge.Rpc;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Services;

namespace VoltManager.Bridge;

internal static partial class BridgeHandlerFactory
{
    public static IReadOnlyCollection<IBridgeRpcHandler> Create(
        HardwareInfoService hardware,
        PowerPlanService power,
        SettingsService settings,
        UpdateService updates,
        StartupService startup,
        MonitorService monitor,
        App app,
        LocalizationService loc,
        IBridgeFileDialogService dialogs,
        Func<string, CancellationToken, Task<bool>> confirmLauncherAction,
        Func<object> getGamingMode,
        Func<bool, Task<object?>> setGamingMode,
        Action requestExit,
        Action requestMinimize,
        Action beginWidgetDrag,
        Action beginWidgetResize,
        Action<bool> setWidgetTopmost,
        Action closeWidget,
        Action requestFreshState,
        UpdateRpcHandler? dashboardUpdates = null)
    {
        var startupApps = app.StartupApps;

        var settingsHandler = new SettingsRpcHandler(
            settings,
            loc,
            new SettingsRpcActions(
                () => app.Theme.GetWebTheme(),
                () => ThemeService.GetWebThemeCatalog(),
                () => { app.RefreshAppPowerProfiles(); },
                () => { app.RefreshHeavyAppDetection(); },
                () => app.Dispatcher.Invoke(app.SetupJumpListPublic),
                startup.IsEnabled,
                startup.SetStartWithWindows,
                () => DateTime.UtcNow),
            dialogs);

        var widgetHandler = new WidgetRpcHandler(new WidgetRpcActions(
            () => app.Widgets.GetSnapshot(),
            app.Widgets.SetEnabled,
            app.Widgets.SetMasterEnabled,
            app.Widgets.SetPinned,
            app.Widgets.SetSize,
            app.Widgets.SetOrientation,
            app.Widgets.SetPlacement,
            app.Widgets.SetAppearance,
            app.Widgets.SetAppearanceOverride,
            app.Widgets.ResetPosition,
            beginWidgetDrag,
            beginWidgetResize,
            setWidgetTopmost,
            closeWidget));

        var applicationHandler = new ApplicationRpcHandler(
            loc,
            new ApplicationRpcActions(
                getGamingMode,
                setGamingMode,
                () => startupApps.GetStartupApps(),
                cancellationToken => dialogs.OpenFileAsync(
                    new BridgeOpenFileRequest(
                        loc.T("FilePicker_StartupAppTitle"),
                        loc.T("FilePicker_StartupAppFilter"),
                        CheckFileExists: true,
                        Multiselect: false),
                    cancellationToken),
                startupApps.AddManagedStartupApp,
                startupApps.SetStartupAppEnabled,
                startupApps.RemoveManagedStartupApp,
                Logger.Error,
                WebViewNavigationPolicy.OpenExternal,
                requestExit,
                requestMinimize,
                app.ShowMainWindow));

        var launcherHandler = new LauncherRpcHandler(new LauncherRpcActions(
            app.Launchers.GetLaunchersAsync,
            app.Launchers.LaunchAsync,
            cancellationToken => dialogs.OpenFileAsync(
                new BridgeOpenFileRequest(
                    loc.T("FilePicker_LauncherTitle"),
                    loc.T("FilePicker_LauncherFilter"),
                    CheckFileExists: true,
                    Multiselect: false),
                cancellationToken),
            (path, category) =>
            {
                try { return app.Launchers.AddCustom(path, null, category); }
                catch (System.IO.FileNotFoundException) { throw new InvalidOperationException(loc.T("Launcher_Error_NotFound")); }
                catch (ArgumentException) { throw new InvalidOperationException(loc.T("Launcher_Error_Unsupported")); }
                catch (InvalidOperationException ex) when (ex.Message == LauncherDiscoveryService.LimitReachedMessage)
                {
                    throw new InvalidOperationException(loc.T("Launcher_Error_Limit", LauncherSettings.MaxPerCategory));
                }
            },
            app.Launchers.RemoveCustom,
            app.Launchers.SetHidden,
            confirmLauncherAction));

        return
        [
            new BridgeHealthRpcHandler(requestFreshState),
            settingsHandler,
            widgetHandler,
            .. CreateEnergyHandlers(power, settings, app, loc, dialogs),
            CreateMonitoringHandler(hardware, power, settings, monitor, app, loc, dialogs),
            new StorageRpcHandler(app.Storage),
            dashboardUpdates ?? CreateUpdateHandler(app, updates, loc, requestExit),
            applicationHandler,
            launcherHandler,
        ];
    }
}

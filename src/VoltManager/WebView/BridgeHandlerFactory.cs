using System.Diagnostics;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.SystemTools;
using VoltManager.Features.Updates;
using VoltManager.Features.Widgets;
using VoltManager.Host;
using VoltManager.WebView.Rpc;

namespace VoltManager.WebView;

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
        Func<object> getGamingMode,
        Func<bool, Task<object?>> setGamingMode,
        Action requestExit,
        Action requestMinimize,
        Action beginWidgetDrag,
        Action<bool> setWidgetTopmost,
        Action closeWidget,
        Action requestFreshState,
        UpdateRpcHandler? dashboardUpdates = null)
    {
        var settingsHandler = new SettingsRpcHandler(
            settings,
            loc,
            new SettingsRpcActions(
                () => app.Theme.GetWebTheme(),
                () => ThemeService.GetWebThemeCatalog(),
                () => { app.PowerRequests.RefreshAppPowerProfiles(); },
                () => { app.PowerRequests.RefreshHeavyAppDetection(); },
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
            app.Widgets.SetPlacement,
            app.Widgets.SetAppearance,
            app.Widgets.SetAppearanceOverride,
            app.Widgets.ResetPosition,
            beginWidgetDrag,
            setWidgetTopmost,
            closeWidget));

        var applicationHandler = new ApplicationRpcHandler(
            loc,
            new ApplicationRpcActions(
                getGamingMode,
                setGamingMode,
                Logger.Error,
                WebViewNavigationPolicy.OpenExternal,
                requestExit,
                requestMinimize,
                app.ShowMainWindow));

        return
        [
            new BridgeHealthRpcHandler(requestFreshState),
            settingsHandler,
            widgetHandler,
            .. CreateEnergyHandlers(power, settings, app, loc, dialogs),
            CreateMonitoringHandler(hardware, power, settings, monitor, app, loc, dialogs),
            dashboardUpdates ?? CreateUpdateHandler(app, updates, loc, requestExit),
            applicationHandler,
        ];
    }
}

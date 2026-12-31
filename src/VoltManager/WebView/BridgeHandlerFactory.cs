using System.Diagnostics;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.SystemTools;
using VoltManager.Features.Updates;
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
                startup.ReadEnabled,
                startup.SetStartWithWindows,
                () => DateTime.UtcNow),
            dialogs);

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
            .. CreateEnergyHandlers(power, settings, app, loc, dialogs),
            CreateMonitoringHandler(hardware, power, settings, monitor, app, loc, dialogs),
            dashboardUpdates ?? CreateUpdateHandler(app, updates, loc, requestExit),
            applicationHandler,
        ];
    }
}

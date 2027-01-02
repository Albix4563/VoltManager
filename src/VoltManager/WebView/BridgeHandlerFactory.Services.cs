using System.Diagnostics;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.Updates;
using VoltManager.WebView.Rpc;

namespace VoltManager.WebView;

internal static partial class BridgeHandlerFactory
{
    private static IReadOnlyCollection<IBridgeRpcHandler> CreateEnergyHandlers(
        PowerPlanService power, SettingsService settings, App app, LocalizationService loc, IBridgeFileDialogService dialogs)
    {
        var planParams = app.PowerPlanParameters;
        var batteryHealth = app.BatteryHealth;
        var powerFlow = app.PowerFlow;
        var batteryPowerSmoother = app.BatteryPowerSmoother;
        var brightness = app.Brightness;

        return EnergyRpcHandler.CreateHandlers(
            settings,
            loc,
            new EnergyRpcActions
            {
                GetBatteryHealth = () => batteryHealth.GetHealth(),
                GetBatteryPower = () => GetBatteryPower(app, powerFlow, batteryPowerSmoother),
                GetBatteryHistory = () => app.BatteryHistory.GetHistory(),
                GetDisplayBrightness = () => brightness.GetBrightness(),
                SetDisplayBrightness = percent => brightness.SetBrightness(percent),
                CheckDefaultPlans = power.GetDefaultPlansState,
                AssociateDefaultPlans = power.AssociateDefaultPlans,
                RestoreDefaultPlans = power.RestoreDefaultPlans,
                FindExtraPlans = power.FindExtraPlans,
                DeleteExtraPlans = power.DeleteExtraPlans,
                DismissExtraPlans = power.DismissExtraPlans,
                GetActivePlan = power.GetActivePlan,
                GetActivePlanReason = () => app.PowerRequests.GetActivePlanReason(),
                GetPlanHistory = () => power.History.GetSnapshot(),
                ClearPlanHistory = power.History.Clear,
                ListPowerPlans = () => planParams.ListPlans(),
                GetKeepAwakeState = () => app.Awake.GetState(),
                SetKeepAwake = app.Awake.SetEnabled,
                SetKeepAwakeSafety = app.Awake.SetSafetyOptions,
                GetCpuAutomationState = () => app.PowerRequests.CpuAutomationState,
                SetManualOverride = (plan, duration) => app.PowerRequests.SetManualOverride(plan, duration),
                ClearManualOverride = app.PowerRequests.ClearManualOverride,
                GetManualOverride = () => settings.ReadSnapshot.Override?.DeepClone(),
                GetPowerSourcePlanState = () => app.PowerRequests.GetPowerSourcePlanState(),
                SetPowerSourcePlanSwitch = app.PowerRequests.SetPowerSourcePlanSwitch,
                GetScheduledPowerAction = () => app.ScheduledPowerActions.GetState(),
                ExecutePowerAction = app.ScheduledPowerActions.ExecuteNow,
                ScheduleAfter = app.ScheduledPowerActions.ScheduleAfter,
                ScheduleDaily = app.ScheduledPowerActions.ScheduleDaily,
                CancelScheduledPowerAction = app.ScheduledPowerActions.Cancel,
                GetPlanTimeouts = planParams.GetPlanTimeouts,
                GetPlanParameters = planParams.GetPlanParameters,
                SetPlanParameter = planParams.SetPlanParameter,
                UtcNow = () => DateTime.UtcNow,
            },
            dialogs);
    }

    private static MonitoringRpcHandler CreateMonitoringHandler(
        HardwareInfoService hardware, PowerPlanService power, SettingsService settings, MonitorService monitor,
        App app, LocalizationService loc, IBridgeFileDialogService dialogs)
    {
        return new MonitoringRpcHandler(
            new MonitoringRpcActions(
                () => hardware.GetSystemInfo(),
                () => app.PowerRequests.GetHeavyAppStatus(),
                () => app.PowerRequests.RefreshHeavyAppDetection(),
                () => app.PowerRequests.GetAppPowerProfileStatus(),
                cancellationToken => dialogs.OpenFileAsync(
                    new BridgeOpenFileRequest(
                        loc.T("FilePicker_AppProfileTitle"),
                        loc.T("FilePicker_AppProfileFilter"),
                        CheckFileExists: true,
                        Multiselect: false),
                    cancellationToken),
                count => monitor.GetTopProcesses(count, app.ResourcePressure?.Current),
                OpenLogFolder,
                () => BuildDiagnosticsReport(
                    hardware, power, settings, monitor, app,
                    app.BatteryHealth, app.PowerFlow, app.BatteryPowerSmoother),
                () => DateTime.Now),
            dialogs);
    }

    // Keep these dependencies separate from the per-bridge delegates: an active
    // dashboard install must not capture a retired WebView or its RPC factory closure.
    internal static UpdateRpcHandler CreateUpdateHandler(
        App app, UpdateService updates, LocalizationService loc, Action requestExit,
        CancellationToken? dashboardShutdown = null)
        => new(loc, new UpdateRpcActions(
            updates.CheckForUpdatesAsync,
            updates.GetReleaseHistoryAsync,
            updates.IsInAppUpdateUrl,
            updates.DownloadUpdateAsync,
            app.PowerRequests.IsProtectedWorkloadActive,
            app.PowerRequests.GetProtectedAppNames,
            app.UpdateCoordinator.DeferInstall,
            (download, arguments, token) => app.UpdateInstallerLauncher.LaunchVerifiedAsync(
                download, arguments, GetUpdatePalette(app), token),
            requestExit), dashboardShutdown, app.Settings);

    private static BatteryPowerState GetBatteryPower(
        App app,
        PowerFlowService powerFlow,
        BatteryPowerSmoother smoother)
    {
        BatteryPowerState raw = powerFlow.GetState();
        IReadOnlyList<BatteryHistorySample>? history = null;
        try { history = app.BatteryHistory.GetHistory(); }
        catch { /* best-effort: optional shell integration probing is non-fatal. */ }
        return smoother.Apply(raw, history, DateTime.UtcNow);
    }

    internal static string GetUpdatePalette(App app)
    {
        ThemeWebPalette palette = ThemeService.CreateWebTheme(AppThemeColor.Blue).Palette;
        return UpdateSessionProtocol.EncodePalette(
        [
            palette.Background,
            palette.Surface,
            palette.SurfaceElevated,
            palette.Primary,
            palette.Secondary,
            palette.Hover,
            palette.Text,
            palette.MutedText,
            palette.Border,
            palette.OnPrimary,
        ]);
    }

    private static (bool success, string? path, string? error) OpenLogFolder()
    {
        bool success = DiagnosticsReportService.TryOpenLogFolder(out string? path, out string? error);
        return (success, path, error);
    }

    private static string BuildDiagnosticsReport(
        HardwareInfoService hardware,
        PowerPlanService power,
        SettingsService settings,
        MonitorService monitor,
        App app,
        BatteryHealthService batteryHealth,
        PowerFlowService powerFlow,
        BatteryPowerSmoother batteryPowerSmoother)
    {
        var plan = power.GetActivePlan();
        string planSummary = plan == null
            ? "(none)"
            : $"{plan.PlanId?.ToString() ?? "?"}  {plan.Name}  [{plan.Guid}]  active={plan.IsActive}";

        BatteryPowerState? batteryPower = null;
        try { batteryPower = GetBatteryPower(app, powerFlow, batteryPowerSmoother); }
        catch { /* best-effort: optional shell integration probing is non-fatal. */ }

        var snapshot = new DiagnosticsSnapshot
        {
            AppVersion = DiagnosticsReportService.ResolveAppVersion(),
            LogPath = DiagnosticsReportService.LogFilePath,
            SystemInfo = hardware.GetSystemInfo(),
            Metrics = monitor.Latest,
            ActivePlanSummary = planSummary,
            KeepAwake = app.Awake.GetState(),
            PowerSource = app.PowerSourcePlans.Current,
            CpuAutomation = app.PowerRequests.CpuAutomationState,
            BatteryPower = batteryPower,
            BatteryHealth = batteryHealth.GetHealth(),
            SettingsJson = DiagnosticsReportService.SanitizeSettingsJson(settings.ReadSnapshot),
        };

        return DiagnosticsReportService.BuildReport(snapshot);
    }
}

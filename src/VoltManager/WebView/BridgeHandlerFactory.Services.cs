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
            new EnergyRpcActions(
                () => batteryHealth.GetHealth(),
                () => GetBatteryPower(app, powerFlow, batteryPowerSmoother),
                () => app.BatteryHistory.GetHistory(),
                () => brightness.GetBrightness(),
                percent => brightness.SetBrightness(percent),
                power.GetDefaultPlansState,
                power.AssociateDefaultPlans,
                power.RestoreDefaultPlans,
                power.FindExtraPlans,
                power.DeleteExtraPlans,
                power.DismissExtraPlans,
                power.GetActivePlan,
                () => app.GetActivePlanReason(),
                () => power.History.GetSnapshot(),
                power.History.Clear,
                () => planParams.ListPlans(),
                () => app.Awake.GetState(),
                app.SetKeepAwake,
                app.Awake.SetSafetyOptions,
                () => app.CpuAutomationState,
                (plan, duration) => app.SetManualOverride(plan, duration),
                app.ClearManualOverride,
                () => settings.ReadSnapshot.Override?.DeepClone(),
                () => app.GetPowerSourcePlanState(),
                app.SetPowerSourcePlanSwitch,
                () => app.IdlePowerGuard.Current,
                app.PowerRequests.SetIdlePowerGuardEnabled,
                app.IdlePowerGuard.ApplySettings,
                () => app.ScheduledPowerActions.GetState(),
                app.ScheduledPowerActions.ExecuteNow,
                app.ScheduledPowerActions.ScheduleAfter,
                app.ScheduledPowerActions.ScheduleDaily,
                app.ScheduledPowerActions.Cancel,
                planParams.GetPlanTimeouts,
                planParams.GetPlanParameters,
                planParams.SetPlanParameter,
                () => DateTime.UtcNow),
            dialogs);
    }

    private static MonitoringRpcHandler CreateMonitoringHandler(
        HardwareInfoService hardware, PowerPlanService power, SettingsService settings, MonitorService monitor,
        App app, LocalizationService loc, IBridgeFileDialogService dialogs)
    {
        return new MonitoringRpcHandler(
            new MonitoringRpcActions(
                () => hardware.GetSystemInfo(),
                () => app.GetHeavyAppStatus(),
                () => app.RefreshHeavyAppDetection(),
                () => app.GetAppPowerProfileStatus(),
                cancellationToken => dialogs.OpenFileAsync(
                    new BridgeOpenFileRequest(
                        loc.T("FilePicker_AppProfileTitle"),
                        loc.T("FilePicker_AppProfileFilter"),
                        CheckFileExists: true,
                        Multiselect: false),
                    cancellationToken),
                count => monitor.GetTopProcesses(count, app.ResourcePressure?.Current),
                () => MemoryStatusService.GetMemoryStatus(),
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
            updates.IsKnownReleaseAssetUrl,
            updates.DownloadUpdateAsync,
            app.IsHeavyAppSessionActive,
            app.DeferUpdateUntilGameEnds,
            (download, arguments, token) => app.UpdateInstallerLauncher.LaunchOrLegacyAsync(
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
        ThemeWebPalette palette = app.Theme.GetWebTheme().Palette;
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
            IdlePowerGuard = app.IdlePowerGuard.Current,
            CpuAutomation = app.CpuAutomationState,
            BatteryPower = batteryPower,
            BatteryHealth = batteryHealth.GetHealth(),
            Memory = MemoryStatusService.GetMemoryStatus(),
            SettingsJson = DiagnosticsReportService.SanitizeSettingsJson(settings.ReadSnapshot),
        };

        return DiagnosticsReportService.BuildReport(snapshot);
    }
}

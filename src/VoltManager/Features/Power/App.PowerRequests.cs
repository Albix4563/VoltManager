using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using VoltManager.Bridge;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Reliability;
using VoltManager.Services;

namespace VoltManager;

public partial class App
{
    /// <summary>Raised with the gaming-mode state after every change, so widget bridges can mirror it.</summary>
    public event Action<object>? GamingModeStateChanged;

    public PowerPlan? ActivePlan { get; private set; }
    public CpuAutomationState CpuAutomationState { get; private set; } = new();
    public event Action<PowerPlan?>? ActivePlanChanged;
    public event Action<ManualOverride?>? ManualOverrideChanged;
    public event Action<CpuAutomationState>? CpuAutomationStateChanged;
    public event Action<ActivePlanReasonState>? ActivePlanReasonChanged;
    public event Action<PowerPlanConflictNotification>? PowerPlanConflictDetected;

    public KeepAwakeState SetKeepAwake(bool enabled) => Awake.SetEnabled(enabled);

    // Gaming mode lives in MainWindow; widgets reach it through these so they work
    // even though their bridges are not wired to the main window.
    internal object GetGamingModeState()
        => Dispatcher.Invoke(() => _mainWindow?.GetGamingModeState() ?? new { active = false });

    internal Task<object?> SetGamingModeAsync(bool enabled)
        => Dispatcher.InvokeAsync(() => _mainWindow != null
                ? _mainWindow.SetGamingModeFromBridgeAsync(enabled)
                : throw new InvalidOperationException(Loc.T("Error_GamingControlUnavailable")))
            .Task.Unwrap();

    internal void NotifyGamingModeStateChanged(object state)
    {
        try { GamingModeStateChanged?.Invoke(state); }
        catch (Exception ex) { Logger.Error("Gaming mode state broadcast failed", ex); }
    }

    public bool SetManualOverride(
        PlanId plan,
        TimeSpan? duration,
        string source = "manual",
        string reasonCode = "manual_override")
        => PowerRequests.SetManualOverride(plan, duration, source, reasonCode);

    /// <summary>Removes any manual override and re-enables automation ("Automatico").</summary>
    public void SetAutomaticMode() => PowerRequests.SetAutomaticMode();

    public void ClearManualOverride() => PowerRequests.ClearManualOverride();

    public HeavyAppDetectionState GetHeavyAppStatus()
        => PowerRequests.GetHeavyAppStatus();

    public HeavyAppDetectionState RefreshHeavyAppDetection()
        => PowerRequests.RefreshHeavyAppDetection();

    /// <summary>True while a protected game/workload session, including teardown cooldown, is active.</summary>
    public bool IsHeavyAppSessionActive()
        => PowerRequests.IsProtectedWorkloadActive();

    /// <summary>
    /// Queues an update install URL for after the current game session ends.
    /// Overwrites any previous deferred URL (latest available installer wins).
    /// </summary>
    public void DeferUpdateUntilGameEnds(string downloadUrl)
        => UpdateCoordinator.DeferInstall(downloadUrl);

    public AppPowerProfileState GetAppPowerProfileStatus()
        => PowerRequests.GetAppPowerProfileStatus();

    public AppPowerProfileState RefreshAppPowerProfiles()
        => PowerRequests.RefreshAppPowerProfiles();

    public ActivePlanReasonState GetActivePlanReason()
        => PowerRequests.GetActivePlanReason();

    public PowerSourcePlanState GetPowerSourcePlanState()
        => PowerRequests.GetPowerSourcePlanState();

    public PowerSourcePlanState SetPowerSourcePlanSwitch(bool enabled)
        => PowerRequests.SetPowerSourcePlanSwitch(enabled);
}

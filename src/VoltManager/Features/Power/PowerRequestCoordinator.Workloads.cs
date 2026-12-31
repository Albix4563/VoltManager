using System.Globalization;
using VoltManager.Models;
using VoltManager.Performance;

namespace VoltManager.Features.Power;

public sealed partial class PowerRequestCoordinator
{
    private readonly TimedPlanSession _heavyAppSession = new(TimeSpan.FromSeconds(15));
    private readonly TimedPlanSession _appProfileSession = new(TimeSpan.FromSeconds(15));
    private string _heavyAppHistoryName = "";
    private string _heavyAppHistoryKind = "";
    private string _heavyAppHistoryReason = "";
    private string _appProfileHistoryName = "";
    private bool _appProfileKeepAwakeRequested;

    private bool HandleAppPowerProfiles(DateTime now)
    {
        if (!CallbackIsCurrent()) return true;
        var policy = Settings.ReadPowerPolicy();
        bool userOverrideActive = policy.Override?.IsActive(now) == true;
        bool canAutoSwitch = policy.MasterAutomationEnabled && policy.AppProfilesEnabled && !userOverrideActive;
        var state = AppProfiles.Current;
        if (!CallbackIsCurrent()) return true;

        if (canAutoSwitch && state.Active && state.TargetPlan != null)
        {
            var profileName = state.ActiveProfiles.FirstOrDefault()?.Name ?? "";
            if (_appProfileSession.Observe(ActivePlan?.PlanId, now))
                Automation.Reset();

            _appProfileHistoryName = profileName;
            var target = state.TargetPlan.Value;
            _planGuard.SetExpected(target, "appProfile", state.ActiveProfiles.FirstOrDefault()?.Name ?? "");
            if (ActivePlan?.PlanId == target)
                return true;

            if (CallbackIsCurrent() && Power.SetActivePlan(target, HistoryContext(
                    PlanHistoryCategory.Automatic,
                    "appProfile",
                    "profile_applied",
                    ("appName", profileName))))
                ReadActivePlanIfCurrent();
            return true;
        }

        if (_appProfileSession.Active)
        {
            if (canAutoSwitch && _appProfileSession.IsWithinGrace(now))
                return true;

            var previous = _appProfileSession.End();
            var profileName = _appProfileHistoryName;
            _appProfileHistoryName = "";
            _planGuard.ClearExpected("appProfile");
            Automation.Reset();

            if (!userOverrideActive && previous != null && ActivePlan?.PlanId != previous && CallbackIsCurrent() && Power.SetActivePlan(
                    previous.Value,
                    HistoryContext(
                        PlanHistoryCategory.Automatic,
                        "appProfile",
                        "profile_session_ended",
                        ("appName", profileName))))
                ReadActivePlanIfCurrent();
            return true;
        }

        return false;
    }

    private void SyncAppProfileKeepAwakeRequest(DateTime now)
    {
        var policy = Settings.ReadPowerPolicy();
        bool requested = policy.MasterAutomationEnabled
            && policy.AppProfilesEnabled
            && policy.Override?.IsActive(now) != true
            && AppProfiles.Current.Active
            && AppProfiles.Current.KeepAwakeRequested;
        if (CallbackIsCurrent()) SetAppProfileKeepAwakeRequest(requested);
    }

    private void SetAppProfileKeepAwakeRequest(bool requested)
    {
        if (_appProfileKeepAwakeRequested == requested)
            return;
        _setAwakeRequest(requested);
        _appProfileKeepAwakeRequested = requested;
    }

    private bool HandleHeavyAppDetection(DateTime now)
    {
        if (!CallbackIsCurrent()) return true;
        var policy = Settings.ReadPowerPolicy();
        bool userOverrideActive = policy.Override?.IsActive(now) == true;
        bool canAutoSwitch = policy.MasterAutomationEnabled && policy.HeavyAppDetectionEnabled && !userOverrideActive;
        var state = HeavyApps.Current;
        if (!CallbackIsCurrent()) return true;

        if (canAutoSwitch && state.PlanSwitchActive)
        {
            var activeProcess = state.ActiveProcesses.FirstOrDefault();
            if (_heavyAppSession.Observe(ActivePlan?.PlanId, now, honorGrace: state.GameActive))
                Automation.Reset();

            _heavyAppHistoryName = activeProcess?.Name ?? "";
            _heavyAppHistoryKind = activeProcess?.Kind ?? "";
            _heavyAppHistoryReason = activeProcess?.Reason ?? "";
            var target = state.TargetPlan;
            _planGuard.SetExpected(target, "heavyApp", state.ActiveProcesses.FirstOrDefault()?.Name ?? "");
            if (ActivePlan?.PlanId == target)
                return true;

            if (CallbackIsCurrent() && Power.SetActivePlan(target, HistoryContext(
                    PlanHistoryCategory.Automatic,
                    "heavyApp",
                    state.GameActive ? "game_load_detected" : "heavy_app_load_detected",
                    ("appName", activeProcess?.Name),
                    ("kind", activeProcess?.Kind),
                    ("detectionReason", activeProcess?.Reason))))
                ReadActivePlanIfCurrent();
            return true;
        }

        if (_heavyAppSession.Active)
        {
            if (canAutoSwitch && _heavyAppSession.IsWithinGrace(now))
                return true;

            var previous = _heavyAppSession.End();
            var appName = _heavyAppHistoryName;
            var kind = _heavyAppHistoryKind;
            var detectionReason = _heavyAppHistoryReason;
            _heavyAppHistoryName = "";
            _heavyAppHistoryKind = "";
            _heavyAppHistoryReason = "";
            _planGuard.ClearExpected("heavyApp");
            Automation.Reset();

            if (!userOverrideActive && previous != null && ActivePlan?.PlanId != previous && CallbackIsCurrent() && Power.SetActivePlan(
                    previous.Value,
                    HistoryContext(
                        PlanHistoryCategory.Automatic,
                        "heavyApp",
                        "heavy_app_session_ended",
                        ("appName", appName),
                        ("kind", kind),
                        ("detectionReason", detectionReason))))
                ReadActivePlanIfCurrent();
            return true;
        }

        return false;
    }
}

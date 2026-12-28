using System.Globalization;
using VoltManager.Models;
using VoltManager.Performance;

namespace VoltManager.Services;

public sealed partial class PowerRequestCoordinator
{
    private TimeSpan CpuAutomationSampleInterval()
    {
        return TimeSpan.FromSeconds(Settings.ReadSnapshot.CpuAutomation.SampleIntervalSeconds);
    }

    private void HandleCpuAutomation(MetricsSnapshot metrics, DateTime now)
    {
        if (!CallbackIsCurrent())
            return;

        var settings = Settings.ReadSnapshot;
        var target = Automation.Evaluate(_lastAverageCpu, now, ActivePlan?.PlanId, settings);
        var rule = target == null || string.IsNullOrWhiteSpace(Automation.CandidateRuleId)
            ? null
            : settings.Rules.FirstOrDefault(r => r.Id == Automation.CandidateRuleId);
        var context = target == null ? null : HistoryContext(
            PlanHistoryCategory.Automatic,
            "cpuAutomation",
            "cpu_rule_triggered",
            ("ruleId", rule?.Id),
            ("comparison", rule?.Comparison),
            ("thresholdPct", Invariant(rule?.ThresholdPct)),
            ("durationMinutes", Invariant(rule?.DurationMinutes)),
            ("averageCpu", Invariant(_lastAverageCpu)));

        if (target != null && CallbackIsCurrent() && Power.SetActivePlan(target.Value, context))
        {
            _fallbackPlanReason = new ActivePlanReasonState
            {
                Source = "cpuAutomation",
                Detail = Automation.CandidateRuleId ?? "",
                Plan = target.Value,
            };
            SetActivePlan(Power.GetActivePlan());
        }
    }

    private void PublishCpuAutomationState(DateTime now)
    {
        if (!CanPublish())
            return;

        var settings = Settings.ReadSnapshot;
        bool manualOverrideActive = settings.Override?.IsActive(now) == true;
        var candidate = string.IsNullOrWhiteSpace(Automation.CandidateRuleId)
            ? null
            : settings.Rules.FirstOrDefault(r => r.Id == Automation.CandidateRuleId);

        var next = new CpuAutomationState
        {
            Enabled = settings.MasterAutomationEnabled && !manualOverrideActive,
            SampleIntervalSeconds = settings.CpuAutomation.SampleIntervalSeconds,
            RawCpu = Math.Round(Automation.LastRawCpu, 1),
            AverageCpu = Math.Round(Automation.LastAverageCpu, 1),
            SampledAtUtc = Automation.LastSampledAtUtc,
            CandidateRuleId = Automation.CandidateRuleId,
            CandidateTargetPlan = candidate?.TargetPlan,
            ActivePlan = ActivePlan?.PlanId,
            ManualOverrideActive = manualOverrideActive,
        };
        bool changed = next with { SampledAtUtc = null } != CpuAutomationState with { SampledAtUtc = null };
        CpuAutomationState = next;
        if (changed)
            CpuAutomationStateChanged?.Invoke(next);
    }

    private bool HandleIdlePowerGuard(DateTime now)
    {
        if (!CallbackIsCurrent()) return true;
        var policy = Settings.ReadPowerPolicy();
        bool userOverrideActive = policy.Override?.IsActive(now) == true;
        var decision = IdlePowerGuard.Evaluate(
            ActivePlan?.PlanId,
            userOverrideActive,
            policy.MasterAutomationEnabled);

        if (decision.State.Active && !userOverrideActive)
            _planGuard.SetExpected(decision.State.TargetPlan, "idle", decision.State.Message);
        else
            _planGuard.ClearExpected("idle");

        if (decision.TargetPlan != null && CallbackIsCurrent() && Power.SetActivePlan(
                decision.TargetPlan.Value,
                HistoryContext(
                    PlanHistoryCategory.Automatic,
                    "idle",
                    decision.State.Message,
                    ("idleSeconds", Invariant(decision.State.IdleSeconds)),
                    ("idleMinutes", decision.State.IdleMinutes.ToString(CultureInfo.InvariantCulture)),
                    ("onlyOnBattery", decision.State.OnlyOnBattery.ToString()))))
            SetActivePlan(Power.GetActivePlan());

        if (decision.BlocksLowerPriority)
            Automation.Reset();
        return decision.BlocksLowerPriority;
    }

    private bool HandlePowerSourcePlans(DateTime now)
    {
        if (!CallbackIsCurrent()) return true;
        bool userOverrideActive = Settings.ReadPowerPolicy().Override?.IsActive(now) == true;
        var decision = PowerSourcePlans.Evaluate(ActivePlan?.PlanId, userOverrideActive);
        var expectedPowerSourcePlan = ExpectedPowerSourcePlan(decision);
        if (expectedPowerSourcePlan != null)
            _planGuard.SetExpected(expectedPowerSourcePlan.Value, "powerSource", decision.State.Message);
        else
            _planGuard.ClearExpected("powerSource");

        if (decision.TargetPlan != null && CallbackIsCurrent() && Power.SetActivePlan(
                decision.TargetPlan.Value,
                HistoryContext(
                    PlanHistoryCategory.Automatic,
                    "powerSource",
                    decision.State.Message,
                    ("pluggedIn", decision.State.PluggedIn.ToString()),
                    ("batteryPercent", decision.State.BatteryPercent?.ToString(CultureInfo.InvariantCulture)),
                    ("lowBatteryThresholdPercent", decision.State.LowBatteryThresholdPercent.ToString(CultureInfo.InvariantCulture)))))
            SetActivePlan(Power.GetActivePlan());

        if (decision.BlocksLowerPriority)
            Automation.Reset();
        return decision.BlocksLowerPriority;
    }

    private static PlanId? ExpectedPowerSourcePlan(PowerSourcePlanDecision decision)
    {
        if (!decision.BlocksLowerPriority) return null;
        if (decision.TargetPlan != null) return decision.TargetPlan.Value;
        if (decision.State.LowBatteryActive) return PlanId.PowerSaver;
        if (decision.State.Active && decision.State.PluggedIn) return decision.State.PluggedPlan;
        return null;
    }

    private PowerPlan? ReassertExpectedPlanIfNeeded(PowerPlan? current, DateTime now)
    {
        if (!_planGuard.ShouldReassert(current?.PlanId, now, out var conflict) || conflict == null)
            return current;

        var suspects = PowerPlanGuardService.FindLikelyInterferingProcesses();
        var enriched = PowerPlanGuardService.WithSuspectsAndMessage(conflict, suspects);
        Logger.Warn(enriched.Message);

        if (!Power.SetActivePlan(
                conflict.ExpectedPlan,
                HistoryContext(
                    PlanHistoryCategory.Automatic,
                    "planGuard",
                    "expected_plan_restored",
                    ("expectedSource", conflict.Source),
                    ("expectedDetail", conflict.Detail))))
            return current;

        var restored = Power.GetActivePlan();
        if (enriched.ShouldNotifyUser && CanPublish())
            PowerPlanConflictDetected?.Invoke(enriched);
        return restored ?? current;
    }
}

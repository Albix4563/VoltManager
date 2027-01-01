using VoltManager.Models;

namespace VoltManager.Features.Power;

public sealed record EnergyRpcActions
{
    public required Func<object> GetBatteryHealth { get; init; }
    public required Func<object> GetBatteryPower { get; init; }
    public required Func<IReadOnlyList<BatteryHistorySample>> GetBatteryHistory { get; init; }
    public required Func<object> GetDisplayBrightness { get; init; }
    public required Func<int, object> SetDisplayBrightness { get; init; }
    public required Func<DefaultPlansState> CheckDefaultPlans { get; init; }
    public required Func<IReadOnlyCollection<PlanAssociationRequest>, bool> AssociateDefaultPlans { get; init; }
    public required Func<bool> RestoreDefaultPlans { get; init; }
    public required Func<ExtraPlansReport> FindExtraPlans { get; init; }
    public required Func<IReadOnlyCollection<string>, DeleteExtraPlansResult> DeleteExtraPlans { get; init; }
    public required Action<IEnumerable<string>> DismissExtraPlans { get; init; }
    public required Func<object?> GetActivePlan { get; init; }
    public required Func<object> GetActivePlanReason { get; init; }
    public required Func<object> GetPlanHistory { get; init; }
    public required Func<long> ClearPlanHistory { get; init; }
    public required Func<object> ListPowerPlans { get; init; }
    public required Func<object> GetKeepAwakeState { get; init; }
    public required Func<bool, object> SetKeepAwake { get; init; }
    public required Func<bool, int, object> SetKeepAwakeSafety { get; init; }
    public required Func<object> GetCpuAutomationState { get; init; }
    public required Func<PlanId, TimeSpan?, bool> SetManualOverride { get; init; }
    public required Action ClearManualOverride { get; init; }
    public required Func<object?> GetManualOverride { get; init; }
    public required Func<object> GetPowerSourcePlanState { get; init; }
    public required Func<bool, object> SetPowerSourcePlanSwitch { get; init; }
    public required Func<object> GetScheduledPowerAction { get; init; }
    public required Action<ScheduledPowerActionType> ExecutePowerAction { get; init; }
    public required Func<TimeSpan, ScheduledPowerActionType, object> ScheduleAfter { get; init; }
    public required Func<TimeOnly, ScheduledPowerActionType, object> ScheduleDaily { get; init; }
    public required Func<object> CancelScheduledPowerAction { get; init; }
    public required Func<string?, object> GetPlanTimeouts { get; init; }
    public required Func<string?, object> GetPlanParameters { get; init; }
    public required Func<string, string, int, int, bool> SetPlanParameter { get; init; }
    public required Func<DateTime> UtcNow { get; init; }
}

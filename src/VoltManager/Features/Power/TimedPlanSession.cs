using VoltManager.Models;

namespace VoltManager.Features.Power;

internal sealed class TimedPlanSession(TimeSpan gracePeriod)
{
    private DateTime _lastSeenUtc;
    private bool _honorGrace;

    internal bool Active { get; private set; }
    internal PlanId? PreviousPlan { get; private set; }

    internal bool Observe(PlanId? currentPlan, DateTime now, bool honorGrace = true)
    {
        _lastSeenUtc = now;
        _honorGrace = honorGrace;
        if (Active) return false;
        Active = true;
        PreviousPlan = currentPlan;
        return true;
    }

    internal bool IsWithinGrace(DateTime now) => _honorGrace && now - _lastSeenUtc < gracePeriod;

    internal PlanId? End()
    {
        PlanId? previous = PreviousPlan;
        Active = false;
        PreviousPlan = null;
        _honorGrace = false;
        return previous;
    }
}

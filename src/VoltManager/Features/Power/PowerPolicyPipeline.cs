using VoltManager.Models;

namespace VoltManager.Services;

internal interface IPowerPolicyStage
{
    bool TryApply(DateTime now);
}

internal sealed class PowerPolicyPipeline(
    Func<DateTime, bool> powerSource,
    Func<DateTime, bool> idle,
    Func<DateTime, bool> appProfile,
    Func<DateTime, bool> heavyApp,
    Action<MetricsSnapshot, DateTime> cpuAutomation)
{
    private readonly IPowerPolicyStage[] _stages =
    [
        new Stage(powerSource), new Stage(idle), new Stage(appProfile), new Stage(heavyApp),
    ];

    internal bool TryApply(DateTime now)
    {
        foreach (var stage in _stages)
            if (stage.TryApply(now)) return true;
        return false;
    }

    internal void OnSample(MetricsSnapshot metrics, DateTime now, Func<bool> isCurrent)
    {
        if (!TryApply(now) && isCurrent())
            cpuAutomation(metrics, now);
    }

    private sealed class Stage(Func<DateTime, bool> apply) : IPowerPolicyStage
    {
        public bool TryApply(DateTime now) => apply(now);
    }
}

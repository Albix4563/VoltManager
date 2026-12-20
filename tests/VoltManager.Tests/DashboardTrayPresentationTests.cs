using VoltManager.Services;

namespace VoltManager.Tests;

public sealed class DashboardTrayPresentationTests
{
    private static string Wire(string token, string actual) => $"\"volt:dashboard-route:ready:{token}:{actual}\"";

    [Fact]
    public void OnlyTheArmedCoreNavigationAndCommittedControlsCanReveal()
    {
        object first = new(), second = new();
        using var open = new DashboardTrayPresentation("settings/general/interface", default);
        Assert.True(open.TryArm(first, 77, out var initial));
        Assert.False(open.TryArm(first, 77, out _));
        Assert.False(open.Accept(first, 77, "overview", Wire(initial, "overview"), out _));
        Assert.False(open.Accept(first, 77, "overview", Wire(initial, open.Target), out _));
        Assert.False(open.Accept(second, 77, open.Target, Wire(initial, open.Target), out _));
        Assert.False(open.Accept(first, 78, open.Target, Wire(initial, open.Target), out _));
        open.ResetDocument();
        Assert.False(open.Accept(first, 77, open.Target, Wire(initial, open.Target), out _));
        Assert.True(open.TryArm(second, 1, out var current));
        Assert.NotEqual(initial, current);
        Assert.False(open.Accept(second, 1, open.Target, Wire(initial, open.Target), out _));
        Assert.True(open.Accept(second, 1, open.Target, Wire(current, open.Target), out _));
    }

    [Fact]
    public void LateSchedulerSupersedesOnlyTheTargetAndDuplicatesJoinIt()
    {
        object core = new();
        using var open = new DashboardTrayPresentation("monitoring/hardware", default);
        Assert.True(open.TryArm(core, 7, out var previous));
        open.RequestScheduler();
        Assert.Equal("automations/scheduled", open.Target);
        Assert.True(open.TryArm(core, 7, out var now));
        open.RequestScheduler();
        Assert.False(open.TryArm(core, 7, out _));
        Assert.False(open.Accept(core, 7, "monitoring/hardware", Wire(previous, "monitoring/hardware"), out _));
        Assert.False(open.Accept(core, 7, "monitoring/hardware", Wire(now, "automations/scheduled"), out _));
        Assert.True(open.Accept(core, 7, "automations/scheduled", Wire(now, "automations/scheduled"), out _));
    }

    [Theory]
    [InlineData("monitoring/battery","monitoring/hardware",true)]
    [InlineData("power-plans/source/battery","power-plans/source",true)]
    [InlineData("monitoring/battery","power-plans/source",false)]
    [InlineData("settings/appearance","monitoring/hardware",false)]
    [InlineData("overview","setup",true)]
    [InlineData("overview","extra-plans",true)]
    [InlineData("overview","welcome",true)]
    [InlineData("overview","loading",false)]
    public void OnlySpecificCapabilityFallbacksOrActionableBlockersAreAllowed(string requested, string actual, bool allowed)
    {
        object core = new();
        using var open = new DashboardTrayPresentation(requested, default);
        Assert.True(open.TryArm(core, 5, out var token));
        Assert.Equal(allowed, open.Accept(core, 5, actual, Wire(token, actual), out _));
    }

    [Fact]
    public void QueuedReadyCannotBeatTheAbsoluteDeadlineOnABusyDispatcher()
    {
        var clock = new ManualClock();
        using var open = new DashboardTrayPresentation("overview", default, clock: clock);
        object core = new();
        open.TryArm(core, 1, out var token);
        clock.Seconds = 14;
        Assert.True(open.Accept(core, 1, "overview", Wire(token, "overview"), out _));
        clock.Seconds = 15; // Native timer callback has not run yet.
        Assert.False(open.Accept(core, 1, "overview", Wire(token, "overview"), out _));
        open.RequestScheduler();
        Assert.False(open.TryArm(core, 1, out _));
    }

    private sealed class ManualClock : TimeProvider
    {
        internal long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Fact]
    public async Task WatchdogsStartTogetherAndIgnoreLateCompletionsAfterClose()
    {
        var timers = new Dictionary<TimeSpan, TaskCompletionSource>();
        var fired = new List<string>();
        using var epoch = new CancellationTokenSource();
        using var open = new DashboardTrayPresentation("overview", epoch.Token,
            (time, _) => (timers[time] = new()).Task);
        var watch = open.StartDeadlines(() => fired.Add("slow"), () => fired.Add("retry"));
        open.RequestScheduler();
        object core = new();
        open.TryArm(core, 1, out _);
        open.ResetDocument();
        Assert.Equal(new[]{4d, 15d}, timers.Keys.Select(k => k.TotalSeconds));
        timers[TimeSpan.FromSeconds(4)].SetResult();
        Assert.Equal(new[]{"slow"}, fired);
        epoch.Cancel();
        timers[TimeSpan.FromSeconds(15)].SetResult(); // tick may already be queued on WPF
        await watch;
        Assert.Equal(new[]{"slow"}, fired);
        Assert.False(open.TryArm(core, 2, out _));
    }
}

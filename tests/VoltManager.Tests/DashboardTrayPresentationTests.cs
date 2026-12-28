
using VoltManager.Shell;
using VoltManager.WebView;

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

    [Fact]
    public void OnlyAnOwnedChallengeAndCurrentRouterChoiceCanRetargetWithinTheOriginalDeadline()
    {
        const string page = "https://app.local/index.html";
        object core = new(), other = new();
        var clock = new ManualClock();
        var route = new DashboardRouteSession();
        using var open = new DashboardTrayPresentation(DashboardRouteSession.Scheduler, default, clock: clock);
        route.Accept(core, core, page, page, DashboardRouteSession.JsonPrefix + "mounted:automations/scheduled\"");
        Assert.True(open.TryArm(core, 4, out var first));
        string selected = DashboardRouteSession.JsonPrefix + $"select:{first}:settings/general\"";
        Assert.False(open.TrySelect(core, 4, route, selected)); // No independent checkpoint for this choice.
        route.Accept(core, core, page, page, DashboardRouteSession.JsonPrefix + "settings/general\"");
        Assert.False(open.TrySelect(other, 4, route, selected));
        Assert.False(open.TrySelect(core, 5, route, selected));
        Assert.False(open.TrySelect(core, 4, route, selected.Replace("settings/general", "settings/unknown")));
        Assert.False(open.TrySelect(core, 4, route, selected.Replace("select:", "ready:")));

        clock.Seconds = 14;
        Assert.True(open.TrySelect(core, 4, route, selected));
        Assert.Equal("settings/general", open.Target);
        Assert.False(open.Accept(core, 4, DashboardRouteSession.Scheduler, Wire(first, DashboardRouteSession.Scheduler), out _));
        Assert.True(open.TryArm(core, 4, out var second));
        Assert.NotEqual(first, second);
        Assert.False(open.Accept(core, 4, open.Target, Wire(first, open.Target), out _));
        Assert.True(open.Accept(core, 4, open.Target, Wire(second, open.Target), out _));
        clock.Seconds = 15;
        Assert.False(open.Accept(core, 4, open.Target, Wire(second, open.Target), out _));
    }

    [Fact]
    public void NewSchedulerEvenOnTheSameTargetFencesAChoiceStillInTransit()
    {
        const string page = "https://app.local/index.html";
        object core = new();
        var route = new DashboardRouteSession();
        using var open = new DashboardTrayPresentation(DashboardRouteSession.Scheduler, default);
        route.Accept(core, core, page, page, DashboardRouteSession.JsonPrefix + "mounted:automations/scheduled\"");
        open.TryArm(core, 3, out var old);
        open.RequestScheduler(mounted: true); // User's earlier click is not yet known to the host.
        Assert.True(open.TryArm(core, 3, out var current));
        Assert.NotEqual(old, current);
        Assert.True(open.TakeSchedulerRedirect());
        Assert.False(open.TakeSchedulerRedirect());
        route.Accept(core, core, page, page, DashboardRouteSession.JsonPrefix + "settings/general\"");
        string Selection(string token) => DashboardRouteSession.JsonPrefix + $"select:{token}:settings/general\"";
        Assert.False(open.TrySelect(core, 3, route, Selection(old)));
        Assert.False(open.Accept(core, 3, route.CommittedRoute, Wire(old, "setup"), out _));
        route.RequestScheduler();
        Assert.False(open.TrySelect(core, 3, route, Selection(current))); // Not delivered to its router yet.
        route.MarkSchedulerPosted(); // The targeted reveal carries the Scheduler redirect.
        route.Accept(core, core, page, page, DashboardRouteSession.JsonPrefix + "automations/scheduled\"");
        route.Accept(core, core, page, page, DashboardRouteSession.JsonPrefix + "settings/general\"");
        Assert.True(open.TrySelect(core, 3, route, Selection(current))); // A subsequent real choice wins.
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

    [Fact]
    public async Task Soft_occlusion_cancels_both_ticks_and_resumes_only_the_remaining_visible_budget()
    {
        var clock = new ManualClock();
        var timers = new Dictionary<TimeSpan, TaskCompletionSource>();
        var fired = new List<string>();
        using var open = new DashboardTrayPresentation("settings/general", default,
            (time, _) => (timers[time] = new()).Task, clock);
        var first = open.StartDeadlines(() => fired.Add("slow"), () => fired.Add("timeout"));
        object core = new();
        open.TryArm(core, 1, out var old);
        clock.Seconds = 3;
        open.PauseDeadlines();
        foreach (var timer in timers.Values) timer.SetResult(); // Even if already queued by the dispatcher.
        await first;
        Assert.Empty(fired);
        clock.Seconds = 100;
        Assert.False(open.Expired);
        Assert.False(open.Accept(core, 1, open.Target, Wire(old, open.Target), out _));
        Assert.False(open.TryArm(core, 1, out _));

        timers.Clear();
        var resumed = open.StartDeadlines(() => fired.Add("slow"), () => fired.Add("timeout"));
        Assert.Equal(new[]{1d, 12d}, timers.Keys.Select(k => k.TotalSeconds));
        Assert.True(open.TryArm(core, 1, out var fresh));
        Assert.NotEqual(old, fresh);
        timers[TimeSpan.FromSeconds(1)].SetResult();
        clock.Seconds = 112;
        Assert.True(open.Expired);
        timers[TimeSpan.FromSeconds(12)].SetResult();
        await resumed;
        Assert.Equal(new[]{"slow", "timeout"}, fired);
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
            (time, _) => (timers[time] = new()).Task, new ManualClock());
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

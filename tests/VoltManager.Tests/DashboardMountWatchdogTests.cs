using VoltManager.Services;

namespace VoltManager.Tests;

public sealed class DashboardMountWatchdogTests
{
    private sealed class ManualDelay
    {
        internal readonly List<(TimeSpan Delay, CancellationToken Token, TaskCompletionSource Tick)> Timers = [];
        internal Task Wait(TimeSpan delay, CancellationToken token)
        {
            var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Timers.Add((delay, token, tick));
            // Deliberately allow an already queued tick to arrive after cancellation.
            return tick.Task;
        }
    }

    [Fact]
    public async Task Only_a_successful_owned_document_without_a_mount_offers_one_bounded_retry()
    {
        var clock = new ManualDelay();
        var watch = new DashboardMountWatchdog(clock.Wait);
        int retries = 0;
        await watch.OnNavigationSucceededAsync(8, default, () => retries++); // tray-only / about:blank
        watch.Reset(8, dashboard: false); // a real navigation to a different document
        watch.ContentLoading(8);
        await watch.OnNavigationSucceededAsync(8, default, () => retries++);
        Assert.False(watch.CanReceiveCheckpoints);
        watch.Reset(9);
        watch.ContentLoading(8);
        Assert.False(watch.CanReceiveCheckpoints);
        watch.ContentLoading(9);
        await watch.OnNavigationSucceededAsync(8, default, () => retries++);
        Assert.Empty(clock.Timers);
        Task deadline = watch.OnNavigationSucceededAsync(9, default, () => retries++);
        await watch.OnNavigationSucceededAsync(9, default, () => retries++);
        var timer = Assert.Single(clock.Timers);
        Assert.InRange(timer.Delay, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(8));
        Assert.Equal(0, retries);
        timer.Tick.SetResult();
        await deadline;
        Assert.Equal(1, retries);
        Assert.False(watch.CanReceiveCheckpoints); // a late mount cannot expose this failed document
        await watch.OnNavigationSucceededAsync(9, default, () => retries++);
        Assert.Single(clock.Timers);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mount_before_or_after_navigation_completion_never_surfaces_an_error(bool mountFirst)
    {
        var clock = new ManualDelay();
        var watch = new DashboardMountWatchdog(clock.Wait);
        watch.Reset(4);
        watch.ContentLoading(4);
        int retries = 0;
        if (mountFirst) watch.Mounted();
        Task deadline = watch.OnNavigationSucceededAsync(4, default, () => retries++);
        if (!mountFirst)
        {
            watch.Mounted();
            var timer = Assert.Single(clock.Timers);
            Assert.True(timer.Token.IsCancellationRequested);
            timer.Tick.SetResult();
        }
        else Assert.Empty(clock.Timers);
        await deadline;
        Assert.Equal(0, retries);
        Assert.True(watch.CanReceiveCheckpoints); // ordinary route updates remain usable
    }

    [Fact]
    public async Task Same_navigation_id_on_a_replacement_cannot_be_failed_by_the_retired_tick()
    {
        var clock = new ManualDelay();
        var watch = new DashboardMountWatchdog(clock.Wait);
        int oldErrors = 0, newErrors = 0;
        watch.Reset(1);
        watch.ContentLoading(1);
        Task old = watch.OnNavigationSucceededAsync(1, default, () => oldErrors++);
        watch.Reset(); // tray / retry / retire
        Assert.False(watch.CanReceiveCheckpoints);
        Assert.True(clock.Timers[0].Token.IsCancellationRequested);
        watch.Reset(1);
        watch.ContentLoading(1);
        using var lifetime = new CancellationTokenSource();
        Task next = watch.OnNavigationSucceededAsync(1, lifetime.Token, () => newErrors++);
        clock.Timers[0].Tick.SetResult();
        await old;
        Assert.True(watch.CanReceiveCheckpoints);
        lifetime.Cancel(); // even a delivered tick cannot outlive the controller
        clock.Timers[1].Tick.SetResult();
        await next;
        Assert.Equal(0, oldErrors);
        Assert.Equal(0, newErrors);
    }
}

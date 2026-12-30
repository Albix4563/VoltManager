using System.IO;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Models;
using VoltManager.Shell;

namespace VoltManager.Tests;

public sealed class RelativePowerDeadlineTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromMinutes(1);

    [Fact]
    public void Queued_callback_after_sleep_never_dispatches_a_stale_action()
    {
        using var timer = new Scenario();
        timer.Clock.Advance(TimeSpan.FromHours(4));
        timer.Clock.Latest.Fire();

        Assert.Empty(timer.Actions);
        Assert.False(timer.Service.GetState().Enabled);
        Assert.Equal(1, timer.Warnings);
    }

    [Theory]
    [InlineData(1)]   // subscriber blocks / PC sleeps
    [InlineData(-1)]  // clock moves backward after the schedule was consumed
    public void Deadline_is_checked_again_after_a_slow_state_subscriber(int direction)
    {
        using var timer = new Scenario();
        timer.Clock.Advance(Delay);
        timer.Service.StateChanged += _ => timer.Clock.Advance(TimeSpan.FromMinutes(5 * direction));
        timer.Clock.Latest.Fire();

        Assert.Empty(timer.Actions);
        Assert.False(timer.Service.GetState().Enabled);
        Assert.Equal(1, timer.Warnings);
    }

    [Theory]
    [InlineData(0L, true)]
    [InlineData(30L * TimeSpan.TicksPerSecond, true)]
    [InlineData(30L * TimeSpan.TicksPerSecond + 1, false)]
    public void Resume_and_timer_share_the_inclusive_dispatch_boundary(long lateTicks, bool valid)
    {
        using var timer = new Scenario();
        var original = timer.Clock.Latest;
        timer.Clock.Advance(Delay + TimeSpan.FromTicks(lateTicks));
        timer.Service.RecheckAfterResume();
        Assert.Empty(timer.Actions); // never dispatch inline on the Windows event thread
        if (valid) Assert.Equal(TimeSpan.Zero, timer.Clock.Latest.DueTime);
        timer.Clock.Latest.Fire();
        original.Fire(); // simulate already queued callback, despite Dispose
        timer.Service.RecheckAfterResume();
        Assert.Equal(valid ? 1 : 0, timer.Actions.Count);
        Assert.Equal(valid ? 0 : 1, timer.Warnings);
        Assert.False(timer.Service.GetState().Enabled);
    }

    [Fact]
    public void Early_resume_and_early_timer_rearm_for_the_remaining_utc_interval()
    {
        using var timer = new Scenario();
        var beforeSleep = timer.Clock.Latest;
        timer.Clock.Advance(TimeSpan.FromSeconds(20));
        timer.Service.RecheckAfterResume();
        Assert.Equal(TimeSpan.FromSeconds(10), timer.Clock.Latest.DueTime);
        beforeSleep.Fire();
        timer.Clock.Advance(TimeSpan.FromSeconds(35));
        timer.Clock.Latest.Fire(); // early tick, e.g. wall-clock adjustment
        Assert.Equal(TimeSpan.FromSeconds(5), timer.Clock.Latest.DueTime);
        Assert.True(timer.Service.GetState().Enabled);
        Assert.Empty(timer.Actions);
        timer.Clock.Advance(TimeSpan.FromSeconds(5));
        var last = timer.Clock.Latest;
        last.Fire();
        last.Fire();
        Assert.Equal(ScheduledPowerActionType.Shutdown, Assert.Single(timer.Actions));
        Assert.Equal(0, timer.Warnings);
    }

    [Fact]
    public void Competing_resume_and_stale_ticks_discard_and_notify_only_once_even_after_restart()
    {
        using var timer = new Scenario();
        var queued = timer.Clock.Latest;
        timer.Clock.Advance(TimeSpan.FromDays(2));
        Parallel.Invoke(timer.Service.RecheckAfterResume, queued.Fire, timer.Service.RecheckAfterResume, queued.Fire);
        var persisted = new SettingsService(timer.SettingsPath).Current.AutoShutdown;
        Assert.False(persisted.Enabled);
        Assert.Null(persisted.ExecuteAtUtc);
        timer.Service.Stop();
        timer.Service.Start();
        queued.Fire();
        Assert.Empty(timer.Actions);
        Assert.Equal(1, timer.Warnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_replacement_or_stop_in_the_subscriber_wins_before_dispatch(bool stop)
    {
        using var timer = new Scenario();
        timer.Clock.Advance(Delay);
        var old = timer.Clock.Latest;
        timer.Service.StateChanged += state =>
        {
            if (state.Enabled) return;
            if (stop) timer.Service.Stop();
            else timer.Service.ScheduleAfter(Delay, ScheduledPowerActionType.Restart);
        };
        old.Fire();
        old.Fire();
        Assert.Empty(timer.Actions);
        Assert.Equal(0, timer.Warnings);
        if (!stop)
        {
            Assert.True(timer.Service.GetState().Enabled);
            Assert.Equal(ScheduledPowerActionType.Restart, timer.Service.GetState().Action);
        }
    }

    [Fact]
    public void Cold_start_does_not_replay_even_a_recently_expired_action()
    {
        using var timer = new Scenario();
        timer.Service.Stop();
        timer.Clock.Advance(Delay + TimeSpan.FromSeconds(1));
        timer.Service.Start();
        timer.Service.RecheckAfterResume();
        timer.Clock.Latest.Fire();
        Assert.Empty(timer.Actions);
        Assert.False(timer.Service.GetState().Enabled);
        Assert.Equal(1, timer.Warnings);
    }

    [Fact]
    public void Resume_leaves_daily_schedules_untouched()
    {
        using var timer = new Scenario();
        var old = timer.Clock.Latest;
        timer.Service.ScheduleDaily(new TimeOnly(23, 45), ScheduledPowerActionType.Sleep);
        timer.Clock.Advance(TimeSpan.FromDays(1));
        timer.Service.RecheckAfterResume();
        old.Fire();
        var state = timer.Service.GetState();
        Assert.True(state.Enabled);
        Assert.Equal(ScheduledPowerMode.Daily, state.Mode);
        Assert.Equal("23:45", state.DailyTime);
        Assert.Equal(0, timer.Warnings);
        Assert.Empty(timer.Actions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_failed_settings_write_never_replays_a_claimed_action(bool overdueAtResume)
    {
        using var timer = new Scenario();
        var original = timer.Clock.Latest;
        timer.Clock.Advance(Delay);
        if (overdueAtResume) timer.Clock.Advance(TimeSpan.FromHours(2));
        // Exercise real persistence failure without changing any account's settings.
        string blocked = timer.SettingsPath + ".tmp";
        Directory.CreateDirectory(blocked);
        try
        {
            if (overdueAtResume) timer.Service.RecheckAfterResume();
            else original.Fire();
            Assert.False(timer.Service.GetState().Enabled);
            Assert.Equal(1, timer.Warnings);
            timer.Service.Stop();
            timer.Service.Start();
            if (overdueAtResume) timer.Clock.Advance(TimeSpan.FromHours(-2));
            timer.Service.RecheckAfterResume();
            original.Fire();
            Assert.Empty(timer.Actions);
            Assert.Equal(1, timer.Warnings);
        }
        finally { Directory.Delete(blocked); }

        timer.Service.RecheckAfterResume(); // retry only the failed save
        Assert.False(new SettingsService(timer.SettingsPath).Current.AutoShutdown.Enabled);
        timer.Service.ScheduleAfter(Delay, ScheduledPowerActionType.Restart);
        timer.Clock.Advance(Delay);
        timer.Clock.Latest.Fire();
        Assert.Equal(ScheduledPowerActionType.Restart, Assert.Single(timer.Actions));
        Assert.Equal(1, timer.Warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Startup_warning_reaches_tray_once_regardless_of_window_ready_order(bool windowReadyFirst)
    {
        using var timer = new Scenario();
        timer.Service.Stop();
        timer.Clock.Advance(Delay);
        var notice = new DeferredTrayNotice();
        timer.Service.RelativeScheduleDiscarded += notice.Request;
        int shown = 0;
        if (windowReadyFirst) notice.Attach(() => shown++);

        timer.Service.Start(); // a dispatcher callback can run inside MainWindow.Show
        if (!windowReadyFirst)
        {
            Assert.Equal(0, shown);
            notice.Attach(() => shown++);
        }
        timer.Service.RecheckAfterResume();
        Assert.Equal(1, shown);
        Assert.Empty(timer.Actions);
    }

    [Fact]
    public void Timer_reaches_utc_deadline_if_windows_never_signals_resume()
    {
        using var timer = new Scenario(TimeSpan.FromHours(4));
        timer.Clock.AdvanceRunningTime(TimeSpan.FromHours(2));
        timer.Clock.Advance(TimeSpan.FromMinutes(30)); // asleep: wall time advances, timer time doesn't
        timer.Clock.AdvanceRunningTime(TimeSpan.FromMinutes(90) - TimeSpan.FromSeconds(1));
        Assert.Empty(timer.Actions);

        timer.Clock.AdvanceRunningTime(TimeSpan.FromSeconds(1));

        Assert.Equal(ScheduledPowerActionType.Shutdown, Assert.Single(timer.Actions));
        Assert.Equal(0, timer.Warnings);
        Assert.False(timer.Service.GetState().Enabled);
    }

    [Fact]
    public void Timer_discards_past_the_grace_window_if_windows_never_signals_resume()
    {
        using var timer = new Scenario(TimeSpan.FromHours(4));
        timer.Clock.AdvanceRunningTime(TimeSpan.FromHours(2));
        timer.Clock.Advance(TimeSpan.FromHours(3)); // resume silently an hour after UTC deadline
        timer.Clock.AdvanceRunningTime(TimeSpan.FromSeconds(15));

        Assert.Empty(timer.Actions);
        Assert.False(timer.Service.GetState().Enabled);
        Assert.Equal(1, timer.Warnings);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("daily")]
    [InlineData("relative")]
    public void A_failed_timer_edit_never_rearms_the_superseded_action_on_resume(string edit)
    {
        using var timer = new Scenario();
        var original = timer.Clock.Latest;
        string blocked = timer.SettingsPath + ".tmp";
        Directory.CreateDirectory(blocked);
        try
        {
            var failure = Record.Exception(() => ApplyTimerEdit(timer.Service, edit));
            Assert.True(failure is IOException or UnauthorizedAccessException);
            timer.Clock.Advance(Delay - TimeSpan.FromSeconds(1));
            timer.Service.RecheckAfterResume();
            timer.Service.Stop();
            timer.Service.Start();
            Assert.Same(original, timer.Clock.Latest);
            Assert.False(timer.Service.GetState().Enabled);
        }
        finally { Directory.Delete(blocked); }

        // Even when the original UTC deadline remains inside its grace window,
        // restoring write access must only save the cancellation, not execute it.
        timer.Clock.Advance(TimeSpan.FromSeconds(1));
        original.Fire();
        timer.Service.RecheckAfterResume();
        timer.Clock.Latest.Fire();
        Assert.Empty(timer.Actions);
        Assert.False(new SettingsService(timer.SettingsPath).Current.AutoShutdown.Enabled);
        Assert.Equal(0, timer.Warnings);
    }

    [Theory]
    [InlineData("daily")]
    [InlineData("relative")]
    public void A_successful_new_schedule_replaces_the_pending_clear(string edit)
    {
        using var timer = new Scenario();
        var original = timer.Clock.Latest;
        string blocked = timer.SettingsPath + ".tmp";
        Directory.CreateDirectory(blocked);
        try
        {
            var failure = Record.Exception(() => timer.Service.Cancel());
            Assert.True(failure is IOException or UnauthorizedAccessException);
        }
        finally { Directory.Delete(blocked); }

        ApplyTimerEdit(timer.Service, edit);
        original.Fire();
        timer.Service.RecheckAfterResume();
        timer.Service.Stop();
        timer.Service.Start();
        Assert.True(timer.Service.GetState().Enabled);
        if (edit == "relative")
        {
            timer.Clock.AdvanceRunningTime(Delay);
            Assert.Equal(ScheduledPowerActionType.Restart, Assert.Single(timer.Actions));
        }
        else
        {
            Assert.Equal(ScheduledPowerMode.Daily, timer.Service.GetState().Mode);
            Assert.Equal("23:45", timer.Service.GetState().DailyTime);
            Assert.Empty(timer.Actions);
        }
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("daily")]
    [InlineData("stop")]
    public void Relative_polling_stops_once_its_timer_is_not_active(string edit)
    {
        using var timer = new Scenario();
        var first = timer.Clock.Latest;
        timer.Clock.AdvanceRunningTime(TimeSpan.FromSeconds(15));
        var last = timer.Clock.Latest;
        Assert.NotSame(first, last); // prove polling was active before cancellation
        ApplyTimerEdit(timer.Service, edit);
        timer.Clock.AdvanceRunningTime(TimeSpan.FromHours(3));
        timer.Service.RecheckAfterResume();
        last.Fire();

        Assert.Same(last, timer.Clock.Latest);
        Assert.Empty(timer.Actions);
        Assert.Equal(0, timer.Warnings);
    }

    private static void ApplyTimerEdit(ScheduledPowerActionService service, string edit)
    {
        switch (edit)
        {
            case "cancel": service.Cancel(); break;
            case "daily": service.ScheduleDaily(new TimeOnly(23, 45), ScheduledPowerActionType.Sleep); break;
            case "relative": service.ScheduleAfter(Delay, ScheduledPowerActionType.Restart); break;
            case "stop": service.Stop(); break;
            default: throw new ArgumentOutOfRangeException(nameof(edit));
        }
    }

    private sealed class Scenario : IDisposable, IPowerActionExecutor
    {
        internal readonly ManualTime Clock = new();
        internal readonly List<ScheduledPowerActionType> Actions = new();
        internal readonly ScheduledPowerActionService Service;
        internal readonly string SettingsPath;
        internal int Warnings;

        internal Scenario(TimeSpan? delay = null)
        {
            Service = new ScheduledPowerActionService(TestSettings.Create(out SettingsPath), this, Clock, Clock);
            Service.RelativeScheduleDiscarded += () => Interlocked.Increment(ref Warnings);
            Service.Start();
            Service.ScheduleAfter(delay ?? Delay, ScheduledPowerActionType.Shutdown);
        }

        public void Execute(ScheduledPowerActionType action) { lock (Actions) Actions.Add(action); }
        public void Dispose() => Service.Dispose();
    }

    private sealed class ManualTime : TimeProvider, ISystemClock
    {
        public DateTime UtcNow { get; private set; } = DateTime.UnixEpoch;
        internal void Advance(TimeSpan by) => UtcNow += by;
        internal void AdvanceRunningTime(TimeSpan duration)
        {
            while (Latest is { IsActive: true } timer && duration >= timer.Remaining)
            {
                Advance(timer.Remaining);
                duration -= timer.Remaining;
                timer.Fire();
            }
            if (Latest is { IsActive: true } pending) pending.Remaining -= duration;
            Advance(duration);
        }

        internal QueuedTimer Latest { get; private set; } = null!;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => Latest = new QueuedTimer(() => callback(state), dueTime);
    }

    private sealed class QueuedTimer(Action callback, TimeSpan dueTime) : ITimer
    {
        public TimeSpan DueTime { get; } = dueTime;
        public TimeSpan Remaining { get; set; } = dueTime;
        public bool IsActive { get; private set; } = true;
        public void Fire()
        {
            IsActive = false;
            callback(); // a queued tick survives Dispose
        }
        public void Dispose() => IsActive = false;
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
    }
}

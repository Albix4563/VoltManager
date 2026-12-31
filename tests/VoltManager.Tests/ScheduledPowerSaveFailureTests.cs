using System.Globalization;
using System.IO;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Models;
using VoltManager.Shell;

namespace VoltManager.Tests;

public sealed class ScheduledPowerSaveFailureTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Failed_daily_marker_neither_dispatches_nor_changes_saved_settings_and_can_recover(bool recoverInMinute)
    {
        using var rig = new Scenario();
        rig.StartDaily();
        int warnings = 0;
        rig.Service.DailyScheduleSaveFailed += () => warnings++;
        byte[] before = File.ReadAllBytes(rig.Path);
        rig.Block();
        rig.Time.Tick();
        rig.Time.Tick();
        Assert.Equal(0, rig.Executor.Count);
        Assert.Equal(1, warnings);
        Assert.Null(rig.Settings.Current.AutoShutdown.LastTriggeredLocalDate);
        Assert.Equal(before, File.ReadAllBytes(rig.Path));

        rig.Unblock();
        if (!recoverInMinute) rig.Time.UtcNow += TimeSpan.FromMinutes(2);
        rig.Time.Tick();
        rig.Time.Tick();
        Assert.Equal(recoverInMinute ? 1 : 0, rig.Executor.Count);
        Assert.Equal(1, warnings);
        string? expectedDay = recoverInMinute ? rig.Time.UtcNow.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        Assert.Equal(expectedDay, new SettingsService(rig.Path).Current.AutoShutdown.LastTriggeredLocalDate);
    }

    [Fact]
    public void Daily_save_failure_before_tray_start_is_delivered_once_when_the_icon_is_ready()
    {
        using var rig = new Scenario();
        var deferred = new DeferredTrayNotice();
        rig.Service.DailyScheduleSaveFailed += deferred.Request;
        rig.StartDaily();
        rig.Block();
        rig.Time.Tick();
        rig.Time.Tick();
        int shown = 0;
        deferred.Attach(() => shown++);
        Assert.Equal(1, shown);
        rig.Unblock();
        rig.Time.Tick();
        rig.Time.Tick();
        Assert.Equal(1, shown);
        Assert.Equal(1, rig.Executor.Count);
    }

    [Fact]
    public void Warning_is_outside_the_lock_and_a_broken_listener_does_not_prevent_later_recovery()
    {
        using var rig = new Scenario();
        rig.StartDaily();
        bool otherThreadReadState = false;
        int warnings = 0;
        rig.Service.DailyScheduleSaveFailed += () =>
        {
            warnings++;
            // The real tray can use another thread that needs the scheduler lock.
            var thread = new Thread(() => rig.Service.GetState()) { IsBackground = true };
            thread.Start();
            otherThreadReadState = thread.Join(TimeSpan.FromSeconds(2));
            throw new InvalidOperationException("Synthetic notification failure");
        };
        rig.Block();
        rig.Time.Tick();
        Assert.True(otherThreadReadState);
        Assert.Equal(1, warnings);
        Assert.Equal(0, rig.Executor.Count);
        rig.Unblock();
        rig.Time.Tick();
        Assert.Equal(1, rig.Executor.Count);
    }

    [Fact]
    public void New_schedule_or_new_day_can_warn_again_but_stale_callbacks_cannot_warn_or_dispatch()
    {
        using var rig = new Scenario();
        rig.StartDaily();
        int warnings = 0;
        rig.Service.DailyScheduleSaveFailed += () => warnings++;
        var oldTick = rig.Time.Tick;
        rig.Block();
        oldTick();
        rig.Time.UtcNow += TimeSpan.FromDays(1);
        oldTick();
        oldTick();
        Assert.Equal(2, warnings);
        rig.Unblock();
        rig.StartDaily();
        rig.Block();
        oldTick();
        Assert.Equal(2, warnings);
        rig.Time.Tick();
        Assert.Equal(3, warnings);
        rig.Service.Stop();
        rig.Time.Tick();
        Assert.Equal(3, warnings);
        Assert.Equal(0, rig.Executor.Count);
    }

    [Fact]
    public void Exit_must_still_cancel_the_persisted_timer_after_each_failed_attempt()
    {
        using var rig = new Scenario();
        rig.Service.ScheduleAfter(TimeSpan.FromMinutes(5), ScheduledPowerActionType.Sleep);
        byte[] before = File.ReadAllBytes(rig.Path);
        rig.Block();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            Assert.True(rig.Service.HasRelativeScheduleToCancelOnExit);
            Assert.True(Record.Exception(() => rig.Service.Cancel()) is IOException or UnauthorizedAccessException);
            Assert.False(rig.Service.GetState().Enabled); // the pending work must not run in this process
            Assert.Equal(before, File.ReadAllBytes(rig.Path));
        }
        rig.Unblock();
        Assert.True(rig.Service.HasRelativeScheduleToCancelOnExit);
        rig.Service.Cancel();
        Assert.False(rig.Service.HasRelativeScheduleToCancelOnExit);
        Assert.False(new SettingsService(rig.Path).Current.AutoShutdown.Enabled);
        Assert.Equal(0, rig.Executor.Count);
    }

    [Theory]
    [InlineData(-1L, false)]
    [InlineData(0L, false)]
    [InlineData(1L, true)]
    [InlineData(7L * TimeSpan.TicksPerDay, true)]
    [InlineData(7L * TimeSpan.TicksPerDay + 1, false)]
    public void Exit_gate_matches_fresh_start_at_relative_deadline_boundaries(long remainingTicks, bool canRearm)
    {
        using var rig = new Scenario();
        rig.Settings.Update(settings =>
        {
            settings.AutoShutdown.Enabled = true;
            settings.AutoShutdown.Mode = ScheduledPowerMode.Relative;
            settings.AutoShutdown.ExecuteAtUtc = rig.Time.UtcNow.AddTicks(remainingTicks);
        });
        byte[] before = File.ReadAllBytes(rig.Path);
        Assert.Equal(canRearm, rig.Service.HasRelativeScheduleToCancelOnExit);
        Assert.Equal(before, File.ReadAllBytes(rig.Path));

        var clock = new Clock { UtcNow = rig.Time.UtcNow };
        using var restarted = new ScheduledPowerActionService(new SettingsService(rig.Path), rig.Executor, clock, clock, clock);
        restarted.Start();
        Assert.Equal(canRearm ? 1 : 0, clock.TimerCount);
        Assert.Equal(0, rig.Executor.Count);
    }

    [Fact]
    public void Missing_relative_deadline_is_normalized_to_disabled_and_does_not_block_exit_or_rearm()
    {
        using var rig = new Scenario();
        rig.Settings.Update(settings =>
        {
            settings.AutoShutdown.Enabled = true;
            settings.AutoShutdown.Mode = ScheduledPowerMode.Relative;
            settings.AutoShutdown.ExecuteAtUtc = null;
        });
        Assert.False(rig.Settings.ReadSnapshot.AutoShutdown.Enabled);
        Assert.False(rig.Service.HasRelativeScheduleToCancelOnExit);

        var clock = new Clock { UtcNow = rig.Time.UtcNow };
        using var restarted = new ScheduledPowerActionService(new SettingsService(rig.Path), rig.Executor, clock, clock, clock);
        restarted.Start();
        Assert.Equal(0, clock.TimerCount);
        Assert.Equal(0, rig.Executor.Count);
    }

    [Fact]
    public void Expired_timer_with_failed_clear_does_not_block_exit_or_rearm_even_while_store_is_blocked()
    {
        using var rig = new Scenario();
        var state = rig.Service.ScheduleAfter(TimeSpan.FromMinutes(5), ScheduledPowerActionType.Sleep);
        byte[] before = File.ReadAllBytes(rig.Path);
        rig.Block();
        rig.Time.UtcNow = state.ExecuteAtUtc!.Value.AddTicks(1);
        rig.Time.Tick();
        Assert.False(rig.Service.GetState().Enabled);
        Assert.True(rig.Settings.ReadSnapshot.AutoShutdown.Enabled);
        Assert.False(rig.Service.HasRelativeScheduleToCancelOnExit);

        var clock = new Clock { UtcNow = rig.Time.UtcNow };
        using var restarted = new ScheduledPowerActionService(new SettingsService(rig.Path), rig.Executor, clock, clock, clock);
        restarted.Start();
        Assert.Equal(0, clock.TimerCount);
        Assert.Equal(0, rig.Executor.Count);
        Assert.Equal(before, File.ReadAllBytes(rig.Path));

        rig.Unblock();
        restarted.RecheckAfterResume();
        Assert.False(new SettingsService(rig.Path).Current.AutoShutdown.Enabled);
        Assert.Equal(0, rig.Executor.Count);
    }

    private sealed class Scenario : IDisposable
    {
        public readonly Clock Time = new();
        public readonly Executor Executor = new();
        public readonly string Path;
        public readonly SettingsService Settings;
        public readonly ScheduledPowerActionService Service;

        public Scenario()
        {
            Settings = TestSettings.Create(out Path);
            Service = new(Settings, Executor, Time, Time, Time);
            Service.Start();
        }

        public void StartDaily() => Service.ScheduleDaily(TimeOnly.FromDateTime(Time.UtcNow.ToLocalTime()), ScheduledPowerActionType.Sleep);
        public void Block() => Directory.CreateDirectory(Path + ".tmp");
        public void Unblock() => Directory.Delete(Path + ".tmp");
        public void Dispose()
        {
            Service.Dispose();
            Directory.Delete(System.IO.Path.GetDirectoryName(Path)!, recursive: true);
        }
    }

    private sealed class Clock : TimeProvider, ISystemClock
    {
        public DateTime UtcNow { get; set; } = new(2025, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        public int TimerCount { get; private set; }
        public Action Tick { get; private set; } = () => throw new InvalidOperationException("No timer armed");
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            TimerCount++;
            Tick = () => callback(state); // A queued callback can outlive Dispose.
            return new TimerStub();
        }

        private sealed class TimerStub : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class Executor : IPowerActionExecutor
    {
        public int Count { get; private set; }
        public void Execute(ScheduledPowerActionType action) { Assert.Equal(ScheduledPowerActionType.Sleep, action); Count++; }
    }
}

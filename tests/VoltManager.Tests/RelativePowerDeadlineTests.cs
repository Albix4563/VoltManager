using System.Reflection;
using VoltManager.Features.Power;
using VoltManager.Models;

namespace VoltManager.Tests;

public sealed class RelativePowerDeadlineTests
{
    [Fact]
    public void Queued_callback_after_sleep_never_dispatches_a_stale_action()
    {
        var clock = new ManualClock();
        var executor = new RecordingExecutor();
        using var service = new ScheduledPowerActionService(TestSettings.Create(), executor, clock);
        service.Start();
        service.ScheduleAfter(TimeSpan.FromMinutes(1), ScheduledPowerActionType.Shutdown);

        // A Windows relative timer can still have a queued tick after hours asleep.
        clock.UtcNow += TimeSpan.FromHours(4);
        FireQueuedCallback(service);

        Assert.Empty(executor.Actions);
        Assert.False(service.GetState().Enabled);
    }

    [Fact]
    public void Deadline_is_checked_again_after_a_slow_state_subscriber()
    {
        var clock = new ManualClock();
        var executor = new RecordingExecutor();
        using var service = new ScheduledPowerActionService(TestSettings.Create(), executor, clock);
        service.Start();
        service.ScheduleAfter(TimeSpan.FromMinutes(1), ScheduledPowerActionType.Restart);
        clock.UtcNow += TimeSpan.FromMinutes(1);
        service.StateChanged += _ => clock.UtcNow += TimeSpan.FromMinutes(5);

        FireQueuedCallback(service);

        Assert.Empty(executor.Actions);
        Assert.False(service.GetState().Enabled);
    }

    private static void FireQueuedCallback(ScheduledPowerActionService service)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(ScheduledPowerActionService);
        long generation = (long)type.GetField("_generation", flags)!.GetValue(service)!;
        type.GetMethod("ExecuteRelativeCallback", flags)!.Invoke(service, [generation]);
    }

    private sealed class ManualClock : ISystemClock
    {
        public DateTime UtcNow { get; set; } = DateTime.UnixEpoch;
    }

    private sealed class RecordingExecutor : IPowerActionExecutor
    {
        public List<ScheduledPowerActionType> Actions { get; } = new();
        public void Execute(ScheduledPowerActionType action) => Actions.Add(action);
    }
}

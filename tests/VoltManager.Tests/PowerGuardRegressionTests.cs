using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using VoltManager.Models;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;

namespace VoltManager.Tests;

public sealed class PowerGuardRegressionTests
{
    [Fact]
    public void Low_battery_session_inherits_plan_saved_before_ac_session()
    {
        SettingsService settings = TestSettings.Create();
        settings.Update(state =>
        {
            state.PowerSourcePlan.Enabled = true;
            state.PowerSourcePlan.PluggedPlan = PlanId.Performance;
            state.PowerSourcePlan.LowBatteryThresholdPercent = 30;
        });
        PowerSourceSnapshot source = new(true, 100);
        var service = new PowerSourcePlanService(settings, () => source);

        Assert.Equal(PlanId.Performance, service.Evaluate(PlanId.Balanced, false).TargetPlan);

        source = new PowerSourceSnapshot(false, 20);
        Assert.Equal(PlanId.PowerSaver, service.Evaluate(PlanId.Performance, false).TargetPlan);

        source = new PowerSourceSnapshot(false, 40);
        Assert.Equal(PlanId.Balanced, service.Evaluate(PlanId.PowerSaver, false).TargetPlan);
    }

    [Fact]
    public void Scheduled_relative_callback_queued_before_stop_cannot_execute_after_stop()
    {
        SettingsService settings = TestSettings.Create();
        var executor = new RecordingPowerActionExecutor();
        using var service = new ScheduledPowerActionService(settings, executor, new FixedClock());
        service.Start();
        service.ScheduleAfter(TimeSpan.FromMinutes(1), ScheduledPowerActionType.Shutdown);
        long generation = (long)Field(service, "_generation")!;

        service.Stop();
        Invoke(service, "ExecuteRelativeCallback", generation);

        Assert.Empty(executor.Actions);
    }

    [Fact]
    public void Scheduled_relative_callback_canceled_during_state_notification_does_not_execute()
    {
        SettingsService settings = TestSettings.Create();
        var executor = new RecordingPowerActionExecutor();
        var clock = new FixedClock();
        using var service = new ScheduledPowerActionService(settings, executor, clock);
        service.Start();
        service.ScheduleAfter(TimeSpan.FromMinutes(1), ScheduledPowerActionType.Shutdown);
        long generation = (long)Field(service, "_generation")!;
        clock.UtcNow += TimeSpan.FromMinutes(1); // The queued tick represents the actual deadline.
        bool canceled = false;

        service.StateChanged += _ =>
        {
            if (canceled) return;
            canceled = true;
            service.Cancel();
        };

        Invoke(service, "ExecuteRelativeCallback", generation);

        Assert.True(canceled, "The relative callback must reach the state notification.");
        Assert.Empty(executor.Actions);
    }

    [Fact]
    public void Scheduled_daily_callback_queued_before_stop_cannot_execute_after_stop()
    {
        SettingsService settings = TestSettings.Create();
        var executor = new RecordingPowerActionExecutor();
        using var service = new ScheduledPowerActionService(settings, executor, new FixedClock());
        service.Start();
        TimeOnly now = TimeOnly.ParseExact(DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture), "HH:mm", CultureInfo.InvariantCulture);
        service.ScheduleDaily(now, ScheduledPowerActionType.Restart);
        long generation = (long)Field(service, "_generation")!;

        service.Stop();
        MethodInfo daily = service.GetType().GetMethod("DailyCheckCallback", BindingFlags.Instance | BindingFlags.NonPublic)!;
        daily.Invoke(service, daily.GetParameters().Length == 0 ? null : new object[] { generation });

        Assert.Empty(executor.Actions);
    }

    [Fact]
    public void Scheduled_daily_callback_canceled_during_state_notification_does_not_execute()
    {
        SettingsService settings = TestSettings.Create();
        var executor = new RecordingPowerActionExecutor();
        using var service = new ScheduledPowerActionService(settings, executor, new FixedClock());
        service.Start();
        // A fixed UTC clock yields an unchanging local schedule time, independent of test runtime.
        TimeOnly scheduled = TimeOnly.FromDateTime(DateTime.UnixEpoch.ToLocalTime());
        service.ScheduleDaily(scheduled, ScheduledPowerActionType.Shutdown);
        long generation = (long)Field(service, "_generation")!;
        bool canceled = false;

        service.StateChanged += _ =>
        {
            if (canceled) return;
            canceled = true;
            service.Cancel();
        };

        Invoke(service, "DailyCheckCallback", generation);

        Assert.True(canceled, "The daily callback must reach the state notification.");
        Assert.False(settings.Current.AutoShutdown.Enabled);
        Assert.Empty(executor.Actions);
    }

    [Fact]
    public void Start_discards_out_of_range_relative_schedule_instead_of_throwing()
    {
        SettingsService settings = TestSettings.Create();
        var clock = new FixedClock();
        settings.Update(state =>
        {
            state.AutoShutdown.Enabled = true;
            state.AutoShutdown.Mode = ScheduledPowerMode.Relative;
            state.AutoShutdown.Action = ScheduledPowerActionType.Shutdown;
            state.AutoShutdown.ExecuteAtUtc = clock.UtcNow.AddDays(60);
        });

        var executor = new RecordingPowerActionExecutor();
        using var service = new ScheduledPowerActionService(settings, executor, clock);

        service.Start();

        Assert.False(settings.Current.AutoShutdown.Enabled);
        Assert.Null(settings.Current.AutoShutdown.ExecuteAtUtc);
        Assert.False(service.GetState().Enabled);
        Assert.Empty(executor.Actions);
    }

    [Theory]
    [InlineData(ScheduledPowerActionType.Shutdown, "/s /t 0")]
    [InlineData(ScheduledPowerActionType.Restart, "/r /t 0")]
    public void PowerActionExecutor_uses_trusted_system32_shutdown_path_and_preserves_arguments(
        ScheduledPowerActionType action,
        string expectedArguments)
    {
        ProcessStartInfo? observed = null;
        var executor = new PowerActionExecutor(psi =>
        {
            observed = psi;
            return null;
        });

        Assert.Throws<InvalidOperationException>(() => executor.Execute(action));
        Assert.NotNull(observed);
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe"),
            observed!.FileName);
        Assert.Equal(expectedArguments, observed.Arguments);
        Assert.False(observed.UseShellExecute);
        Assert.True(observed.CreateNoWindow);
    }

    private static object? Field(object instance, string name)
        => instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance);

    private static void Invoke(object instance, string name, params object[] args)
        => instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, args);

    private sealed class RecordingPowerActionExecutor : IPowerActionExecutor
    {
        public List<ScheduledPowerActionType> Actions { get; } = new();
        public void Execute(ScheduledPowerActionType action) => Actions.Add(action);
    }

    private sealed class FixedClock : ISystemClock
    {
        public DateTime UtcNow { get; set; } = DateTime.UnixEpoch;
    }
}

using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using VoltManager.Features.Gaming;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Models;

namespace VoltManager.Tests;

public sealed class PowerRequestCoordinatorSerializationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private static readonly DateTime Now = DateTime.UnixEpoch.AddDays(40);

    [Fact]
    public async Task Manual_override_commits_after_the_already_admitted_automatic_transaction()
    {
        using var rig = new FakePlans(useAcPolicy: true);
        var decided = Pending();
        using var release = new ManualResetEventSlim();
        rig.Source.StateChanged += state =>
        {
            if (state.Message != "plugged_switch") return;
            Assert.Equal(PlanId.Performance, state.TargetPlan);
            Assert.False(state.ManualOverrideActive);
            decided.TrySetResult();
            WaitFor(release);
        };

        var events = new ConcurrentQueue<PlanId?>();
        rig.Coordinator.ActivePlanChanged += plan => events.Enqueue(plan?.PlanId);
        Task automatic = Task.Run(rig.Sample);
        Task<bool>? manual = null;
        try
        {
            await decided.Task.WaitAsync(Limit);
            Assert.Empty(rig.Power.History.GetSnapshot().Entries);
            var competing = Compete(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));
            manual = competing.Work;
            await AssertWaiting(competing.Thread, manual);
            Assert.Null(rig.Settings.ReadSnapshot.Override);
        }
        finally
        {
            release.Set();
            await automatic.WaitAsync(Limit);
            if (manual != null) await manual.WaitAsync(Limit);
        }

        Assert.NotNull(manual);
        Assert.True(await manual);
        Assert.Equal(new[] { "powerSource", "manual" }, rig.AppliedSources());
        Assert.Equal(new PlanId?[] { PlanId.Performance, PlanId.PowerSaver }, events);
        Assert.Equal(PlanId.PowerSaver, rig.Power.GetActivePlan()?.PlanId);
        Assert.Equal(PlanId.PowerSaver, rig.Coordinator.ActivePlan?.PlanId);
        Assert.Equal("powerSaver", new SettingsService(rig.SettingsPath).ReadSnapshot.Override?.Plan);
        Assert.Equal("manualOverride", rig.Coordinator.GetActivePlanReason().Source);
    }

    [Fact]
    public async Task A_new_automatic_sample_observes_a_manual_transaction_admitted_first()
    {
        using var rig = new FakePlans(useAcPolicy: true);
        var applying = Pending();
        using var release = new ManualResetEventSlim();
        rig.BeforeApply = _ =>
        {
            applying.TrySetResult();
            WaitFor(release);
        };

        Task<bool> manual = Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));
        Task<bool>? automatic = null;
        try
        {
            await applying.Task.WaitAsync(Limit);
            var competing = Compete(() => { rig.Sample(); return true; });
            automatic = competing.Work;
            await AssertWaiting(competing.Thread, automatic);
        }
        finally
        {
            release.Set();
            Assert.True(await manual.WaitAsync(Limit));
            if (automatic != null) await automatic.WaitAsync(Limit);
        }

        Assert.Equal("manual", Assert.Single(rig.AppliedSources()));
        Assert.Equal(PlanId.PowerSaver, rig.Coordinator.ActivePlan?.PlanId);
        Assert.Equal("manual_override", rig.Source.Current.Message);
    }

    [Fact]
    public void A_new_low_battery_decision_still_has_priority_over_an_override()
    {
        using var rig = new FakePlans(useAcPolicy: true);
        Assert.True(rig.Coordinator.SetManualOverride(PlanId.Performance, null));

        rig.SourceSnapshot = new PowerSourceSnapshot(false, 1);
        rig.Sample();

        Assert.Equal(PlanId.PowerSaver, rig.Coordinator.ActivePlan?.PlanId);
        Assert.Equal("performance", rig.Settings.ReadSnapshot.Override?.Plan);
        Assert.Equal("low_battery_switch", rig.Source.Current.Message);
        Assert.Equal(new[] { "manual", "powerSource" }, rig.AppliedSources());
    }

    [Fact]
    public async Task Settings_callback_does_not_deadlock_maintenance_and_sampling_uses_the_latest_period()
    {
        using var rig = new FakePlans();
        var nextPeriod = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var intervals = new ConcurrentQueue<TimeSpan>();
        rig.Settings.SnapshotChanged += _ => rig.Coordinator.RequestSamplingPeriodUpdate(period =>
        {
            intervals.Enqueue(period);
            nextPeriod.TrySetResult(period);
        });

        var applying = Pending();
        using var releaseApply = new ManualResetEventSlim();
        rig.BeforeApply = _ =>
        {
            applying.TrySetResult();
            WaitFor(releaseApply);
        };

        // Maintenance publishes SettingsChanged while holding PowerPlanService's lock.
        // Keep a decision occupied with a releasable fake apply so a regression in the
        // Settings callback fails without leaving two permanently deadlocked test threads.
        Task<bool> manual = Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));
        Task? maintenance = null;
        try
        {
            await applying.Task.WaitAsync(Limit);
            maintenance = Task.Run(() =>
            {
                rig.Settings.Update(s => s.CpuAutomation.SampleIntervalSeconds = 3);
                rig.Settings.Update(s => s.CpuAutomation.SampleIntervalSeconds = 7);
            });
            await maintenance.WaitAsync(Limit);
            Assert.Empty(intervals);
        }
        finally
        {
            releaseApply.Set();
            Assert.True(await manual.WaitAsync(Limit));
            if (maintenance != null) await maintenance.WaitAsync(Limit);
        }

        Assert.Equal(TimeSpan.FromSeconds(7), await nextPeriod.Task.WaitAsync(Limit));
        Assert.Equal(TimeSpan.FromSeconds(7), Assert.Single(intervals));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Queued_sampling_does_not_apply_an_old_epoch_and_coalesces_new_settings(bool requestAfterRestart)
    {
        var queued = new Queue<Action>();
        using var rig = new FakePlans(queueMaintenance: queued.Enqueue);
        var obsolete = new List<TimeSpan>();
        var current = new List<TimeSpan>();

        rig.Settings.Update(s => s.CpuAutomation.SampleIntervalSeconds = 3);
        rig.Coordinator.RequestSamplingPeriodUpdate(obsolete.Add);
        Assert.Single(queued);

        Assert.True(rig.Coordinator.Stop());
        rig.Settings.Update(s => s.CpuAutomation.SampleIntervalSeconds = 5);
        rig.Coordinator.Start();
        if (requestAfterRestart)
            rig.Coordinator.RequestSamplingPeriodUpdate(current.Add);
        rig.Settings.Update(s => s.CpuAutomation.SampleIntervalSeconds = 9);

        Assert.Single(queued);
        queued.Dequeue()();
        Assert.Empty(queued);
        Assert.Empty(obsolete);
        if (requestAfterRestart)
            Assert.Equal(TimeSpan.FromSeconds(9), Assert.Single(current));
        else
            Assert.Empty(current);
        Assert.Equal(TimeSpan.FromSeconds(requestAfterRestart ? 9 : 5), rig.Coordinator.CurrentSamplingInterval);
    }

    [Fact]
    public void Repeated_start_does_not_hide_a_period_change_waiting_to_be_applied()
    {
        var queued = new Queue<Action>();
        using var rig = new FakePlans(queueMaintenance: queued.Enqueue);
        var periods = new List<TimeSpan>();
        TimeSpan original = rig.Coordinator.CurrentSamplingInterval;

        rig.Settings.Update(s => s.CpuAutomation.SampleIntervalSeconds = 7);
        rig.Coordinator.RequestSamplingPeriodUpdate(periods.Add);
        rig.Coordinator.Start();
        Assert.Equal(original, rig.Coordinator.CurrentSamplingInterval);

        Assert.Single(queued);
        queued.Dequeue()();
        Assert.Equal(TimeSpan.FromSeconds(7), Assert.Single(periods));
        Assert.Equal(TimeSpan.FromSeconds(7), rig.Coordinator.CurrentSamplingInterval);
    }

    [Fact]
    public async Task Slow_and_throwing_subscribers_do_not_block_commits_or_reorder_notifications()
    {
        using var rig = new FakePlans();
        var inSubscriber = Pending();
        using var release = new ManualResetEventSlim();
        var observed = new ConcurrentQueue<PlanId?>();
        rig.Coordinator.ActivePlanChanged += plan =>
        {
            if (plan?.PlanId != PlanId.Performance) return;
            inSubscriber.TrySetResult();
            WaitFor(release);
            throw new InvalidOperationException("Synthetic subscriber failure");
        };
        rig.Coordinator.ActivePlanChanged += plan => observed.Enqueue(plan?.PlanId);

        Task<bool> older = Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.Performance, null));
        try
        {
            await inSubscriber.Task.WaitAsync(Limit);
            Assert.True(await Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null)).WaitAsync(Limit));
            Assert.Equal(PlanId.PowerSaver, rig.Coordinator.ActivePlan?.PlanId);
            Assert.Empty(observed); // The second event cannot overtake the still-delivering first event.
        }
        finally
        {
            release.Set();
            Assert.True(await older.WaitAsync(Limit));
        }

        Assert.Equal(new PlanId?[] { PlanId.Performance, PlanId.PowerSaver }, observed);
        Assert.Equal("powerSaver", rig.Settings.ReadSnapshot.Override?.Plan);
    }

    [Fact]
    public async Task A_slow_cpu_state_subscriber_does_not_hold_the_plan_decision_gate()
    {
        using var rig = new FakePlans();
        var entered = Pending();
        using var release = new ManualResetEventSlim();
        rig.Coordinator.CpuAutomationStateChanged += state =>
        {
            if (state.ManualOverrideActive) return;
            entered.TrySetResult();
            WaitFor(release);
        };

        Task sample = Task.Run(rig.Sample);
        try
        {
            await entered.Task.WaitAsync(Limit);
            Assert.True(await Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null)).WaitAsync(Limit));
            Assert.Equal(PlanId.PowerSaver, rig.Coordinator.ActivePlan?.PlanId);
        }
        finally
        {
            release.Set();
            await sample.WaitAsync(Limit);
        }
    }

    [Fact]
    public async Task An_old_automation_subscriber_does_not_consume_the_new_epochs_tick()
    {
        using var rig = new FakePlans(useAcPolicy: true);
        var entered = Pending();
        using var release = new ManualResetEventSlim();
        rig.Coordinator.ActivePlanChanged += plan =>
        {
            if (plan?.PlanId != PlanId.Performance) return;
            entered.TrySetResult();
            WaitFor(release);
        };

        Task older = Task.Run(rig.Sample);
        try
        {
            await entered.Task.WaitAsync(Limit);
            Assert.True(rig.Coordinator.Stop());
            rig.Coordinator.Start();
            DateTime later = Now.AddSeconds(1);
            rig.Coordinator.ProcessMetrics(new MetricsSnapshot { Cpu = 15 }, later);
            Assert.Equal(later, rig.Coordinator.CpuAutomationState.SampledAtUtc);
        }
        finally
        {
            release.Set();
            await older.WaitAsync(Limit);
        }
    }

    [Fact]
    public async Task Undelivered_events_from_a_stopped_epoch_do_not_reach_the_next_epoch()
    {
        using var rig = new FakePlans();
        var entered = Pending();
        using var release = new ManualResetEventSlim();
        var observed = new ConcurrentQueue<PlanId?>();
        rig.Coordinator.ActivePlanChanged += plan =>
        {
            observed.Enqueue(plan?.PlanId);
            if (plan?.PlanId != PlanId.Performance) return;
            entered.TrySetResult();
            WaitFor(release);
        };

        Task<bool> initial = Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.Performance, null));
        try
        {
            await entered.Task.WaitAsync(Limit);
            Assert.True(await Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null)).WaitAsync(Limit));
            Assert.True(await Task.Run(rig.Coordinator.Stop).WaitAsync(Limit));
            rig.Coordinator.Start();
            Assert.True(await Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.Balanced, null)).WaitAsync(Limit));
        }
        finally
        {
            release.Set();
            Assert.True(await initial.WaitAsync(Limit));
        }

        Assert.Equal(new PlanId?[] { PlanId.Performance, PlanId.Balanced }, observed);
        Assert.Equal(PlanId.Balanced, rig.Coordinator.ActivePlan?.PlanId);
    }

    [Fact]
    public async Task Stop_revokes_a_paused_automatic_decision_and_a_queued_manual_request_without_waiting()
    {
        using var rig = new FakePlans(useAcPolicy: true);
        var decided = Pending();
        using var release = new ManualResetEventSlim();
        rig.Source.StateChanged += state =>
        {
            if (state.Message != "plugged_switch") return;
            decided.TrySetResult();
            WaitFor(release);
        };

        Task automatic = Task.Run(rig.Sample);
        Task<bool>? manual = null;
        try
        {
            await decided.Task.WaitAsync(Limit);
            var competing = Compete(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));
            manual = competing.Work;
            await AssertWaiting(competing.Thread, manual);
            Assert.True(await Task.Run(rig.Coordinator.Stop).WaitAsync(Limit));
            Assert.False(automatic.IsCompleted);
            Assert.Empty(rig.AppliedSources());
        }
        finally
        {
            release.Set();
            await automatic.WaitAsync(Limit);
            if (manual != null) Assert.False(await manual.WaitAsync(Limit));
        }

        Assert.Empty(rig.AppliedSources());
        Assert.Null(rig.Settings.ReadSnapshot.Override);
        rig.Coordinator.Start();
        Assert.True(rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));
        Assert.Equal("manual", Assert.Single(rig.AppliedSources()));
    }

    [Fact]
    public async Task Dispose_does_not_wait_for_an_apply_or_let_it_publish_an_override()
    {
        using var rig = new FakePlans();
        var entered = Pending();
        using var release = new ManualResetEventSlim();
        rig.BeforeApply = _ =>
        {
            entered.TrySetResult();
            WaitFor(release);
        };

        Task<bool> manual = Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));
        Task<Exception?>? queuedStart = null;
        try
        {
            await entered.Task.WaitAsync(Limit);
            var competing = Compete<Exception?>(() => Record.Exception(rig.Coordinator.Start));
            queuedStart = competing.Work;
            await AssertWaiting(competing.Thread, queuedStart);
            await Task.Run(rig.Coordinator.Dispose).WaitAsync(Limit);
            Assert.False(manual.IsCompleted);
            Assert.Throws<ObjectDisposedException>(rig.Coordinator.Start);
        }
        finally
        {
            release.Set();
            Assert.False(await manual.WaitAsync(Limit));
            if (queuedStart != null) Assert.IsType<ObjectDisposedException>(await queuedStart.WaitAsync(Limit));
        }

        // The native call was already admitted; no override/readback follows once it returns.
        Assert.Equal(PlanId.PowerSaver, rig.Power.GetActivePlan()?.PlanId);
        Assert.Equal(PlanId.Balanced, rig.Coordinator.ActivePlan?.PlanId);
        Assert.Null(new SettingsService(rig.SettingsPath).ReadSnapshot.Override);
    }

    [Fact]
    public async Task A_deferred_stop_worker_cannot_release_the_next_epochs_keep_awake_request()
    {
        var queued = new Queue<Action>();
        var requests = new List<bool>();
        using var rig = new FakePlans(queueMaintenance: queued.Enqueue, setAwakeRequest: requests.Add);
        rig.EnableFakeKeepAwakeProfile();
        rig.Sample();
        Assert.Equal(new[] { true }, requests);

        var entered = Pending();
        using var release = new ManualResetEventSlim();
        rig.BeforeApply = _ =>
        {
            entered.TrySetResult();
            WaitFor(release);
        };
        Task<bool> manual = Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));
        try
        {
            await entered.Task.WaitAsync(Limit);
            Assert.True(await Task.Run(rig.Coordinator.Stop).WaitAsync(Limit));
            Assert.Single(queued);
            Assert.Equal(new[] { true }, requests);
        }
        finally
        {
            release.Set();
            Assert.False(await manual.WaitAsync(Limit));
        }

        rig.Coordinator.Start(); // Completes the retired cleanup before its new epoch.
        rig.Sample();
        Assert.Equal(new[] { true, false, true }, requests);
        queued.Dequeue()(); // Worker originally posted from the old Stop.
        Assert.Equal(new[] { true, false, true }, requests);
    }

    [Fact]
    public void Start_cannot_admit_a_new_epoch_while_old_keep_awake_cleanup_fails()
    {
        var releases = new List<bool>();
        bool allowRelease = false;
        using var rig = new FakePlans(setAwakeRequest: enabled =>
        {
            if (!enabled && !allowRelease) throw new InvalidOperationException("Synthetic awake release failure");
            releases.Add(enabled);
        });
        rig.EnableFakeKeepAwakeProfile();
        rig.Sample();
        Assert.True(rig.Coordinator.Stop());
        try
        {
            Assert.Throws<InvalidOperationException>(rig.Coordinator.Start);
            Assert.False(rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));
            Assert.Equal(new[] { true }, releases);
        }
        finally
        {
            allowRelease = true;
        }

        rig.Coordinator.Start();
        rig.Sample();
        Assert.Equal(new[] { true, false, true }, releases);
    }

    [Fact]
    public void A_reentrant_history_subscriber_cannot_interrupt_the_in_progress_manual_commit()
    {
        using var rig = new FakePlans();
        var attempted = new List<bool>();
        rig.Power.History.Changed += _ => attempted.Add(rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));

        Assert.True(rig.Coordinator.SetManualOverride(PlanId.Performance, null));

        Assert.False(Assert.Single(attempted));
        Assert.Equal("manual", Assert.Single(rig.AppliedSources()));
        Assert.Equal(PlanId.Performance, rig.Power.GetActivePlan()?.PlanId);
        Assert.Equal("performance", rig.Settings.ReadSnapshot.Override?.Plan);
    }

    [Fact]
    public async Task Expiry_observer_pauses_votes_without_blocking_a_new_manual_commit()
    {
        using var rig = new FakePlans(useAcPolicy: true);
        rig.ExpireOverride();
        var entered = Pending();
        using var release = new ManualResetEventSlim();
        rig.Coordinator.ManualOverrideChanged += value =>
        {
            if (value != null) return;
            entered.TrySetResult();
            WaitFor(release);
        };

        Task sample = Task.Run(rig.Sample);
        try
        {
            await entered.Task.WaitAsync(Limit);
            Assert.Empty(rig.AppliedSources());
            Assert.True(await Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null)).WaitAsync(Limit));
        }
        finally
        {
            release.Set();
            await sample.WaitAsync(Limit);
        }

        Assert.Equal("manual", Assert.Single(rig.AppliedSources()));
        Assert.Equal(PlanId.PowerSaver, rig.Power.GetActivePlan()?.PlanId);
        Assert.Equal("manualOverride", rig.Coordinator.GetActivePlanReason().Source);
        Assert.True(rig.Source.Current.ManualOverrideActive);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Queued_expiry_waits_for_prior_notices_and_owns_the_tick_until_completion(bool restart)
    {
        using var rig = new FakePlans(useAcPolicy: true);
        var entered = Pending();
        using var release = new ManualResetEventSlim();
        var overrides = new ConcurrentQueue<string>();
        int votes = 0;
        rig.BeforeSourceRead = () => Interlocked.Increment(ref votes);
        rig.Coordinator.ActivePlanChanged += plan =>
        {
            if (plan?.PlanId != PlanId.Performance) return;
            entered.TrySetResult();
            WaitFor(release);
        };
        rig.Coordinator.ManualOverrideChanged += value =>
        {
            overrides.Enqueue(value?.Plan ?? "expired");
            if (value == null)
                rig.Settings.Update(s => s.Override = new ManualOverride { Plan = "performance" });
        };

        Task<bool> older = Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.Performance, null));
        try
        {
            await entered.Task.WaitAsync(Limit);
            rig.ExpireOverride();
            rig.Sample();
            rig.Sample(); // Neither the first nor this duplicate may vote before expiry delivery.
            Assert.Equal(0, Volatile.Read(ref votes));
            Assert.Empty(overrides);

            if (restart)
            {
                Assert.True(rig.Coordinator.Stop());
                rig.Coordinator.Start();
                rig.Sample();
                Assert.Equal(1, Volatile.Read(ref votes));
            }
        }
        finally
        {
            release.Set();
            Assert.True(await older.WaitAsync(Limit));
        }

        Assert.Equal(1, votes);
        if (restart)
        {
            Assert.Empty(overrides);
            Assert.Null(rig.Settings.ReadSnapshot.Override);
        }
        else
        {
            Assert.Equal(new[] { "performance", "expired" }, overrides);
            Assert.True(rig.Coordinator.CpuAutomationState.ManualOverrideActive);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Throwing_expiry_observer_does_not_skip_the_next_observer_or_leave_the_tick_owned(bool replace)
    {
        using var rig = new FakePlans();
        rig.ExpireOverride();
        var overrides = new List<string>();
        rig.Coordinator.ManualOverrideChanged += value =>
        {
            if (value == null) throw new InvalidOperationException("Synthetic expiry observer failure");
        };
        rig.Coordinator.ManualOverrideChanged += value =>
        {
            overrides.Add(value?.Plan ?? "expired");
            if (value == null && replace) rig.Settings.Update(s => s.Override = new ManualOverride { Plan = "balanced" });
        };

        rig.Sample();
        Assert.Equal(replace ? "manualOverride" : "system", rig.Coordinator.GetActivePlanReason().Source);
        Assert.Equal(replace, rig.Coordinator.CpuAutomationState.ManualOverrideActive);
        Assert.Equal(replace ? "balanced" : null, rig.Settings.ReadSnapshot.Override?.Plan);
        Assert.True(rig.Coordinator.SetManualOverride(PlanId.PowerSaver, null));
        rig.Settings.Update(s => s.Override = null);
        rig.Sample();
        Assert.False(rig.Coordinator.CpuAutomationState.ManualOverrideActive);
        Assert.Equal(new[] { "expired", "powerSaver" }, overrides);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Startup_with_queued_expiry_sets_sampling_interval_without_voting_before_the_observer(bool useSamplingWorker)
    {
        var queued = new ConcurrentQueue<Action>();
        var monitorIntervals = new List<TimeSpan>();
        using var rig = new FakePlans(queueMaintenance: queued.Enqueue);
        if (useSamplingWorker)
            rig.Settings.SnapshotChanged += _ => rig.Coordinator.RequestSamplingPeriodUpdate(monitorIntervals.Add);
        var entered = Pending();
        using var release = new ManualResetEventSlim();
        int votes = 0;
        rig.BeforeSourceRead = () => Interlocked.Increment(ref votes);
        rig.Coordinator.ActivePlanChanged += _ =>
        {
            entered.TrySetResult();
            WaitFor(release);
        };
        rig.Coordinator.ManualOverrideChanged += value =>
        {
            if (value == null) rig.Settings.Update(s =>
            {
                s.Override = new ManualOverride { Plan = "performance" };
                s.CpuAutomation.SampleIntervalSeconds = 9;
            });
        };

        Task<bool> older = Task.Run(() => rig.Coordinator.SetManualOverride(PlanId.Performance, null));
        try
        {
            await entered.Task.WaitAsync(Limit);
            Assert.True(rig.Coordinator.Stop());
            rig.ExpireOverride();
            rig.Settings.Update(s => s.CpuAutomation.SampleIntervalSeconds = 7);
            rig.Coordinator.Start();

            Assert.Equal(TimeSpan.FromSeconds(7), rig.Coordinator.CurrentSamplingInterval);
            rig.Sample();
            Assert.Equal(0, Volatile.Read(ref votes));
        }
        finally
        {
            release.Set();
            Assert.True(await older.WaitAsync(Limit));
        }

        Assert.Equal(TimeSpan.FromSeconds(9), rig.Coordinator.CurrentSamplingInterval);
        if (useSamplingWorker)
        {
            Assert.True(queued.TryDequeue(out var update));
            update();
            Assert.Equal(TimeSpan.FromSeconds(9), Assert.Single(monitorIntervals));
        }
        Assert.Empty(queued);
        Assert.True(rig.Coordinator.CpuAutomationState.ManualOverrideActive);
        Assert.Equal("manualOverride", rig.Coordinator.GetActivePlanReason().Source);
        rig.Sample();
        Assert.Equal(1, votes);
    }

    private static TaskCompletionSource Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void WaitFor(ManualResetEventSlim barrier)
    {
        if (!barrier.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release a fake operation.");
    }

    private static (Task<Thread> Thread, Task<T> Work) Compete<T>(Func<T> action)
    {
        var entered = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<T> work = Task.Factory.StartNew(() =>
        {
            entered.SetResult(Thread.CurrentThread);
            return action();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return (entered.Task, work);
    }

    private static async Task AssertWaiting(Task<Thread> contender, Task work)
    {
        Thread thread = await contender.WaitAsync(Limit);
        Assert.True(SpinWait.SpinUntil(() => work.IsCompleted ||
            (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, Limit));
        Assert.False(work.IsCompleted);
    }

    private sealed class FakePlans : IDisposable
    {
        private Guid _active = Guid.Parse(PowerPlanService.BalancedGuid);
        private readonly PowerAwakeService _awake;
        private readonly AppPowerProfileService _profiles;
        private readonly HeavyAppDetectionService _heavy;
        internal readonly SettingsService Settings;
        internal readonly string SettingsPath;
        internal readonly PowerPlanService Power;
        internal readonly PowerSourcePlanService Source;
        internal readonly PowerRequestCoordinator Coordinator;
        internal PowerSourceSnapshot SourceSnapshot = new(true, 100);
        internal Action<Guid>? BeforeApply;
        internal Action? BeforeSourceRead;

        internal FakePlans(bool useAcPolicy = false, Action<Action>? queueMaintenance = null,
            Action<bool>? setAwakeRequest = null)
        {
            Settings = TestSettings.Create(out SettingsPath);
            Settings.Update(s =>
            {
                s.PowerSourcePlan.Enabled = useAcPolicy;
                s.PowerSourcePlan.PluggedPlan = PlanId.Performance;
                s.AppPowerProfiles.Enabled = false;
                s.HeavyAppDetection.Enabled = false;
                s.KeepAwake.Enabled = false;
            });
            Power = new PowerPlanService(Settings, () => _active, Apply, new PlanHistoryService(), new FakeClock());
            _awake = new PowerAwakeService(Settings, () => false, () => Now);
            _profiles = new AppPowerProfileService(Settings);
            _heavy = new HeavyAppDetectionService(Settings);
            Source = new PowerSourcePlanService(Settings, () =>
            {
                BeforeSourceRead?.Invoke();
                return SourceSnapshot;
            });
            Coordinator = new PowerRequestCoordinator(Settings, Power, _awake, new AutomationEngine(),
                _profiles, _heavy, Source, () => null, queueMaintenance, setAwakeRequest);
            Coordinator.Start();
            Coordinator.RefreshActivePlanFromSystem(Now);
        }

        private string Apply(string request)
        {
            const string prefix = "/setactive ";
            if (!request.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected fake plan operation.");
            Guid target = Guid.Parse(request.AsSpan(prefix.Length));
            BeforeApply?.Invoke(target);
            _active = target;
            return "";
        }

        internal void EnableFakeKeepAwakeProfile()
        {
            Settings.Update(s => s.AppPowerProfiles.Enabled = true);
            // Do not start the real process scanner to establish an active profile.
            typeof(AppPowerProfileService).GetField("_current", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(_profiles, new AppPowerProfileState { Enabled = true, Active = true, KeepAwakeRequested = true });
        }

        internal void ExpireOverride() => Settings.Update(s =>
            s.Override = new ManualOverride { Plan = "balanced", ExpiresAtUtc = Now });

        internal void Sample() => Coordinator.ProcessMetrics(new MetricsSnapshot { Cpu = 20 }, Now);
        internal IEnumerable<string> AppliedSources() => Power.History.GetSnapshot().Entries.Reverse().Select(x => x.Source);

        public void Dispose()
        {
            Coordinator.Dispose();
            _heavy.Dispose();
            _profiles.Dispose();
            _awake.Dispose();
            Directory.Delete(Path.GetDirectoryName(SettingsPath)!, recursive: true);
        }

        private sealed class FakeClock : ISystemClock
        {
            public DateTime UtcNow => Now;
        }
    }
}

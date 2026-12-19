using System.IO;
using System.Reflection;
using VoltManager.Models;
using VoltManager.Services;
using Xunit.Abstractions;

namespace VoltManager.Tests;

public sealed class PowerPolicyProjectionTests(ITestOutputHelper output)
{
    [Fact]
    public void Stable_desktop_tick_costs_less_than_eight_full_settings_snapshots()
    {
        using var machine = new PolicyHost();
        var metrics = new MetricsSnapshot { Cpu = 45 };
        DateTime now = DateTime.UnixEpoch;
        void Tick() => machine.Coordinator.ProcessMetrics(metrics, now = now.AddSeconds(1));
        void Clone() => GC.KeepAlive(machine.Settings.Current);

        // Warm both the serializer and the full policy path. The stable tick evaluates
        // all five stages without changing plans or settings. Measure this thread only.
        const int count = 12;
        static long Measure(Action action)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++) action();
            return GC.GetAllocatedBytesForCurrentThread() - start;
        }
        Measure(Clone);
        Measure(Tick);
        long cloneBytes = Measure(Clone);
        long tickBytes = Measure(Tick);

        output.WriteLine($"{count} ticks: {tickBytes} bytes; {count} Current snapshots: {cloneBytes} bytes.");
        Assert.Equal("balanced", machine.Coordinator.CpuAutomationState.CandidateRuleId);
        Assert.Equal(now, machine.Coordinator.CpuAutomationState.SampledAtUtc);
        Assert.True(cloneBytes > 0 && tickBytes < 8 * cloneBytes,
            $"{count} desktop ticks allocated {tickBytes} bytes; {count} full Current reads allocated {cloneBytes}.");
    }

    [Fact]
    public void Scalar_reads_are_detached_and_do_not_publish_changes()
    {
        using var machine = new PolicyHost();
        DateTime end = DateTime.UnixEpoch.AddMinutes(2);
        machine.Settings.Update(s =>
        {
            s.MasterAutomationEnabled = false;
            s.AppPowerProfiles.Enabled = false;
            s.HeavyAppDetection.Enabled = true;
            s.Override = new ManualOverride { Plan = "balanced", ExpiresAtUtc = end };
        });

        int publications = 0;
        machine.Settings.SettingsChanged += _ => publications++;
        var snapshot = machine.Settings.ReadPowerPolicy();
        Assert.False(snapshot.MasterAutomationEnabled);
        Assert.False(snapshot.AppProfilesEnabled);
        Assert.True(snapshot.HeavyAppDetectionEnabled);
        Assert.Equal(end, snapshot.Override!.ExpiresAtUtc);
        snapshot.Override.Plan = "performance";
        snapshot.Override.ExpiresAtUtc = null;
        Assert.Equal("balanced", machine.Settings.ReadPowerPolicy().Override!.Plan);
        Assert.Equal(end, machine.Settings.Current.Override!.ExpiresAtUtc);
        Assert.Equal(0, publications);
    }

    [Fact]
    public void Expiry_observer_can_replace_override_before_guard_refresh_and_idle_vote()
    {
        using var machine = new PolicyHost();
        DateTime now = DateTime.UnixEpoch;
        machine.Settings.Update(s => s.Override = new ManualOverride { Plan = "powerSaver", ExpiresAtUtc = now });
        int expired = 0;
        machine.Coordinator.ManualOverrideChanged += value =>
        {
            if (value != null) return;
            expired++;
            machine.Settings.Update(s => s.Override = new ManualOverride { Plan = "balanced" });
        };

        machine.Coordinator.ProcessMetrics(new MetricsSnapshot { Cpu = 45 }, now);

        Assert.Equal(1, expired);
        Assert.Equal("manualOverride", machine.Coordinator.GetActivePlanReason().Source);
        Assert.Equal("manual_override", machine.Idle.Current.Message);
        Assert.True(machine.Coordinator.CpuAutomationState.ManualOverrideActive);
    }

    [Fact]
    public void Source_observer_changes_master_before_idle_and_reenable_reevaluates_immediately()
    {
        using var machine = new PolicyHost(idleMs: 120_000);
        machine.Settings.Update(s =>
        {
            s.IdlePowerGuard.Enabled = true;
            s.IdlePowerGuard.IdleMinutes = 1;
            s.IdlePowerGuard.OnlyOnBattery = false;
        });
        machine.Source.StateChanged += _ => machine.Settings.Update(s => s.MasterAutomationEnabled = false);
        machine.Coordinator.ProcessMetrics(new MetricsSnapshot(), DateTime.UnixEpoch);
        Assert.Equal("disabled", machine.Idle.Current.Message);
        Assert.Equal(PlanId.Balanced, machine.Coordinator.ActivePlan!.PlanId);

        machine.Settings.Update(s => s.MasterAutomationEnabled = true);
        Assert.True(machine.Coordinator.SetIdlePowerGuardEnabled(true).Active);
        Assert.Equal(PlanId.PowerSaver, machine.Coordinator.ActivePlan.PlanId);
    }

    [Fact]
    public void KeepAwake_observer_can_disable_profile_before_same_tick_plan_vote()
    {
        using var machine = new PolicyHost();
        // Supply a synthetic scanner result without enumerating processes. Battery safety
        // is on and the fake battery reader reports DC, so no OS wake request can be issued.
        typeof(AppPowerProfileService).GetField("_current", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(machine.Profiles, new AppPowerProfileState
            {
                Active = true, KeepAwakeRequested = true, TargetPlan = PlanId.Performance
            });
        bool disabled = false;
        machine.Awake.StateChanged += state =>
        {
            if (!state.AutomationRequested || disabled) return;
            disabled = true;
            machine.Settings.Update(s => s.AppPowerProfiles.Enabled = false);
        };

        machine.Coordinator.ProcessMetrics(new MetricsSnapshot(), DateTime.UnixEpoch);
        Assert.True(disabled);
        Assert.True(machine.Awake.GetState().AutomationRequested);
        Assert.False(machine.Awake.GetState().Applied);
        Assert.Equal(PlanId.Balanced, machine.Coordinator.ActivePlan!.PlanId);

        machine.Coordinator.ProcessMetrics(new MetricsSnapshot(), DateTime.UnixEpoch.AddSeconds(1));
        Assert.False(machine.Awake.GetState().AutomationRequested);
        Assert.False(machine.Settings.Current.KeepAwake.Enabled);
    }

    [Fact]
    public void Idle_observer_can_enable_heavy_app_voting_in_the_same_tick()
    {
        using var machine = new PolicyHost();
        machine.Settings.Update(s => s.HeavyAppDetection.Enabled = false);
        typeof(HeavyAppDetectionService).GetField("_current", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(machine.Heavy, new HeavyAppDetectionState { PlanSwitchActive = true, TargetPlan = PlanId.Performance });
        machine.Idle.StateChanged += _ => machine.Settings.Update(s => s.HeavyAppDetection.Enabled = true);

        machine.Coordinator.ProcessMetrics(new MetricsSnapshot(), DateTime.UnixEpoch);
        Assert.Equal(PlanId.Performance, machine.Coordinator.ActivePlan!.PlanId);
        Assert.Equal("heavyApp", machine.Coordinator.GetActivePlanReason().Source);
    }

    [Fact]
    public void Low_battery_vote_still_precedes_an_active_manual_plan()
    {
        using var machine = new PolicyHost(source: () => new PowerSourceSnapshot(false, 10));
        Assert.True(machine.Coordinator.SetManualOverride(PlanId.Performance, null));

        machine.Coordinator.ProcessMetrics(new MetricsSnapshot(), DateTime.UnixEpoch);

        Assert.True(machine.Source.Current.LowBatteryActive);
        Assert.True(machine.Source.Current.ManualOverrideActive);
        Assert.Equal(PlanId.PowerSaver, machine.Coordinator.ActivePlan!.PlanId);
        Assert.Equal("powerSource", machine.Coordinator.GetActivePlanReason().Source);
        Assert.Equal("performance", machine.Settings.Current.Override!.Plan);
    }

    private sealed class PolicyHost : IDisposable
    {
        private readonly string _settingsPath;
        public PowerAwakeService Awake { get; }
        public AppPowerProfileService Profiles { get; }
        public HeavyAppDetectionService Heavy { get; }
        public SettingsService Settings { get; }
        public PowerSourcePlanService Source { get; }
        public IdlePowerGuardService Idle { get; }
        public PowerRequestCoordinator Coordinator { get; }

        public PolicyHost(uint idleMs = 0, Func<PowerSourceSnapshot?>? source = null)
        {
            Settings = TestSettings.Create(out _settingsPath);
            Guid active = Guid.Parse(PowerPlanService.BalancedGuid);
            var power = new PowerPlanService(Settings, () => active, command =>
            {
                if (command.StartsWith("/setactive ", StringComparison.OrdinalIgnoreCase))
                    active = Guid.Parse(command.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]);
                return "";
            });
            Awake = new PowerAwakeService(Settings, () => true, () => DateTime.UnixEpoch);
            Profiles = new AppPowerProfileService(Settings);
            Heavy = new HeavyAppDetectionService(Settings);
            Source = new PowerSourcePlanService(Settings, source ?? (() => new PowerSourceSnapshot(null, null)));
            Idle = new IdlePowerGuardService(Settings, () => idleMs, () => false);
            Coordinator = new PowerRequestCoordinator(Settings, power, Awake, new AutomationEngine(),
                Profiles, Heavy, Source, Idle, () => null);
            Coordinator.Start();
            Coordinator.RefreshActivePlanFromSystem(DateTime.UnixEpoch);
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Heavy.Dispose();
            Profiles.Dispose();
            Awake.Dispose();
            Directory.Delete(Path.GetDirectoryName(_settingsPath)!, recursive: true);
        }
    }
}

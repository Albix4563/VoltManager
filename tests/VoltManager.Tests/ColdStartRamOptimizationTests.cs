using System.IO;
using System.Reflection;
using System.Text.Json;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.SystemTools;

namespace VoltManager.Tests;

public sealed class ColdStartRamOptimizationTests
{
    [Fact]
    public void MonitorService_ComputeCpuUsagePercent_calculates_expected_deltas_and_guards_edges()
    {
        // Win32 kernel time includes idle time:
        // kernelDelta = 1000, userDelta = 0, idleDelta = 1000 => 0% busy.
        Assert.Equal(0, MonitorService.ComputeCpuUsagePercent(
            new MonitorService.SystemCpuTimes(Idle: 100, Kernel: 200, User: 50),
            new MonitorService.SystemCpuTimes(Idle: 1100, Kernel: 1200, User: 50)));

        // kernelDelta = 600 (includes 400 idle), userDelta = 400 => total = 1000, busy = 600 => 60%.
        Assert.Equal(60, MonitorService.ComputeCpuUsagePercent(
            new MonitorService.SystemCpuTimes(Idle: 1000, Kernel: 2000, User: 500),
            new MonitorService.SystemCpuTimes(Idle: 1400, Kernel: 2600, User: 900)), precision: 4);

        // 100% busy (idleDelta = 0).
        Assert.Equal(100, MonitorService.ComputeCpuUsagePercent(
            new MonitorService.SystemCpuTimes(Idle: 500, Kernel: 1000, User: 1000),
            new MonitorService.SystemCpuTimes(Idle: 500, Kernel: 1500, User: 1500)), precision: 4);

        // Zero total delta => 0%.
        Assert.Equal(0, MonitorService.ComputeCpuUsagePercent(
            new MonitorService.SystemCpuTimes(Idle: 500, Kernel: 1000, User: 1000),
            new MonitorService.SystemCpuTimes(Idle: 500, Kernel: 1000, User: 1000)));

        // Idle exceeding total due to clock jitter => clamped to 0%.
        Assert.Equal(0, MonitorService.ComputeCpuUsagePercent(
            new MonitorService.SystemCpuTimes(Idle: 500, Kernel: 1000, User: 1000),
            new MonitorService.SystemCpuTimes(Idle: 1500, Kernel: 1200, User: 1100)));

        // Counter rollback / negative delta => 0%.
        Assert.Equal(0, MonitorService.ComputeCpuUsagePercent(
            new MonitorService.SystemCpuTimes(Idle: 500, Kernel: 1000, User: 1000),
            new MonitorService.SystemCpuTimes(Idle: 400, Kernel: 1200, User: 1100)));
    }

    [Theory]
    [InlineData(3200, 125, 4000d)]
    [InlineData(2400, 50, 1200d)]
    [InlineData(3200, 0, null)]
    [InlineData(0, 100, null)]
    [InlineData(3200, 1001, null)]
    public void Native_cpu_clock_uses_frequency_and_processor_performance(double baseMhz, double performance, double? expected)
        => Assert.Equal(expected, MonitorService.EffectiveCpuMhz(baseMhz, performance));

    [Fact]
    public void MonitorService_cold_construction_allocates_zero_perf_counters_when_parked()
    {
        using var monitor = new MonitorService();
        Assert.False(monitor.HasAnyPerformanceCountersAllocated);
        monitor.SetSamplingDemand(new MonitorSamplingDemand(false, false));
        MethodInfo tick = typeof(MonitorService).GetMethod("Tick", BindingFlags.NonPublic | BindingFlags.Instance)!;
        tick.Invoke(monitor, null);

        Assert.False(monitor.HasAnyPerformanceCountersAllocated);
    }

    [Fact]
    public void MonitorService_ShouldSampleGpu_requires_a_visible_surface_or_game_detection()
    {
        var backgroundOnly = new MonitorSamplingDemand(VisualDetails: false, GpuProcessDetection: false);
        var visual = new MonitorSamplingDemand(VisualDetails: true, GpuProcessDetection: false);
        var gameDetect = new MonitorSamplingDemand(VisualDetails: false, GpuProcessDetection: true);

        Assert.True(MonitorService.ShouldSampleGpu(visual));
        Assert.True(MonitorService.ShouldSampleGpu(gameDetect));
        Assert.False(MonitorService.ShouldSampleGpu(backgroundOnly));
    }

    [Fact]
    public void BatteryHistoryService_loads_json_lazily_on_first_access_not_in_constructor()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voltmanager-battery-lazy-{Guid.NewGuid():N}.json");
        try
        {
            var initial = new List<BatteryHistorySample>
            {
                new() { T = 1_700_000_000, Pct = 82, W = -11.5, Ac = false, Temp = 41.2 },
            };
            File.WriteAllText(path, JsonSerializer.Serialize(initial));

            var service = new BatteryHistoryService(path, capacity: 64, minInterval: TimeSpan.FromSeconds(30));
            Assert.False(service.IsLoaded);

            // Mutate disk content after construction: a lazy loader sees the updated file on first read.
            initial.Add(new BatteryHistorySample { T = 1_700_000_060, Pct = 81, W = -12.0, Ac = false, Temp = 42.0 });
            File.WriteAllText(path, JsonSerializer.Serialize(initial));

            IReadOnlyList<BatteryHistorySample> history = service.GetHistory();
            Assert.True(service.IsLoaded);
            Assert.Equal(2, history.Count);
            Assert.Equal(81, history[1].Pct);

            // Recording on a fresh service also triggers lazy load before appending and persisting.
            var writerService = new BatteryHistoryService(path, capacity: 64, minInterval: TimeSpan.FromSeconds(30));
            Assert.False(writerService.IsLoaded);
            bool recorded = writerService.Record(
                new BatteryPowerState { Available = true, BatteryPercent = 80, PowerWatts = -10.5, OnAc = false },
                nowUtc: DateTimeOffset.FromUnixTimeSeconds(1_700_000_180).UtcDateTime);
            Assert.True(recorded);
            Assert.True(writerService.IsLoaded);
            Assert.Equal(3, writerService.GetHistory().Count);
            using JsonDocument persisted = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal(41.2, persisted.RootElement[0].GetProperty("temp").GetDouble());
            Assert.False(persisted.RootElement[2].TryGetProperty("temp", out _));
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort temp cleanup */ }
            try { File.Delete(path + ".tmp"); } catch { /* best-effort temp cleanup */ }
        }
    }

    [Fact]
    public void ProcessMemoryTrimmer_rate_limits_forwards_compact_flag_and_swallows_errors()
    {
        DateTime now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var recordedCompacts = new List<bool>();
        var trimmer = new ProcessMemoryTrimmer(
            cooldown: TimeSpan.FromSeconds(60),
            utcNow: () => now,
            trimAction: compact => recordedCompacts.Add(compact));

        Assert.True(trimmer.TryTrim(compactGc: true));
        Assert.Equal([true], recordedCompacts);

        // Within cooldown: skipped.
        now = now.AddSeconds(59);
        Assert.False(trimmer.TryTrim(compactGc: false));
        Assert.Single(recordedCompacts);

        // Cooldown elapsed: runs again.
        now = now.AddSeconds(1);
        Assert.True(trimmer.TryTrim(compactGc: false));
        Assert.Equal([true, false], recordedCompacts);

        // Faulty delegate returns false and never throws.
        var failing = new ProcessMemoryTrimmer(
            cooldown: TimeSpan.Zero,
            utcNow: () => now,
            trimAction: _ => throw new InvalidOperationException("trim failed"));
        Assert.False(failing.TryTrim(compactGc: true));
    }

    [Theory]
    [InlineData(ResourceProfile.Full, false, true)]
    [InlineData(ResourceProfile.Balanced, false, true)]
    [InlineData(ResourceProfile.Workload, false, true)]
    [InlineData(ResourceProfile.Gaming, false, true)]
    [InlineData(ResourceProfile.Critical, false, true)]
    [InlineData(ResourceProfile.Full, true, false)]
    [InlineData(ResourceProfile.Balanced, true, false)]
    [InlineData(ResourceProfile.Workload, true, false)]
    [InlineData(ResourceProfile.Gaming, true, true)]
    [InlineData(ResourceProfile.Critical, true, true)]
    public void WebViewResourceController_ShouldUseLowMemoryTarget_matches_visibility_and_pressure_policy(
        ResourceProfile profile,
        bool visible,
        bool expectedLow)
    {
        Assert.Equal(expectedLow, WebViewResourceController.ShouldUseLowMemoryTarget(profile, visible));
    }

    [Fact]
    public void App_ComputeStartupDelays_differentiates_warm_visible_cold_boot_and_minimized()
    {
        ColdStartSchedule warmVisible = App.ComputeStartupDelays(startMinimized: false, tickCount64Ms: 600_000);
        Assert.False(warmVisible.IsColdStart);
        Assert.Equal(TimeSpan.FromSeconds(2), warmVisible.PowerPlanPollDelay);
        Assert.Equal(TimeSpan.FromSeconds(4), warmVisible.HeavyAppsDelay);
        Assert.Equal(TimeSpan.FromSeconds(5), warmVisible.AppProfilesDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), warmVisible.BatteryHistoryDelay);
        Assert.Equal(TimeSpan.FromSeconds(18), warmVisible.PostStartupTrimDelay);

        ColdStartSchedule minimizedColdBoot = App.ComputeStartupDelays(startMinimized: true, tickCount64Ms: 30_000);
        Assert.True(minimizedColdBoot.IsColdStart);
        Assert.Equal(TimeSpan.FromSeconds(5), minimizedColdBoot.PowerPlanPollDelay);
        Assert.Equal(TimeSpan.FromSeconds(12), minimizedColdBoot.HeavyAppsDelay);
        Assert.Equal(TimeSpan.FromSeconds(15), minimizedColdBoot.AppProfilesDelay);
        Assert.Equal(TimeSpan.FromSeconds(45), minimizedColdBoot.BatteryHistoryDelay);
        Assert.Equal(TimeSpan.FromSeconds(25), minimizedColdBoot.PostStartupTrimDelay);

        ColdStartSchedule minimizedWarmOs = App.ComputeStartupDelays(startMinimized: true, tickCount64Ms: 600_000);
        Assert.True(minimizedWarmOs.IsColdStart);

        ColdStartSchedule visibleColdBoot = App.ComputeStartupDelays(startMinimized: false, tickCount64Ms: 45_000);
        Assert.True(visibleColdBoot.IsColdStart);
        Assert.Equal(TimeSpan.FromSeconds(10), visibleColdBoot.HeavyAppsDelay);
    }
}

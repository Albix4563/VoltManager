using System.IO;
using System.Reflection;
using System.Text.Json;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Services;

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

    [Fact]
    public void MonitorService_cold_construction_allocates_zero_perf_counters_and_skips_hardware_on_empty_demand()
    {
        int hardwareFactoryCalls = 0;
        using var deferred = new DeferredHardwareAccess(() =>
        {
            Interlocked.Increment(ref hardwareFactoryCalls);
            throw new InvalidOperationException("Hardware factory must not run on empty demand");
        });
        using var monitor = new MonitorService(deferred);

        Assert.False(monitor.HasAnyPerformanceCountersAllocated);
        Assert.Equal(HardwareSampleRequest.Empty, MonitorService.ResolveHardwareSampleRequest(new(false, false, false)));
        Assert.Equal(
            new HardwareSampleRequest(true, false, TimeSpan.FromSeconds(2)),
            MonitorService.ResolveHardwareSampleRequest(new(false, true, false)));
        Assert.Equal(
            new HardwareSampleRequest(true, true, TimeSpan.FromSeconds(2)),
            MonitorService.ResolveHardwareSampleRequest(new(true, false, false)));

        monitor.SetSamplingDemand(new MonitorSamplingDemand(false, false, false));
        MethodInfo tick = typeof(MonitorService).GetMethod("Tick", BindingFlags.NonPublic | BindingFlags.Instance)!;
        tick.Invoke(monitor, null);

        Assert.False(monitor.HasAnyPerformanceCountersAllocated);
        Assert.Equal(0, Volatile.Read(ref hardwareFactoryCalls));
        Assert.False(deferred.IsStarted);
    }

    [Fact]
    public void MonitorService_ShouldSampleGpu_defers_cold_background_reads_until_interval_elapses()
    {
        DateTime created = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var backgroundOnly = new MonitorSamplingDemand(VisualDetails: false, ThermalProtection: false, GpuProcessDetection: false);
        var visual = new MonitorSamplingDemand(VisualDetails: true, ThermalProtection: false, GpuProcessDetection: false);
        var gameDetect = new MonitorSamplingDemand(VisualDetails: false, ThermalProtection: false, GpuProcessDetection: true);

        Assert.True(MonitorService.ShouldSampleGpu(visual, created, created));
        Assert.True(MonitorService.ShouldSampleGpu(gameDetect, created, created));
        Assert.False(MonitorService.ShouldSampleGpu(backgroundOnly, created, created.AddSeconds(14)));
        Assert.True(MonitorService.ShouldSampleGpu(backgroundOnly, created, created.AddSeconds(15)));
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
                temp: 43.0,
                nowUtc: DateTimeOffset.FromUnixTimeSeconds(1_700_000_180).UtcDateTime);
            Assert.True(recorded);
            Assert.True(writerService.IsLoaded);
            Assert.Equal(3, writerService.GetHistory().Count);
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort temp cleanup */ }
            try { File.Delete(path + ".tmp"); } catch { /* best-effort temp cleanup */ }
        }
    }

    [Fact]
    public void MemoryOptimizerService_does_not_initialize_standby_counters_until_queried()
    {
        MemoryOptimizerService.DisposeStandbyCounters();
        Assert.False(MemoryOptimizerService.AreStandbyCountersInitialized);
    }

    [Fact]
    public async Task WidgetManager_ShowEnabledStaggered_opens_in_order_and_cancels_on_HideAll_or_Dispose()
    {
        var settings = TestSettings.Create();
        settings.Update(state =>
        {
            state.Widgets.Enabled = true;
            foreach (WidgetItem item in state.Widgets.Items)
                item.Enabled = item.Type is "clock" or "usage" or "temps";
        });

        var theme = new ThemeService();
        var loc = new LocalizationService();
        loc.Initialize(settings.Current);

        var delays = new List<TimeSpan>();
        var opened = new List<string>();
        using var manager = new WidgetManager(
            settings,
            theme,
            loc,
            environmentFactory: () => throw new InvalidOperationException("unused"),
            refreshSamplingDemand: _ => { },
            windowFactory: (_, _, _, _, _) => throw new InvalidOperationException("unused"),
            displayFactory: () => new DisplayService(),
            delayAsync: (delay, token) =>
            {
                token.ThrowIfCancellationRequested();
                delays.Add(delay);
                return Task.CompletedTask;
            },
            dispatchToUi: action => action(),
            showWidgetOverride: (item, _) => opened.Add(item.Type));

        var dashboard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task opening = manager.ShowEnabledStaggeredAsync(
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(350), dashboardReady: dashboard.Task);

        Assert.Empty(delays);
        Assert.Empty(opened);
        dashboard.SetResult();
        await opening.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, opened.Count);
        Assert.Equal(
        [
            TimeSpan.FromSeconds(5),
            TimeSpan.FromMilliseconds(350),
            TimeSpan.FromMilliseconds(350),
        ], delays);

        // Cancel mid-stagger via HideAll().
        var openedBeforeHide = new List<string>();
        using var cancelGate = new ManualResetEventSlim(false);
        var waitSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int delayStep = 0;
        using var hideManager = new WidgetManager(
            settings,
            theme,
            loc,
            environmentFactory: () => throw new InvalidOperationException("unused"),
            refreshSamplingDemand: _ => { },
            windowFactory: (_, _, _, _, _) => throw new InvalidOperationException("unused"),
            displayFactory: () => new DisplayService(),
            delayAsync: async (_, token) =>
            {
                int step = Interlocked.Increment(ref delayStep);
                if (step == 2)
                {
                    cancelGate.Set();
                    await waitSecond.Task.WaitAsync(token);
                }
            },
            dispatchToUi: action => action(),
            showWidgetOverride: (item, _) => openedBeforeHide.Add(item.Type));

        Task staggeredTask = hideManager.ShowEnabledStaggeredAsync(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(50));
        Assert.True(cancelGate.Wait(TimeSpan.FromSeconds(5)));
        hideManager.HideAll();
        await staggeredTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(openedBeforeHide);

        // Hiding widgets while the dashboard is still loading cancels the startup.
        var nextDashboard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task waiting = hideManager.ShowEnabledStaggeredAsync(
            TimeSpan.Zero, TimeSpan.Zero, dashboardReady: nextDashboard.Task);
        hideManager.HideAll();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        nextDashboard.SetResult();
        Assert.Single(openedBeforeHide);

        // Zero-op when no widgets are enabled.
        var disabledSettings = TestSettings.Create();
        disabledSettings.Update(state => state.Widgets.Enabled = false);
        int delayCalls = 0;
        int displayCalls = 0;
        using var disabledManager = new WidgetManager(
            disabledSettings,
            theme,
            loc,
            environmentFactory: () => throw new InvalidOperationException("unused"),
            refreshSamplingDemand: _ => { },
            windowFactory: (_, _, _, _, _) => throw new InvalidOperationException("unused"),
            displayFactory: () =>
            {
                displayCalls++;
                return new DisplayService();
            },
            delayAsync: (_, _) =>
            {
                delayCalls++;
                return Task.CompletedTask;
            },
            dispatchToUi: action => action(),
            showWidgetOverride: (_, _) => { });

        await disabledManager.ShowEnabledStaggeredAsync(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(300));
        Assert.Equal(0, delayCalls);
        Assert.Equal(0, displayCalls);

        // Dispose cancels staggered open cleanly and prevents further openings.
        disabledManager.Dispose();
        await disabledManager.ShowEnabledStaggeredAsync(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(300));
        Assert.Equal(0, delayCalls);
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
        Assert.Equal(TimeSpan.FromSeconds(8), warmVisible.StandbyCleanerDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), warmVisible.BatteryHistoryDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), warmVisible.WidgetInitialDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(300), warmVisible.WidgetStaggerDelay);
        Assert.Equal(TimeSpan.FromSeconds(18), warmVisible.PostStartupTrimDelay);

        ColdStartSchedule minimizedColdBoot = App.ComputeStartupDelays(startMinimized: true, tickCount64Ms: 30_000);
        Assert.True(minimizedColdBoot.IsColdStart);
        Assert.Equal(TimeSpan.FromSeconds(5), minimizedColdBoot.PowerPlanPollDelay);
        Assert.Equal(TimeSpan.FromSeconds(12), minimizedColdBoot.HeavyAppsDelay);
        Assert.Equal(TimeSpan.FromSeconds(15), minimizedColdBoot.AppProfilesDelay);
        Assert.Equal(TimeSpan.FromSeconds(25), minimizedColdBoot.StandbyCleanerDelay);
        Assert.Equal(TimeSpan.FromSeconds(45), minimizedColdBoot.BatteryHistoryDelay);
        Assert.Equal(TimeSpan.FromSeconds(8), minimizedColdBoot.WidgetInitialDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(350), minimizedColdBoot.WidgetStaggerDelay);
        Assert.Equal(TimeSpan.FromSeconds(25), minimizedColdBoot.PostStartupTrimDelay);

        ColdStartSchedule minimizedWarmOs = App.ComputeStartupDelays(startMinimized: true, tickCount64Ms: 600_000);
        Assert.True(minimizedWarmOs.IsColdStart);
        Assert.Equal(TimeSpan.FromSeconds(5), minimizedWarmOs.WidgetInitialDelay);

        ColdStartSchedule visibleColdBoot = App.ComputeStartupDelays(startMinimized: false, tickCount64Ms: 45_000);
        Assert.True(visibleColdBoot.IsColdStart);
        Assert.Equal(TimeSpan.FromSeconds(10), visibleColdBoot.HeavyAppsDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(2500), visibleColdBoot.WidgetInitialDelay);
    }
}

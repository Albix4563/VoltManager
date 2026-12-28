using System.IO;
using VoltManager.Models;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Host;

namespace VoltManager.Tests;

public sealed class BatteryHistorySamplingTests
{
    [Fact]
    public void Power_flow_skips_Wmi_on_desktop_and_refreshes_capacity_after_invalidation()
    {
        bool batteryPresent = false;
        int statusReads = 0;
        int capacityReads = 0;
        var service = new PowerFlowService(
            () =>
            {
                statusReads++;
                return new BatteryPowerSnapshot { RemainingCapacityMwh = 10_000 };
            },
            () => batteryPresent,
            () => ++capacityReads * 20_000);

        Assert.False(service.GetState().Available);
        Assert.Equal(0, statusReads);
        Assert.Equal(0, capacityReads);
        batteryPresent = true;
        Assert.Equal(50, service.GetState().BatteryPercent);
        Assert.Equal(50, service.GetState().BatteryPercent);
        Assert.Equal(1, capacityReads);

        service.InvalidateFullCapacity();
        Assert.Equal(25, service.GetState().BatteryPercent);
        Assert.Equal(3, statusReads);
        Assert.Equal(2, capacityReads);
    }

    [Fact]
    public void Power_flow_retries_transient_null_capacity_before_60s_without_losing_permanent_null_backoff()
    {
        long nowSeconds = 0;
        int capacityReads = 0;
        int?[] results = [null, 50_000];
        var service = new PowerFlowService(
            () => new BatteryPowerSnapshot { RemainingCapacityMwh = 25_000 },
            () => true,
            () =>
            {
                int idx = capacityReads++;
                return idx < results.Length ? results[idx] : null;
            },
            new FakeClock(() => nowSeconds));

        Assert.Null(service.GetState().BatteryPercent);
        Assert.Equal(1, capacityReads);

        // Next 5s dashboard poll should recover from a single transient null.
        nowSeconds = 5;
        Assert.Equal(50, service.GetState().BatteryPercent);
        Assert.Equal(2, capacityReads);

        // Valid values stay cached across polls.
        nowSeconds = 300;
        Assert.Equal(50, service.GetState().BatteryPercent);
        Assert.Equal(2, capacityReads);
    }

    [Fact]
    public void Power_flow_backs_off_repeated_null_capacity_reads_to_60s()
    {
        long nowSeconds = 0;
        int capacityReads = 0;
        var service = new PowerFlowService(
            () => new BatteryPowerSnapshot { RemainingCapacityMwh = 25_000 },
            () => true,
            () => { capacityReads++; return null; },
            new FakeClock(() => nowSeconds));

        service.GetState();
        Assert.Equal(1, capacityReads);

        nowSeconds = 4;
        service.GetState();
        Assert.Equal(1, capacityReads);

        nowSeconds = 5;
        service.GetState();
        Assert.Equal(2, capacityReads);

        nowSeconds = 19;
        service.GetState();
        Assert.Equal(2, capacityReads);

        nowSeconds = 20;
        service.GetState();
        Assert.Equal(3, capacityReads);

        nowSeconds = 79;
        service.GetState();
        Assert.Equal(3, capacityReads);

        nowSeconds = 80;
        service.GetState();
        Assert.Equal(4, capacityReads);
    }

    private sealed class FakeClock(Func<long> seconds) : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => seconds() * TimeSpan.TicksPerSecond;
    }

    [Theory]
    [InlineData(true, 128, 255, false)]
    [InlineData(false, 128, 255, null)]
    [InlineData(true, 255, 255, null)]
    [InlineData(true, 255, 50, null)]
    [InlineData(true, 128, 50, null)]
    [InlineData(true, 128, 101, null)]
    [InlineData(true, 129, 255, null)]
    [InlineData(true, 136, 255, null)]
    [InlineData(true, 0, 255, null)]
    [InlineData(true, 8, 201, null)]
    [InlineData(true, 3, 50, null)]
    [InlineData(true, 0, 50, true)]
    [InlineData(true, 9, 100, true)]
    public void Only_unambiguous_native_absence_can_skip_history(bool success, byte flags, byte percent, bool? expected)
    {
        Assert.Equal(expected, HardwareInfoService.HistoryBatteryPresence(
            success, acLineStatus: 1, flags, percent, uint.MaxValue, uint.MaxValue));
    }

    [Theory]
    [InlineData(0, 1800u, 3600u)]
    [InlineData(0, uint.MaxValue, uint.MaxValue)]
    [InlineData(255, uint.MaxValue, uint.MaxValue)]
    [InlineData(2, uint.MaxValue, uint.MaxValue)]
    [InlineData(1, 1800u, uint.MaxValue)]
    [InlineData(1, uint.MaxValue, 3600u)]
    [InlineData(1, 0u, uint.MaxValue)]
    [InlineData(1, uint.MaxValue, 0u)]
    [InlineData(1, uint.MaxValue - 1, uint.MaxValue)]
    [InlineData(1, uint.MaxValue, uint.MaxValue - 1)]
    public void Inconsistent_no_battery_report_still_records_the_flow_reading(
        byte acLineStatus, uint remainingSeconds, uint fullSeconds)
    {
        using var sample = new Sample();
        bool? hint = HardwareInfoService.HistoryBatteryPresence(
            true, acLineStatus, flags: 128, percent: 255, remainingSeconds, fullSeconds);
        sample.History.SampleIfCurrent(() => true, () => hint, sample.Flow.GetState);

        Assert.Equal(1, sample.Reads);
        Assert.Equal(51, Assert.Single(sample.History.GetHistory()).Pct);
        Assert.Null(hint);
    }

    [Fact]
    public void A_discharging_battery_with_reported_lifetimes_is_still_present()
    {
        Assert.True(HardwareInfoService.HistoryBatteryPresence(
            true, acLineStatus: 0, flags: 2, percent: 20, remainingSeconds: 1800, fullSeconds: 9000));
    }

    [Fact]
    public void Each_history_sample_probes_again_and_preserves_flow_on_unknown_or_failure()
    {
        using var sample = new Sample();
        int probes = 0;
        bool? Probe() => ++probes switch
        {
            1 or 3 => false,
            2 => true,
            4 => throw new InvalidOperationException("Probe unavailable"),
            _ => null
        };

        for (int i = 0; i < 5; i++)
            sample.History.SampleIfCurrent(() => true, Probe, sample.Flow.GetState);

        Assert.Equal(5, probes);
        Assert.Equal(3, sample.Reads);
        Assert.Equal(new int?[] { 51, 52, 53 }, sample.History.GetHistory().Select(s => s.Pct));
        // A direct, explicitly requested read is independent of the history preflight.
        Assert.Equal(54, sample.Flow.GetState().BatteryPercent);
    }

    [Theory]
    [InlineData("before", 0, 0)]
    [InlineData("probe", 1, 0)]
    [InlineData("flow", 1, 1)]
    public void Old_epoch_cannot_request_or_record_after_restart(string restartAt, int expectedProbes, int expectedReads)
    {
        using var lifecycle = new RestartableLifecycle();
        var epoch = lifecycle.Start();
        int probes = 0;
        void RestartAt(string at)
        {
            if (at != restartAt) return;
            lifecycle.Stop();
            lifecycle.Start();
        }

        using var sample = new Sample(() => RestartAt("flow"));
        RestartAt("before");
        sample.History.SampleIfCurrent(() => lifecycle.IsCurrent(epoch),
            () => { probes++; RestartAt("probe"); return true; }, sample.Flow.GetState);

        Assert.Equal(expectedProbes, probes);
        Assert.Equal(expectedReads, sample.Reads);
        Assert.False(sample.History.IsLoaded);
        Assert.False(File.Exists(sample.Path));
    }

    private sealed class Sample : IDisposable
    {
        private readonly string _root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(_root, "history.json");
        public BatteryHistoryService History { get; }
        public PowerFlowService Flow { get; }
        public int Reads { get; private set; }

        public Sample(Action? onRead = null)
        {
            History = new BatteryHistoryService(Path, minInterval: TimeSpan.Zero);
            Flow = new PowerFlowService(() =>
            {
                onRead?.Invoke();
                return new BatteryPowerSnapshot
                {
                    RemainingCapacityMwh = 50 + ++Reads,
                    FullChargedCapacityMwh = 100,
                };
            });
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}

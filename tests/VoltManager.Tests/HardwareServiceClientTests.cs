using VoltManager.Models;
using VoltManager.Services;
using Xunit;

namespace VoltManager.Tests;

public class HardwareServiceClientTests
{
    [Fact]
    public void Client_bootstraps_named_pipe_service_for_isolated_monitoring()
    {
        using HardwareServiceClient? client = HardwareServiceClient.TryStart();
        Assert.NotNull(client);
    }

    [Fact]
    public void Deferred_access_is_non_blocking_and_forwards_when_ready()
    {
        int factoryCalls = 0;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var inner = new StubHardwareAccess();
        using var access = new DeferredHardwareAccess(() =>
        {
            Interlocked.Increment(ref factoryCalls);
            started.Set();
            release.Wait();
            return inner;
        });

        // Strictly lazy: constructor, Available, and empty requests never invoke the factory.
        Assert.False(access.IsStarted);
        Assert.False(access.Available);
        Assert.Same(SensorReport.Empty, access.Read(HardwareSampleRequest.Empty));
        Assert.Equal(0, Volatile.Read(ref factoryCalls));

        // First non-empty read starts initialization asynchronously without blocking.
        Assert.Same(SensorReport.Empty, access.Read());
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, Volatile.Read(ref factoryCalls));
        Assert.False(access.Available);

        // Repeated reads while starting do not invoke the factory a second time.
        Assert.Same(SensorReport.Empty, access.Read());
        Assert.Equal(1, Volatile.Read(ref factoryCalls));

        release.Set();
        Assert.True(SpinWait.SpinUntil(() => access.Available, TimeSpan.FromSeconds(10)));
        Assert.Same(inner.Report, access.Read());
    }

    [Fact]
    public void Deferred_access_shuts_down_after_idle_timeout_and_restarts_on_demand()
    {
        DateTime now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var created = new List<StubHardwareAccess>();
        using var access = new DeferredHardwareAccess(
            () =>
            {
                var instance = new StubHardwareAccess();
                lock (created) created.Add(instance);
                return instance;
            },
            idleTimeout: TimeSpan.FromSeconds(120),
            utcNow: () => now);

        Assert.Same(SensorReport.Empty, access.Read());
        Assert.True(SpinWait.SpinUntil(() => access.Available, TimeSpan.FromSeconds(10)));
        Assert.Single(created);
        Assert.Same(created[0].Report, access.Read());

        // Not yet idle at 119s.
        now = now.AddSeconds(119);
        Assert.False(access.TryShutdownIfIdle());
        Assert.True(access.Available);
        Assert.Equal(0, created[0].DisposeCount);

        // Empty read after 120s triggers idle shutdown and disposes the underlying access.
        now = now.AddSeconds(1);
        Assert.Same(SensorReport.Empty, access.Read(HardwareSampleRequest.Empty));
        Assert.False(access.Available);
        Assert.False(access.IsStarted);
        Assert.Equal(1, created[0].DisposeCount);

        // Next non-empty read transparently restarts on demand.
        now = now.AddSeconds(5);
        Assert.Same(SensorReport.Empty, access.Read());
        Assert.True(SpinWait.SpinUntil(() => access.Available, TimeSpan.FromSeconds(10)));
        Assert.Equal(2, created.Count);
        Assert.Same(created[1].Report, access.Read());
    }

    [Fact]
    public void Client_idle_expiration_helper_respects_timeout_boundary()
    {
        DateTime t0 = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        TimeSpan timeout = TimeSpan.FromSeconds(120);

        Assert.False(HardwareServiceClient.IsIdleExpired(DateTime.MinValue, t0, timeout));
        Assert.False(HardwareServiceClient.IsIdleExpired(t0, t0.AddSeconds(119), timeout));
        Assert.True(HardwareServiceClient.IsIdleExpired(t0, t0.AddSeconds(120), timeout));
        Assert.False(HardwareServiceClient.IsIdleExpired(t0, t0.AddSeconds(300), TimeSpan.Zero));
    }

    [Fact]
    public void Client_reuses_two_second_sensor_sample_unless_forced_or_invalidated()
    {
        using HardwareServiceClient? client = HardwareServiceClient.TryStart();
        Assert.NotNull(client);
        long before = client.RequestCount;
        client.Read();
        long afterFirstRead = client.RequestCount;
        client.Read();
        Assert.True(afterFirstRead > before);
        Assert.Equal(afterFirstRead, client.RequestCount);
        client.Read(force: true);
        Assert.True(client.RequestCount > afterFirstRead);
        client.Invalidate();
        long afterInvalidate = client.RequestCount;
        client.Read();
        Assert.True(client.RequestCount > afterInvalidate);
    }

    [Fact]
    public void Client_cache_requires_request_coverage_and_respects_requested_interval()
    {
        DateTime t0 = DateTime.UtcNow;
        var temperaturesOnly = new HardwareSampleRequest(true, false, TimeSpan.FromSeconds(2));
        var full = new HardwareSampleRequest(true, true, TimeSpan.FromSeconds(10));
        Assert.True(HardwareServiceClient.IsReadFresh(t0, t0.AddSeconds(1), temperaturesOnly, temperaturesOnly));
        Assert.False(HardwareServiceClient.IsReadFresh(t0, t0.AddSeconds(1), temperaturesOnly, full));
        Assert.True(HardwareServiceClient.IsReadFresh(t0, t0.AddSeconds(9), full, full));
        Assert.False(HardwareServiceClient.IsReadFresh(t0, t0.AddSeconds(10), full, full));
    }

    [Fact]
    public void Sensor_payload_prefers_temperatures_and_is_capped()
    {
        var readings = Enumerable.Range(0, 40)
            .Select(i => new SensorReading { Name = "Clock " + i, Type = "clock", Value = i + 1 }).ToList();
        readings.InsertRange(0, Enumerable.Range(0, 8)
            .Select(i => new SensorReading { Name = "Temp " + i, Type = "temp", Value = 40 + i }));
        var capped = SensorAggregation.CapForUi(readings);
        Assert.Equal(SensorAggregation.MaxUiSensors, capped.Count);
        Assert.All(capped.Take(8), reading => Assert.Equal("temp", reading.Type));
        Assert.Equal(24, capped.Count(reading => reading.Type == "clock"));
    }

    [Theory]
    [InlineData("4", "5", true)]
    [InlineData("5", "5", false)]
    [InlineData("6", "5", false)]
    [InlineData(null, "5", false)]
    [InlineData("abc", "5", false)]
    public void Late_replies_from_timed_out_calls_are_recognized_as_stale(string? responseId, string requestId, bool stale)
        => Assert.Equal(stale, HardwareServiceClient.IsStaleResponseId(responseId, requestId));

    private sealed class StubHardwareAccess : IHardwareAccess
    {
        public int DisposeCount { get; private set; }
        public SensorReport Report { get; } = new();
        public bool Available => true;
        public SensorReport Read(bool force = false) => Report;
        public SensorReport Read(HardwareSampleRequest request, bool force = false) => Report;
        public void Invalidate() { }
        public void Dispose() => DisposeCount++;
    }
}

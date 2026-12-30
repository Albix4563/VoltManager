
using VoltManager.Features.Monitoring;

namespace VoltManager.Tests.GameDetection;

public class GpuCounterProviderTests
{
    [Fact]
    public void Constructor_does_not_initialize_counters_eagerly_before_first_read()
    {
        using var provider = new GpuCounterProvider();
        Assert.False(provider.IsInitStarted);
    }

    [Fact]
    public void Counter_refresh_is_slower_without_per_process_detection()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), GpuCounterProvider.CounterRefreshInterval(true));
        Assert.Equal(TimeSpan.FromSeconds(60), GpuCounterProvider.CounterRefreshInterval(false));
    }

    [Theory]
    [InlineData("pid_9184_luid_0x00000000_0x0000C1DA_phys_0_eng_0_engtype_3D", 9184)]
    [InlineData("pid_4_luid_0x00000000_0x00009C4A_phys_0_eng_3_engtype_High Priority 3D", 4)]
    [InlineData("pid_23516_luid_0x00000000_0x0000FA31_phys_1_eng_0_engtype_VideoDecode", 23516)]
    [InlineData("PID_9184_luid_0x00000000_phys_0_eng_0_engtype_3D", 9184)]
    public void TryParsePidFromInstanceName_reads_the_pid_prefix(string instance, int expected)
        => Assert.Equal(expected, GpuCounterProvider.TryParsePidFromInstanceName(instance));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("luid_0x00000000_0x0000C1DA_phys_0_eng_0_engtype_3D")]
    [InlineData("pid_luid_0x00000000_phys_0_eng_0_engtype_3D")]
    [InlineData("pid_abcd_luid_0x00000000_phys_0_eng_0_engtype_3D")]
    [InlineData("pid_0_luid_0x00000000_phys_0_eng_0_engtype_3D")]
    [InlineData("pid_-12_luid_0x00000000_phys_0_eng_0_engtype_3D")]
    [InlineData("pid_99999999999999_luid_0x00000000_phys_0_eng_0_engtype_3D")]
    public void TryParsePidFromInstanceName_returns_zero_for_unusable_names(string instance)
        => Assert.Equal(0, GpuCounterProvider.TryParsePidFromInstanceName(instance));

    [Fact]
    public void AccumulatePerProcess_sums_every_engine_of_the_same_pid()
    {
        var map = new Dictionary<int, double>();

        GpuCounterProvider.AccumulatePerProcess(map, "pid_9184_luid_0x0_phys_0_eng_0_engtype_3D", 34.5);
        GpuCounterProvider.AccumulatePerProcess(map, "pid_9184_luid_0x0_phys_0_eng_1_engtype_High Priority 3D", 12.25);
        GpuCounterProvider.AccumulatePerProcess(map, "pid_1200_luid_0x0_phys_0_eng_0_engtype_3D", 4);

        Assert.Equal(46.75, map[9184]);
        Assert.Equal(4, map[1200]);
    }

    [Fact]
    public void AccumulatePerProcess_ignores_unusable_names_and_non_positive_values()
    {
        var map = new Dictionary<int, double>();

        GpuCounterProvider.AccumulatePerProcess(map, "engtype_3D", 40);
        GpuCounterProvider.AccumulatePerProcess(map, "pid_9184_luid_0x0_phys_0_eng_0_engtype_3D", 0);
        GpuCounterProvider.AccumulatePerProcess(map, "pid_9184_luid_0x0_phys_0_eng_0_engtype_3D", -3);

        Assert.Empty(map);
    }

    [Fact]
    public void AccumulatePerProcess_clamps_each_pid_at_one_hundred()
    {
        var map = new Dictionary<int, double>();

        GpuCounterProvider.AccumulatePerProcess(map, "pid_9184_luid_0x0_phys_0_eng_0_engtype_3D", 80);
        GpuCounterProvider.AccumulatePerProcess(map, "pid_9184_luid_0x0_phys_0_eng_1_engtype_3D", 80);

        Assert.Equal(100, map[9184]);
    }

    [Fact]
    public void Gpu_sample_is_reused_for_two_seconds()
    {
        var t0 = DateTime.UnixEpoch;

        Assert.False(GpuCounterProvider.IsSampleFresh(DateTime.MinValue, t0));
        Assert.False(GpuCounterProvider.IsSampleFresh(t0, t0.AddMilliseconds(-1)));
        Assert.True(GpuCounterProvider.IsSampleFresh(t0, t0.AddMilliseconds(1999)));
        Assert.False(GpuCounterProvider.IsSampleFresh(t0, t0.AddSeconds(2)));
    }

    [Fact]
    public void Pressure_only_gpu_sample_is_reused_for_five_seconds()
    {
        var t0 = DateTime.UnixEpoch;
        var interval = TimeSpan.FromSeconds(5);

        Assert.True(GpuCounterProvider.IsSampleFresh(t0, t0.AddMilliseconds(4999), interval));
        Assert.False(GpuCounterProvider.IsSampleFresh(t0, t0.AddSeconds(5), interval));
    }

    [Fact]
    public void Dispose_does_not_wait_for_a_gate_held_by_a_slow_enumeration()
    {
        var provider = new GpuCounterProvider();
        object gate = typeof(GpuCounterProvider)
            .GetField("_gate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(provider)!;
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            lock (gate)
            {
                held.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            }
        }) { IsBackground = true };
        holder.Start();
        Assert.True(held.Wait(TimeSpan.FromSeconds(5)));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        provider.Dispose();
        watch.Stop();
        release.Set();
        Assert.True(holder.Join(TimeSpan.FromSeconds(5)));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Dispose blocked for {watch.Elapsed}");
        Assert.Equal(0, provider.Read(TimeSpan.Zero, collectPerProcess: false, force: true));
    }

    [Fact]
    public void Dispose_is_idempotent_and_read_after_dispose_returns_zero()
    {
        var provider = new GpuCounterProvider();

        provider.Dispose();
        provider.Dispose();
        provider.Reset();

        Assert.Equal(0, provider.Read(TimeSpan.Zero, collectPerProcess: true, force: true));
    }

    [Fact]
    public void Refresh_failure_releases_old_counters_and_retries_only_after_monotonic_deadline()
    {
        var fake = new FakeGpu { Names = [FirstEngine, SecondEngine] };
        using var provider = fake.StartAndDrainInitialization();
        Assert.Equal(42, Read(provider));
        Assert.Equal(2, provider.PerProcess3D.ByPid.Count);

        fake.EnumerationFails = true;
        fake.Clock.Advance(10_000);
        AssertUnavailable(provider);
        Assert.All(fake.Handles, counter => Assert.Equal(1, counter.DisposeCalls));
        Assert.Equal(2, fake.Enumerations);

        fake.EnumerationFails = false;
        fake.Clock.JumpUtc(TimeSpan.FromDays(90));
        fake.Clock.Advance(4_999);
        AssertUnavailable(provider);
        Assert.Equal(2, fake.Enumerations);
        fake.Clock.JumpUtc(TimeSpan.FromDays(-180));
        fake.Clock.Advance(1);
        AssertUnavailable(provider);
        fake.CompleteDiscovery();
        Assert.Equal(42, Read(provider));

        Assert.True(provider.GpuAvailable);
        Assert.Equal(fake.Clock.GetUtcNow().UtcDateTime, provider.SampledAtUtc);
        Assert.Equal(21, provider.PerProcess3D.ByPid[24]);
        provider.Dispose();
        Assert.All(fake.Handles, counter => Assert.Equal(1, counter.DisposeCalls));
    }

    [Fact]
    public void Clock_rollback_does_not_keep_an_old_sample_in_the_cache()
    {
        var fake = new FakeGpu();
        using var provider = fake.StartAndDrainInitialization();
        Assert.Equal(21, Read(provider));

        fake.EnumerationFails = true;
        fake.Clock.Advance(10_000);
        fake.Clock.JumpUtc(TimeSpan.FromDays(-1));
        Assert.Equal(0, provider.Read());
        Assert.False(provider.GpuAvailable);
        Assert.Null(provider.SampledAtUtc);
        Assert.Equal(2, fake.Enumerations);
    }

    [Fact]
    public void Retry_intervals_grow_to_a_cap_and_restart_after_a_valid_sample()
    {
        var fake = new FakeGpu { EnumerationFails = true, EnumerationDurationMs = 3_000 };
        using var provider = fake.StartAndDrainInitialization();

        foreach (int delay in new[] { 5_000, 10_000, 20_000, 40_000, 60_000, 60_000 })
        {
            int before = fake.Enumerations;
            fake.Clock.Advance(delay - 1);
            AssertUnavailable(provider);
            Assert.Equal(before, fake.Enumerations);

            fake.Clock.Advance(1);
            AssertUnavailable(provider);
            Assert.Equal(before, fake.Enumerations);
            fake.CompleteDiscovery();
            Assert.Equal(before + 1, fake.Enumerations);
            AssertUnavailable(provider);
            Assert.Equal(before + 1, fake.Enumerations);
        }

        fake.EnumerationFails = false;
        fake.Clock.Advance(60_000);
        Parallel.For(0, 16, _ => AssertUnavailable(provider));
        Assert.Equal(7, fake.Enumerations);
        fake.CompleteDiscovery();
        Assert.Equal(8, fake.Enumerations);
        Assert.Equal(21, Read(provider));

        fake.EnumerationFails = true;
        fake.Clock.Advance(10_000);
        AssertUnavailable(provider);

        fake.EnumerationFails = false;
        fake.Clock.Advance(4_999);
        AssertUnavailable(provider);
        fake.Clock.Advance(1);
        AssertUnavailable(provider);
        fake.CompleteDiscovery();
        Assert.Equal(21, Read(provider));
    }

    [Fact]
    public void No_supported_engines_is_unavailable_without_repeated_enumeration()
    {
        var fake = new FakeGpu { Names = ["pid_12_engtype_VideoDecode"] };
        using var provider = fake.StartAndDrainInitialization();

        AssertUnavailable(provider);
        Assert.Equal(1, fake.Enumerations);
        Assert.Empty(fake.Handles);

        fake.Names = [FirstEngine];
        fake.Clock.Advance(5_000);
        AssertUnavailable(provider);
        fake.CompleteDiscovery();
        Assert.Equal(21, Read(provider));
        Assert.Single(fake.Handles);
    }

    [Fact]
    public void Failure_during_priming_releases_removed_retained_and_unprimed_counters_once()
    {
        var fake = new FakeGpu { Names = [FirstEngine, SecondEngine] };
        using var provider = fake.StartAndDrainInitialization();
        Assert.Equal(42, Read(provider));

        Assert.Single(fake.Handles, counter => counter.Name == FirstEngine).DisposeFails = true;
        fake.Names = [SecondEngine, ThirdEngine];
        fake.OnRead = (c, _) => c.Name == ThirdEngine
            ? throw new InvalidOperationException("synthetic priming failure")
            : 21;
        fake.Clock.Advance(10_000);
        AssertUnavailable(provider);
        Assert.Equal(3, fake.Handles.Count);
        Assert.All(fake.Handles, counter => Assert.Equal(1, counter.DisposeCalls));

        fake.OnRead = (_, _) => 7;
        fake.Clock.Advance(5_000);
        AssertUnavailable(provider);
        fake.CompleteDiscovery();
        Assert.Equal(14, Read(provider));
        provider.Dispose();
        Assert.All(fake.Handles, counter => Assert.Equal(1, counter.DisposeCalls));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void No_valid_read_does_not_publish_a_zero_sample_and_counts_towards_backoff(bool throws)
    {
        var fake = new FakeGpu
        {
            OnRead = (_, read) => read == 1 ? 0
                : throws ? throw new InvalidOperationException("synthetic read failure")
                : float.NaN,
        };
        using var provider = fake.StartAndDrainInitialization();

        AssertUnavailable(provider);
        Assert.Equal(1, Assert.Single(fake.Handles).DisposeCalls);
        fake.Clock.Advance(5_000);
        AssertUnavailable(provider);
        fake.CompleteDiscovery();
        AssertUnavailable(provider);
        Assert.Equal(2, fake.Enumerations);

        fake.OnRead = (_, _) => 0;
        fake.Clock.Advance(9_999);
        AssertUnavailable(provider);
        Assert.Equal(2, fake.Enumerations);
        fake.Clock.Advance(1);
        AssertUnavailable(provider);
        fake.CompleteDiscovery();
        Assert.Equal(0, Read(provider)); // A real zero is available, not an outage.
        Assert.True(provider.GpuAvailable);
        Assert.Equal(fake.Clock.GetUtcNow().UtcDateTime, provider.SampledAtUtc);
        Assert.Empty(provider.PerProcess3D.ByPid);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(-1F)]
    public void Invalid_one_of_multiple_reads_is_not_aggregated(float invalid)
    {
        var fake = new FakeGpu
        {
            Names = [FirstEngine, SecondEngine],
            OnRead = (counter, _) => counter.Name == FirstEngine ? invalid : 21,
        };
        using var provider = fake.StartAndDrainInitialization();

        Assert.Equal(21, Read(provider));
        Assert.True(provider.GpuAvailable);
        Assert.Equal(21, Assert.Single(provider.PerProcess3D.ByPid).Value);
        Assert.All(fake.Handles, counter => Assert.Equal(0, counter.DisposeCalls));
    }

    [Fact]
    public void Reset_invalidates_queued_initialization_and_restarts_discovery_without_old_backoff()
    {
        var fake = new FakeGpu { EnumerationFails = true };
        using var provider = fake.CreateProvider();

        Read(provider);
        Read(provider);
        Assert.Single(fake.Initialization);
        provider.Reset();
        Read(provider);
        Assert.Equal(2, fake.Initialization.Count);
        fake.Initialization.Dequeue()();
        Assert.Equal(0, fake.Enumerations);
        fake.Initialization.Dequeue()();
        Assert.Equal(1, fake.Enumerations);
        AssertUnavailable(provider);

        fake.EnumerationFails = false;
        provider.Reset();
        Read(provider);
        fake.Initialization.Dequeue()();
        Assert.Equal(21, Read(provider));
        Assert.Equal(2, fake.Enumerations);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Dispose_during_counter_io_stops_further_io_and_releases_handles_once(
        bool duringInitialization, bool duringCreation)
    {
        var fake = new FakeGpu { Names = [FirstEngine, SecondEngine] };
        using var provider = fake.CreateProvider();
        Read(provider);
        Action initialize = fake.Initialization.Dequeue();
        if (!duringInitialization)
        {
            initialize();
            Assert.Equal(42, Read(provider));
        }

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        void Hold()
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("fake I/O was not released");
        }

        int extraReads = 0;
        if (duringCreation) fake.OnCreate = Hold;
        fake.OnRead = (_, _) =>
        {
            if (duringCreation || entered.Task.IsCompleted) extraReads++;
            else Hold();
            return 82;
        };
        Task<double> worker = Task.Run(() =>
        {
            if (duringInitialization) initialize();
            return Read(provider);
        });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(Task.Run(provider.Dispose), Task.Run(provider.Dispose))
                .WaitAsync(TimeSpan.FromSeconds(3));
            AssertUnavailable(provider);
            Assert.All(fake.Handles, counter => Assert.Equal(0, counter.DisposeCalls));
        }
        finally
        {
            release.Set();
            await worker.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(0, await worker);
        AssertUnavailable(provider);
        Assert.Equal(0, extraReads);
        Assert.Equal(duringInitialization ? 1 : 2, fake.Handles.Count);
        Assert.All(fake.Handles, counter => Assert.Equal(1, counter.DisposeCalls));
        fake.Clock.Advance(60_000);
        AssertUnavailable(provider);
        Assert.Equal(1, fake.Enumerations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_discovery_does_not_block_read_or_start_twice(bool disposeDuringDiscovery)
    {
        var fake = new FakeGpu { EnumerationFails = true };
        using var provider = fake.StartAndDrainInitialization();
        fake.EnumerationFails = false;
        fake.Clock.Advance(5_000);
        Assert.Equal(1, fake.Enumerations); // Advancing time alone does not wake discovery.

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        fake.OnEnumerate = () =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("fake discovery was not released");
        };
        Task? recovery = null;
        fake.QueueOverride = work => recovery = Task.Run(work);

        Task<double> dueRead = Task.Run(() => Read(provider));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, await dueRead.WaitAsync(TimeSpan.FromSeconds(1)));
            await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => AssertUnavailable(provider))))
                .WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(2, fake.Enumerations);
            Assert.Empty(fake.Handles);
            if (disposeDuringDiscovery)
                await Task.Run(provider.Dispose).WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            release.Set();
            await dueRead.WaitAsync(TimeSpan.FromSeconds(5));
            if (recovery != null) await recovery.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.False(provider.GpuAvailable); // Discovery primes counters, but does not publish an unseen sample.
        if (disposeDuringDiscovery)
        {
            AssertUnavailable(provider);
            Assert.Empty(fake.Handles);
            Assert.Equal(2, fake.Enumerations);
            return;
        }

        Assert.Equal(21, Read(provider));
        Assert.True(provider.GpuAvailable);
        Assert.Equal(2, fake.Enumerations);
    }

    [Fact]
    public void Recovered_sample_is_timestamped_after_slow_discovery_and_sampling()
    {
        var fake = new FakeGpu { EnumerationFails = true };
        using var provider = fake.StartAndDrainInitialization();
        fake.EnumerationFails = false;
        fake.EnumerationDurationMs = 16_000;
        fake.OnRead = (_, read) =>
        {
            if (read > 1) fake.Clock.Advance(250);
            return 21;
        };
        fake.Clock.Advance(5_000);

        AssertUnavailable(provider);
        fake.CompleteDiscovery();
        Assert.Equal(21, Read(provider));
        Assert.Equal(fake.Clock.GetUtcNow().UtcDateTime, provider.SampledAtUtc);
        Assert.Equal(provider.SampledAtUtc, provider.PerProcess3D.TimestampUtc);
        Assert.Equal(21, provider.PerProcess3D.ByPid[12]);
    }

    [Fact]
    public void A_late_invalid_read_does_not_make_an_earlier_valid_observation_look_fresh()
    {
        var fake = new FakeGpu { Names = [FirstEngine, SecondEngine] };
        using var provider = fake.StartAndDrainInitialization();
        DateTime startedAtUtc = fake.Clock.GetUtcNow().UtcDateTime;

        int reads = 0;
        fake.OnRead = (_, _) =>
        {
            if (++reads == 1) return 21;
            fake.Clock.Advance(16_000);
            return float.NaN;
        };

        Assert.Equal(21, Read(provider));
        Assert.True(provider.GpuAvailable);
        Assert.Equal(startedAtUtc, provider.SampledAtUtc);
        Assert.Equal(startedAtUtc, provider.PerProcess3D.TimestampUtc);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Queued_recovery_cannot_start_after_dispose_or_reset(bool dispose)
    {
        var fake = new FakeGpu { EnumerationFails = true };
        using var provider = fake.StartAndDrainInitialization();

        fake.Clock.Advance(5_000);
        AssertUnavailable(provider);
        Assert.Single(fake.Initialization);

        fake.EnumerationFails = false;
        if (dispose) provider.Dispose();
        else provider.Reset();

        fake.CompleteDiscovery();
        Assert.Equal(1, fake.Enumerations);
        Assert.Empty(fake.Handles);
        AssertUnavailable(provider);

        if (dispose)
        {
            Assert.Empty(fake.Initialization);
            return;
        }

        fake.CompleteDiscovery();
        Assert.Equal(2, fake.Enumerations);
        Assert.Equal(21, Read(provider));
    }

    [Fact]
    public async Task Contention_while_healthy_reuses_the_last_observation_without_refreshing_its_timestamp()
    {
        var fake = new FakeGpu();
        using var provider = fake.StartAndDrainInitialization();
        Assert.Equal(21, Read(provider));
        DateTime? previousSample = provider.SampledAtUtc;
        fake.Clock.Advance(500);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        fake.OnRead = (_, _) =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("fake read was not released");
            return 42;
        };
        var sampling = Task.Run(() => Read(provider));

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(21, await Task.Run(() => Read(provider)).WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(previousSample, provider.SampledAtUtc);
            Assert.Equal(previousSample, provider.PerProcess3D.TimestampUtc);
        }
        finally
        {
            release.Set();
            await sampling.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(42, await sampling);
        Assert.Equal(fake.Clock.GetUtcNow().UtcDateTime, provider.SampledAtUtc);
        Assert.Equal(1, fake.Enumerations);
    }

    private const string FirstEngine = "pid_12_engtype_3D";
    private const string SecondEngine = "pid_24_engtype_High Priority 3D";
    private const string ThirdEngine = "pid_35_engtype_3D";

    private static double Read(GpuCounterProvider provider) =>
        provider.Read(TimeSpan.Zero, collectPerProcess: true, force: true);

    private static void AssertUnavailable(GpuCounterProvider provider)
    {
        Assert.Equal(0, Read(provider));
        Assert.False(provider.GpuAvailable);
        Assert.Null(provider.SampledAtUtc);
        Assert.Empty(provider.PerProcess3D.ByPid);
        Assert.Equal(DateTime.MinValue, provider.PerProcess3D.TimestampUtc);
    }

    private sealed class FakeGpu
    {
        public readonly Queue<Action> Initialization = new();
        public readonly List<FakeCounter> Handles = new();
        public readonly FakeClock Clock = new();
        public string[] Names = [FirstEngine];
        public bool EnumerationFails;
        public int EnumerationDurationMs;
        public int Enumerations;
        public Func<FakeCounter, int, float> OnRead = (_, _) => 21;
        public Action? OnCreate;
        public Action? OnEnumerate;
        public Action<Action>? QueueOverride;

        public GpuCounterProvider CreateProvider()
            => new(Enumerate, CreateCounter, Clock, work =>
            {
                if (QueueOverride != null) QueueOverride(work);
                else Initialization.Enqueue(work);
            });

        public GpuCounterProvider StartAndDrainInitialization()
        {
            var provider = CreateProvider();
            Assert.Equal(0, Read(provider));
            Assert.False(provider.GpuAvailable);
            Assert.Equal(0, Enumerations);
            CompleteDiscovery();
            return provider;
        }

        public void CompleteDiscovery()
        {
            Assert.Single(Initialization);
            Initialization.Dequeue()();
        }

        private string[] Enumerate()
        {
            Enumerations++;
            OnEnumerate?.Invoke();
            Clock.Advance(EnumerationDurationMs);
            return EnumerationFails ? throw new InvalidOperationException("synthetic discovery failure") : Names;
        }

        private FakeCounter CreateCounter(string name)
        {
            var counter = new FakeCounter(name, (handle, read) => OnRead(handle, read));
            Handles.Add(counter);
            OnCreate?.Invoke();
            return counter;
        }
    }

    private sealed class FakeCounter(string name, Func<FakeCounter, int, float> onRead)
        : GpuCounterProvider.IGpuCounter
    {
        private int _reads;
        public string Name { get; } = name;
        public int DisposeCalls { get; private set; }
        public bool DisposeFails { get; set; }
        public float NextValue() => onRead(this, ++_reads);
        public void Dispose()
        {
            DisposeCalls++;
            if (DisposeFails) throw new InvalidOperationException("synthetic disposal failure");
        }
    }

    private sealed class FakeClock : TimeProvider
    {
        private long _timestamp;
        private DateTimeOffset _utc = DateTimeOffset.UnixEpoch;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public override DateTimeOffset GetUtcNow() => _utc;
        public void Advance(int milliseconds)
        {
            var elapsed = TimeSpan.FromMilliseconds(milliseconds);
            _timestamp += elapsed.Ticks;
            JumpUtc(elapsed);
        }

        public void JumpUtc(TimeSpan elapsed) => _utc += elapsed;
    }

}

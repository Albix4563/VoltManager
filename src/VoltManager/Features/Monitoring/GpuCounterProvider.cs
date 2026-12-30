using System.Diagnostics;
using VoltManager.Host;

namespace VoltManager.Features.Monitoring;

/// <summary>
/// GPU usage via "GPU Engine" performance counters (sum of engtype_3D utilization).
/// Initial discovery and recovery are asynchronous and requested by reads.
/// While unavailable, reads return immediately and request a retry only after backoff.
/// </summary>
public class GpuCounterProvider : IDisposable
{
    private static readonly TimeSpan DefaultSampleInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DisposeGateTimeout = TimeSpan.FromMilliseconds(200);

    internal static TimeSpan CounterRefreshInterval(bool collectPerProcess)
        => collectPerProcess ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly Func<string[]> _enumerate;
    private readonly Func<string, IGpuCounter> _createCounter;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _queueInitialization;
    private volatile Initialization _initialization = new();
    private Dictionary<string, IGpuCounter>? _counters;
    private long _lastRefreshTimestamp;
    private TimeSpan _retryDelay;
    private DateTime _lastSampleUtc = DateTime.MinValue;
    private double _lastValue;
    private bool _refreshFaulted;
    private bool _readFaulted;
    private volatile bool _gpuAvailable;
    private int _disposed;
    private volatile Gpu3DSnapshot _perProcess = Gpu3DSnapshot.Empty;

    private sealed class Initialization
    {
        public int Started;
        public volatile bool Ready;
    }

    internal interface IGpuCounter : IDisposable
    {
        float NextValue();
    }

    private sealed class PerformanceGpuCounter(string instanceName) : IGpuCounter
    {
        private readonly PerformanceCounter _counter =
            new("GPU Engine", "Utilization Percentage", instanceName, readOnly: true);

        public float NextValue() => _counter.NextValue();
        public void Dispose() => _counter.Dispose();
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    internal bool IsInitStarted
    {
        get
        {
            var initialization = _initialization;
            return Volatile.Read(ref initialization.Started) != 0;
        }
    }

    public bool GpuAvailable => !IsDisposed && _gpuAvailable;
    public DateTime? SampledAtUtc
    {
        get
        {
            DateTime sample = _lastSampleUtc;
            return GpuAvailable && sample != DateTime.MinValue ? sample : null;
        }
    }

    /// <summary>Per-PID 3D utilization collected by the last <see cref="Read()"/>, with its timestamp.</summary>
    public Gpu3DSnapshot PerProcess3D => GpuAvailable ? _perProcess : Gpu3DSnapshot.Empty;

    public sealed record Gpu3DSnapshot(IReadOnlyDictionary<int, double> ByPid, DateTime TimestampUtc)
    {
        public static readonly Gpu3DSnapshot Empty =
            new(new Dictionary<int, double>(), DateTime.MinValue);
    }

    public GpuCounterProvider()
        : this(() => new PerformanceCounterCategory("GPU Engine").GetInstanceNames(),
            instance => new PerformanceGpuCounter(instance), TimeProvider.System)
    {
    }

    internal GpuCounterProvider(Func<string[]> enumerate, Func<string, IGpuCounter> createCounter,
        TimeProvider clock, Action<Action>? queueInitialization = null)
    {
        _enumerate = enumerate;
        _createCounter = createCounter;
        _clock = clock;
        _queueInitialization = queueInitialization ?? (work => _ = Task.Run(work));
    }

    private void QueueDiscovery(Initialization initialization)
    {
        if (!IsDisposed && initialization == _initialization)
            _queueInitialization(() => InitCounters(initialization));
    }

    private void InitCounters(Initialization initialization)
    {
        lock (_gate)
        {
            if (IsDisposed || initialization != _initialization) return;
            try
            {
                RefreshCounters();
                initialization.Ready = true;
            }
            finally
            {
                if (IsDisposed) DisposeCounters();
            }
        }
    }

    private void RefreshCounters()
    {
        try
        {
            // engtype_3D + High Priority 3D (WDDM 2.x). Avoid summing every engine type.
            var current = _enumerate().Where(IsGpu3DEngine).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (IsDisposed) return;

            var counters = _counters ??= new Dictionary<string, IGpuCounter>(StringComparer.OrdinalIgnoreCase);
            foreach (string removed in counters.Keys.Where(instance => !current.Contains(instance)).ToArray())
            {
                if (counters.Remove(removed, out var counter))
                    DisposeCounter(counter);
            }
            foreach (string added in current.Where(instance => !counters.ContainsKey(instance)))
            {
                if (IsDisposed) return;
                var counter = _createCounter(added);
                counters.Add(added, counter); // Own it before priming can fail.
                if (IsDisposed) return;
                counter.NextValue();
            }

            _refreshFaulted = false;
            if (counters.Count == 0) MarkUnavailable();
            else _lastRefreshTimestamp = _clock.GetTimestamp();
        }
        catch (Exception ex)
        {
            MarkUnavailable();
            _refreshFaulted = Logger.WarnOnce(_refreshFaulted, "GPU counters unavailable", ex);
        }
    }

    private void MarkUnavailable()
    {
        ClearSample();
        DisposeCounters();
        // Measure from completion, even if discovery/disposal itself took a long time.
        _lastRefreshTimestamp = _clock.GetTimestamp();
        _retryDelay = _retryDelay == TimeSpan.Zero
            ? FirstRetryDelay
            : TimeSpan.FromTicks(Math.Min(MaxRetryDelay.Ticks, 2 * _retryDelay.Ticks));
    }

    private void ClearSample()
    {
        _gpuAvailable = false;
        _lastSampleUtc = DateTime.MinValue;
        _lastValue = 0;
        _perProcess = Gpu3DSnapshot.Empty;
    }

    public double Read() => Read(DefaultSampleInterval, collectPerProcess: true);

    public double Read(TimeSpan sampleInterval, bool collectPerProcess, bool force = false)
    {
        if (IsDisposed) return 0;
        var initialization = _initialization;
        if (!initialization.Ready)
        {
            if (Interlocked.CompareExchange(ref initialization.Started, 1, 0) == 0)
                QueueDiscovery(initialization);
            return 0;
        }

        // Ready can change before we enter the gate. Never wait behind a newly
        // queued recovery; during other contention reuse only the last observation.
        if (!System.Threading.Monitor.TryEnter(_gate))
            return GpuAvailable ? Volatile.Read(ref _lastValue) : 0;

        bool retry = false;
        try
        {
            if (IsDisposed || initialization != _initialization || !initialization.Ready) return 0;
            if (_counters != null)
            {
                double result = ReadLocked(sampleInterval, collectPerProcess, force);
                return IsDisposed ? 0 : result;
            }

            retry = _clock.GetElapsedTime(_lastRefreshTimestamp) >= _retryDelay;
            if (retry) initialization.Ready = false; // Reserve a single recovery until it finishes.
        }
        finally
        {
            if (IsDisposed) DisposeCounters();
            System.Threading.Monitor.Exit(_gate);
        }

        if (retry) QueueDiscovery(initialization);
        return 0;
    }

    private double ReadLocked(TimeSpan sampleInterval, bool collectPerProcess, bool force)
    {
        DateTime nowUtc = _clock.GetUtcNow().UtcDateTime;
        if (!force && IsSampleFresh(_lastSampleUtc, nowUtc, sampleInterval)) return _lastValue;

        ValidationMetrics.Increment(ValidationCounter.GpuSamples);
        if (_clock.GetElapsedTime(_lastRefreshTimestamp) >= CounterRefreshInterval(collectPerProcess))
            RefreshCounters();
        if (IsDisposed || _counters == null) return 0;

        double sum = 0;
        DateTime? lastSuccessfulSample = null;
        bool anyFailed = false;
        Dictionary<int, double>? byPid = collectPerProcess ? new Dictionary<int, double>() : null;
        foreach (var pair in _counters)
        {
            if (IsDisposed) return 0;
            try
            {
                float value = pair.Value.NextValue();
                if (!float.IsFinite(value) || value < 0) continue;
                lastSuccessfulSample = _clock.GetUtcNow().UtcDateTime;
                sum += value;
                if (byPid != null) AccumulatePerProcess(byPid, pair.Key, value);
            }
            catch (Exception ex) { anyFailed = true; _readFaulted = Logger.WarnOnce(_readFaulted, "GPU counter read failed", ex); }
        }
        if (IsDisposed) return 0;
        if (!anyFailed) _readFaulted = false;
        if (lastSuccessfulSample is not { } sampledAtUtc)
        {
            MarkUnavailable();
            return 0;
        }

        _retryDelay = TimeSpan.Zero;
        _lastSampleUtc = sampledAtUtc;
        if (byPid != null) _perProcess = new Gpu3DSnapshot(byPid, sampledAtUtc);
        _lastValue = Math.Min(100, Math.Round(sum, 1));
        _gpuAvailable = true;
        return _lastValue;
    }

    internal void Reset()
    {
        lock (_gate)
        {
            if (IsDisposed) return;
            ClearSample();
            DisposeCounters();
            _retryDelay = TimeSpan.Zero;
            _refreshFaulted = false;
            _readFaulted = false;
            _initialization = new();
        }
    }

    internal static bool IsSampleFresh(DateTime lastSampleUtc, DateTime nowUtc)
        => IsSampleFresh(lastSampleUtc, nowUtc, DefaultSampleInterval);

    internal static bool IsSampleFresh(DateTime lastSampleUtc, DateTime nowUtc, TimeSpan sampleInterval)
        => lastSampleUtc != DateTime.MinValue && nowUtc >= lastSampleUtc && nowUtc - lastSampleUtc < sampleInterval;

    private void DisposeCounters()
    {
        var counters = _counters;
        _counters = null;
        if (counters == null) return;
        foreach (var counter in counters.Values) DisposeCounter(counter);
    }

    private static void DisposeCounter(IGpuCounter counter)
    {
        try { counter.Dispose(); }
        catch (Exception ex) { Logger.Warn("GPU counter disposal failed: " + ex.Message); }
    }

    /// <summary>
    /// Extracts the owning PID from a "GPU Engine" instance name
    /// ("pid_9184_luid_0x…_engtype_3D"), or 0 when the name is not usable.
    /// </summary>
    public static int TryParsePidFromInstanceName(string instanceName)
    {
        if (string.IsNullOrEmpty(instanceName)) return 0;
        if (!instanceName.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return 0;

        int end = instanceName.IndexOf('_', 4);
        if (end < 0) end = instanceName.Length;
        var digits = instanceName.AsSpan(4, end - 4);
        if (digits.IsEmpty) return 0;
        foreach (char ch in digits)
            if (!char.IsAsciiDigit(ch)) return 0;

        return int.TryParse(digits, out int pid) && pid > 0 ? pid : 0;
    }

    /// <summary>
    /// Adds one engine sample to the per-PID map. A process can own several 3D engines,
    /// so samples are summed and clamped to 100.
    /// </summary>
    public static void AccumulatePerProcess(IDictionary<int, double> byPid, string instanceName, double value)
    {
        if (double.IsNaN(value) || value <= 0) return;
        int pid = TryParsePidFromInstanceName(instanceName);
        if (pid == 0) return;

        byPid.TryGetValue(pid, out double current);
        byPid[pid] = Math.Min(100, current + value);
    }

    public static bool IsGpu3DEngine(string instanceName)
    {
        // "...engtype_3D" or "...engtype_High Priority 3D"
        if (instanceName.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase)) return true;
        return instanceName.EndsWith("engtype_High Priority 3D", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // A cold PERFLIB enumeration can hold the gate for seconds; shutdown must
        // not wait for it. If the owner misses the flag, deferred cleanup still owns
        // the gate before detaching anything (the owner may already have drained it).
        if (!System.Threading.Monitor.TryEnter(_gate, DisposeGateTimeout))
        {
            _ = Task.Run(() =>
            {
                lock (_gate) DisposeCounters();
            });
            return;
        }

        try { DisposeCounters(); }
        finally { System.Threading.Monitor.Exit(_gate); }
    }
}

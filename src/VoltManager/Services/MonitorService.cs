using System.Diagnostics;
using System.Runtime.InteropServices;
using VoltManager.Models;
using VoltManager.Performance;

namespace VoltManager.Services;

public readonly record struct MonitorSamplingDemand(
    bool VisualDetails,
    bool ThermalProtection,
    bool GpuProcessDetection);

/// <summary>Configurable metrics loop on a background timer. Degrades per-metric on counter failure.</summary>
public partial class MonitorService : IDisposable
{
    internal readonly record struct SystemCpuTimes(ulong Idle, ulong Kernel, ulong User);

    private PerformanceCounter? _diskCounter;
    private PerformanceCounter? _cpuFreqCounter;
    private PerformanceCounter? _cpuPerfCounter;
    private readonly DateTime _createdUtc = DateTime.UtcNow;
    private readonly GpuCounterProvider _gpu;
    private readonly VramCounterProvider _vram;
    private readonly HardwareSensorProvider _sensors;
    private readonly double _ramTotalGb;
    private readonly TimeSpan _processPollingInterval;
    private readonly ProcessMetricsSampler _processMetrics = new(
        () => ProcessSnapshotProvider.Get(ProcessSnapshotMaxAge), Environment.ProcessorCount);
    private System.Threading.Timer? _timer;
    private int _tickRunning; // reentrancy guard: skip a tick if the prior one is still in WMI
    private bool _tickFaulted; // throttles error logging to once per failure streak
    private bool _ramFaulted;  // same throttle for the native RAM query
    private bool _clockFaulted; // and for the CPU-clock fallback chain
    private bool _ramClockFaulted;
    private double? _cachedCpuClock;
    private double? _cachedRamClock;
    private DateTime _nextCpuClockRefreshUtc;
    private DateTime _nextRamClockRefreshUtc;
    private DateTime? _lastDiskSampleUtc;
    private volatile bool _cpuInfoReady;
    private bool _diskInitQueued;
    private bool _cpuInfoInitQueued;
    private SystemCpuTimes _lastCpuTimes;
    private bool _hasLastCpuTimes;
    private int _visualDetailsRequested = 1;
    private int _thermalProtectionRequested;
    private int _gpuProcessDetectionRequested = 1;
    private int _foregroundRefreshRequested;
    private bool _disposed;
    private readonly object _cpuInfoGate = new();
    private int _counterGeneration;

    private static readonly TimeSpan CpuClockRefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RamClockRefreshInterval = TimeSpan.FromMinutes(5);

    // Under memory pressure keep the last display-only process list. Safety and
    // game detection retain their independent sensor/process sampling.
    private const double ProcessScanRamCutoffPct = 92;

    // Snapshots older than this force a fresh capture. Kept just under the shortest
    // scanner cadence so the heavy-app and app-profile loops ride along on the same
    // capture instead of enumerating the system again.
    private static readonly TimeSpan ProcessSnapshotMaxAge = TimeSpan.FromMilliseconds(2500);
    private static readonly List<SensorReading> EmptySensorReadings = new(0);

    private TimeSpan _interval = TimeSpan.FromSeconds(1);

    public event Action<MetricsSnapshot>? MetricsUpdated;
    public MetricsSnapshot Latest { get; private set; } = new();
    public MonitorSamplingDemand SamplingDemand => new(
        Volatile.Read(ref _visualDetailsRequested) != 0,
        Volatile.Read(ref _thermalProtectionRequested) != 0,
        Volatile.Read(ref _gpuProcessDetectionRequested) != 0);

    internal bool HasAnyPerformanceCountersAllocated
    {
        get
        {
            lock (_cpuInfoGate)
                return _diskCounter != null || _cpuFreqCounter != null || _cpuPerfCounter != null;
        }
    }

    // The monitor tick is user-configurable and can run slower than the 5s heavy-app scan.
    // Past this age the per-process GPU map is dropped rather than reused stale.
    private static readonly TimeSpan Gpu3DMaxAge = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Per-PID GPU 3D utilization from the last metrics tick. Empty when GPU counters are
    /// unavailable or the last read is too old to be meaningful.
    /// </summary>
    public IReadOnlyDictionary<int, double> ReadGpu3DByProcess()
    {
        var snapshot = _gpu.PerProcess3D;
        return DateTime.UtcNow - snapshot.TimestampUtc > Gpu3DMaxAge
            ? GpuCounterProvider.Gpu3DSnapshot.Empty.ByPid
            : snapshot.ByPid;
    }

    public MonitorService(IHardwareAccess? hardwareAccess = null)
    {
        // No WMI/GetSystemInfo on the startup path: cores + RAM from free OS APIs.
        _ramTotalGb = HardwareInfoService.ReadInstalledRamGb();
        int cores = Environment.ProcessorCount;
        _processPollingInterval = TimeSpan.FromSeconds(_ramTotalGb < 8 || cores <= 2
            ? 10
            : _ramTotalGb < 16 || cores <= 4 ? 6 : 3);
        _gpu = new GpuCounterProvider();
        _vram = new VramCounterProvider();
        _sensors = new HardwareSensorProvider(hardwareAccess);
        // Prime lightweight Win32 GetSystemTimes snapshot (zero PERFLIB overhead).
        // PhysicalDisk and Processor Information counters are initialized lazily on first demand.
        _hasLastCpuTimes = TryReadSystemCpuTimes(out _lastCpuTimes);
    }

    private void EnsureDiskCounterInitialized()
    {
        int generation;
        lock (_cpuInfoGate)
        {
            if (_disposed || _diskCounter != null || _diskInitQueued) return;
            _diskInitQueued = true;
            generation = _counterGeneration;
        }
        _ = Task.Run(() => InitDiskCounter(generation));
    }

    private void InitDiskCounter(int generation)
    {
        var disk = TryCreate("PhysicalDisk", "% Disk Time", "_Total");
        disk?.NextValue();
        lock (_cpuInfoGate)
        {
            if (_disposed || generation != _counterGeneration)
            {
                disk?.Dispose();
                return;
            }
            _diskCounter = disk;
        }
    }

    private void EnsureCpuInfoCountersInitialized()
    {
        int generation;
        lock (_cpuInfoGate)
        {
            if (_disposed || _cpuInfoReady || _cpuInfoInitQueued) return;
            _cpuInfoInitQueued = true;
            generation = _counterGeneration;
        }
        _ = Task.Run(() => InitCpuInfoCounters(generation));
    }

    private void InitCpuInfoCounters(int generation)
    {
        try
        {
            // Effective clock = base frequency × (% Processor Performance / 100).
            // WMI CurrentClockSpeed is almost always stuck at base on modern CPUs.
            var freq = TryCreateCpuInfoCounter("Processor Frequency");
            var perf = TryCreateCpuInfoCounter("% Processor Performance");
            // Prime: first NextValue() on a rate counter always returns 0, and with a 2s
            // cached clock that zero would stick for a couple of seconds after every launch.
            freq?.NextValue();
            perf?.NextValue();
            lock (_cpuInfoGate)
            {
                if (_disposed || generation != _counterGeneration)
                {
                    freq?.Dispose();
                    perf?.Dispose();
                    return;
                }
                _cpuFreqCounter = freq;
                _cpuPerfCounter = perf;
                _cpuInfoReady = true;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("CPU info counters init failed: " + ex.Message);
        }
    }

    private static PerformanceCounter? TryCreate(string cat, string counter, string instance)
    {
        // One-shot at startup: if the perf-counter category is missing/corrupt the
        // metric degrades to 0 — log once so that's diagnosable, not invisible.
        try { return new PerformanceCounter(cat, counter, instance, readOnly: true); }
        catch (Exception ex) { Logger.Warn($"Perf counter '{cat}\\{counter}' unavailable: " + ex.Message); return null; }
    }

    /// <summary>
    /// Processor Information instances vary: "_Total", "0,_Total", multi-socket.
    /// Prefer global _Total, then first *,_Total, then any.
    /// </summary>
    private static PerformanceCounter? TryCreateCpuInfoCounter(string counterName)
    {
        PerformanceCounter? counter = null;
        try
        {
            var category = new PerformanceCounterCategory("Processor Information");
            var instances = category.GetInstanceNames();
            if (instances.Length == 0) return null;

            string? pick =
                instances.FirstOrDefault(i => i.Equals("_Total", StringComparison.OrdinalIgnoreCase))
                ?? instances.FirstOrDefault(i => i.EndsWith(",_Total", StringComparison.OrdinalIgnoreCase))
                ?? instances.FirstOrDefault(i => i.Contains("_Total", StringComparison.OrdinalIgnoreCase))
                ?? instances[0];

            counter = new PerformanceCounter("Processor Information", counterName, pick, readOnly: true);
            counter.NextValue();
            return counter;
        }
        catch (Exception ex)
        {
            counter?.Dispose();
            Logger.Warn($"CPU info counter '{counterName}' unavailable: " + ex.Message);
            return null;
        }
    }

    public void Start(TimeSpan? interval = null)
    {
        lock (_cpuInfoGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _interval = NormalizeInterval(interval ?? _interval);
            _timer ??= new System.Threading.Timer(_ => Tick(), null, _interval, _interval);
        }
    }

    public void Stop()
    {
        System.Threading.Timer? timer;
        lock (_cpuInfoGate)
        {
            timer = _timer;
            _timer = null;
        }
        timer?.Dispose();
    }

    internal void ResetSamplingProviders()
    {
        lock (_cpuInfoGate)
        {
            if (_disposed) return;
            _counterGeneration++;
            _cpuInfoReady = false;
            _diskInitQueued = false;
            _cpuInfoInitQueued = false;
            _diskCounter?.Dispose();
            _cpuFreqCounter?.Dispose();
            _cpuPerfCounter?.Dispose();
            _diskCounter = null;
            _cpuFreqCounter = null;
            _cpuPerfCounter = null;
            _cachedCpuClock = null;
            _cachedRamClock = null;
            _nextCpuClockRefreshUtc = DateTime.MinValue;
            _nextRamClockRefreshUtc = DateTime.MinValue;
            _lastDiskSampleUtc = null;
            _hasLastCpuTimes = TryReadSystemCpuTimes(out _lastCpuTimes);
        }
        _gpu.Reset();
        _vram.Reset();
    }

    public void SetInterval(TimeSpan interval)
    {
        _interval = NormalizeInterval(interval);
        _timer?.Change(_interval, _interval);
    }

    public void SetSamplingDemand(MonitorSamplingDemand demand)
    {
        bool wasVisual = Volatile.Read(ref _visualDetailsRequested) != 0;
        Volatile.Write(ref _visualDetailsRequested, demand.VisualDetails ? 1 : 0);
        Volatile.Write(ref _thermalProtectionRequested, demand.ThermalProtection ? 1 : 0);
        Volatile.Write(ref _gpuProcessDetectionRequested, demand.GpuProcessDetection ? 1 : 0);
        if (demand.VisualDetails && !wasVisual) RequestForegroundRefresh();
    }

    public void RequestForegroundRefresh()
        => Interlocked.Exchange(ref _foregroundRefreshRequested, 1);

    internal static bool ShouldSampleVram(MonitorSamplingDemand demand)
        => demand.VisualDetails || demand.GpuProcessDetection;

    internal static TimeSpan ResolveGpuSampleInterval(MonitorSamplingDemand demand)
        => demand.GpuProcessDetection
            ? TimeSpan.FromSeconds(2)
            : demand.VisualDetails
                ? TimeSpan.FromSeconds(5)
                : TimeSpan.FromSeconds(15);

    internal static bool ShouldSampleGpu(MonitorSamplingDemand demand, DateTime createdUtc, DateTime nowUtc)
        => demand.VisualDetails
           || demand.GpuProcessDetection
           || nowUtc - createdUtc >= ResolveGpuSampleInterval(demand);

    internal static HardwareSampleRequest ResolveHardwareSampleRequest(MonitorSamplingDemand demand)
    {
        if (demand.VisualDetails)
            return new HardwareSampleRequest(true, true, TimeSpan.FromSeconds(2));
        if (demand.ThermalProtection)
            return new HardwareSampleRequest(true, false, TimeSpan.FromSeconds(2));
        return HardwareSampleRequest.Empty;
    }

    /// <summary>
    /// Computes total CPU utilization percentage in [0, 100] from two GetSystemTimes snapshots.
    /// Win32 kernel time includes idle time, so total = (kernelDelta + userDelta) and busy = total - idleDelta.
    /// </summary>
    internal static double ComputeCpuUsagePercent(SystemCpuTimes previous, SystemCpuTimes current)
    {
        if (current.Kernel < previous.Kernel || current.User < previous.User || current.Idle < previous.Idle)
            return 0;

        ulong idleDelta = current.Idle - previous.Idle;
        ulong kernelDelta = current.Kernel - previous.Kernel;
        ulong userDelta = current.User - previous.User;
        ulong total = kernelDelta + userDelta;
        if (total == 0 || idleDelta >= total)
            return 0;

        double busy = total - idleDelta;
        return Math.Clamp(busy / total * 100.0, 0.0, 100.0);
    }

    private static TimeSpan NormalizeInterval(TimeSpan interval)
    {
        var min = TimeSpan.FromSeconds(CpuAutomationSettings.MinSampleIntervalSeconds);
        var max = TimeSpan.FromSeconds(CpuAutomationSettings.MaxSampleIntervalSeconds);
        if (interval < min) return min;
        if (interval > max) return max;
        return interval;
    }

    private void Tick()
    {
        // Under saturation a WMI/perf-counter call can stall for seconds; the timer
        // would keep firing and pile overlapping ticks onto the thread pool. Skip
        // any tick that lands while the previous one is still running.
        if (Interlocked.Exchange(ref _tickRunning, 1) == 1) return;
        try
        {
            ValidationMetrics.Increment(ValidationCounter.MonitorTicks);
            DateTime nowUtc = DateTime.UtcNow;
            MonitorSamplingDemand demand = SamplingDemand;
            bool forceAccessoryRefresh = demand.VisualDetails
                && Interlocked.Exchange(ref _foregroundRefreshRequested, 0) != 0;
            double cpu = ReadCpuUsage();
            double disk = Latest.Disk;
            bool diskAvailable;
            if (demand.VisualDetails)
                EnsureDiskCounterInitialized();
            lock (_cpuInfoGate)
            {
                diskAvailable = demand.VisualDetails && _diskCounter != null;
                if (diskAvailable)
                {
                    disk = Math.Min(100, SafeRead(_diskCounter));
                    _lastDiskSampleUtc = nowUtc;
                }
            }
            TimeSpan gpuInterval = ResolveGpuSampleInterval(demand);
            double gpu = ShouldSampleGpu(demand, _createdUtc, nowUtc)
                ? _gpu.Read(gpuInterval, demand.GpuProcessDetection, forceAccessoryRefresh)
                : Latest.Gpu;
            VramMemorySnapshot? vram = ShouldSampleVram(demand)
                ? _vram.Read(forceAccessoryRefresh)
                : null;
            var (usedGb, pct) = ReadRam();
            var sensors = _sensors.Read(ResolveHardwareSampleRequest(demand), forceAccessoryRefresh);

            double? finalCpuClock = demand.VisualDetails
                ? sensors.CpuClock ?? ReadCpuClockFallback()
                : null;
            double? finalRamClock = demand.VisualDetails
                ? sensors.RamClock ?? ReadRamClockWmi()
                : null;

            Latest = new MetricsSnapshot
            {
                TimestampUtc = nowUtc,
                Cpu = Math.Round(cpu, 1),
                Gpu = gpu,
                GpuAvailable = _gpu.GpuAvailable,
                GpuSampledAtUtc = _gpu.SampledAtUtc,
                RamPct = Math.Round(pct, 1),
                RamUsedGb = Math.Round(usedGb, 1),
                RamTotalGb = _ramTotalGb,
                Disk = Math.Round(disk, 1),
                DiskAvailable = diskAvailable,
                DiskSampledAtUtc = _lastDiskSampleUtc,
                CpuTemp = sensors.CpuTemp,
                GpuTemp = sensors.GpuTemp,
                CpuClock = finalCpuClock,
                RamClock = finalRamClock,
                SensorsAvailable = _sensors.Available,
                SensorSampledAtUtc = sensors.SampledAtUtc,
                SensorDetailsAvailable = demand.VisualDetails && sensors.DetailsAvailable,
                Sensors = demand.VisualDetails ? sensors.Readings : EmptySensorReadings,
                CpuCoreTemps = demand.VisualDetails ? (sensors.CpuCoreTemps ?? EmptySensorReadings) : EmptySensorReadings,
                Vram = vram,
            };
            MetricsUpdated?.Invoke(Latest);

            if (_tickFaulted)
            {
                _tickFaulted = false;
                Logger.Info("Metrics loop recovered.");
            }
        }
        catch (Exception ex)
        {
            // Never let a counter glitch kill the 1s timer loop. Log only the
            // first failure of a streak so a persistent fault can't spam the log.
            if (!_tickFaulted)
            {
                _tickFaulted = true;
                Logger.Error("Metrics loop tick failed", ex);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _tickRunning, 0);
        }
    }

    private static double SafeRead(PerformanceCounter? c)
    {
        try { return c?.NextValue() ?? 0; }
        catch { return 0; }
    }

    private double ReadCpuUsage()
    {
        if (!TryReadSystemCpuTimes(out SystemCpuTimes current))
            return Latest.Cpu;

        lock (_cpuInfoGate)
        {
            if (!_hasLastCpuTimes)
            {
                _lastCpuTimes = current;
                _hasLastCpuTimes = true;
                return 0;
            }

            double usage = ComputeCpuUsagePercent(_lastCpuTimes, current);
            _lastCpuTimes = current;
            return usage;
        }
    }

    private static bool TryReadSystemCpuTimes(out SystemCpuTimes times)
    {
        if (!GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user))
        {
            times = default;
            return false;
        }

        times = new SystemCpuTimes(idle.ToUInt64(), kernel.ToUInt64(), user.ToUInt64());
        return true;
    }

    private (double usedGb, double pct) ReadRam()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

            double total = status.TotalPhysical;
            double used = total - status.AvailablePhysical;
            _ramFaulted = false;
            return (used / (1024.0 * 1024 * 1024), total > 0 ? used / total * 100 : 0);
        }
        catch (Exception ex) { _ramFaulted = Logger.WarnOnce(_ramFaulted, "Native RAM query failed", ex); }
        return (Latest.RamUsedGb, Latest.RamPct);
    }

    /// <summary>
    /// 1) Processor Information effective MHz (base × % performance)
    /// 2) WMI CurrentClockSpeed (base-only, last resort)
    /// </summary>
    private double? ReadCpuClockFallback()
    {
        var now = DateTime.UtcNow;
        if (now < _nextCpuClockRefreshUtc) return _cachedCpuClock;
        _nextCpuClockRefreshUtc = now + CpuClockRefreshInterval;

        try
        {
            double? fromPerf = ReadCpuClockFromPerf();
            if (fromPerf is > 0)
            {
                _clockFaulted = false;
                _cachedCpuClock = fromPerf;
                return _cachedCpuClock;
            }

            IReadOnlyList<(double Current, double Max)> values = WmiQuery.Read(
                @"root\cimv2",
                "SELECT CurrentClockSpeed, MaxClockSpeed FROM Win32_Processor",
                mo => (
                    mo["CurrentClockSpeed"] != null ? Convert.ToDouble(mo["CurrentClockSpeed"]) : 0,
                    mo["MaxClockSpeed"] != null ? Convert.ToDouble(mo["MaxClockSpeed"]) : 0));
            foreach ((double current, double max) in values)
            {
                double pick = current > 0 ? current : max;
                if (pick <= 0) continue;
                _clockFaulted = false;
                _cachedCpuClock = pick;
                return _cachedCpuClock;
            }
        }
        catch (Exception ex) { _clockFaulted = Logger.WarnOnce(_clockFaulted, "CPU-clock fallback failed", ex); }
        return _cachedCpuClock;
    }

    private double? ReadCpuClockFromPerf()
    {
        if (!_cpuInfoReady)
        {
            EnsureCpuInfoCountersInitialized();
            return null;
        }

        lock (_cpuInfoGate)
        {
            var freq = _cpuFreqCounter;
            var perf = _cpuPerfCounter;
            if (freq == null || perf == null) return null;
            try
            {
                double baseMhz = freq.NextValue();
                double perfPct = perf.NextValue();
                return SensorAggregation.EffectiveCpuMhz(baseMhz, perfPct);
            }
            catch (Exception ex)
            {
                _clockFaulted = Logger.WarnOnce(_clockFaulted, "CPU-clock perf counter read failed", ex);
                return null;
            }
        }
    }

    private double? ReadRamClockWmi()
    {
        var now = DateTime.UtcNow;
        if (now < _nextRamClockRefreshUtc) return _cachedRamClock;
        _nextRamClockRefreshUtc = now + RamClockRefreshInterval;

        try
        {
            // ConfiguredClockSpeed = running MT/s; Speed = rated. Prefer configured.
            IReadOnlyList<(double Configured, double Rated)> values = WmiQuery.Read(
                @"root\cimv2",
                "SELECT ConfiguredClockSpeed, Speed FROM Win32_PhysicalMemory",
                mo => (
                    mo["ConfiguredClockSpeed"] != null ? Convert.ToDouble(mo["ConfiguredClockSpeed"]) : 0,
                    mo["Speed"] != null ? Convert.ToDouble(mo["Speed"]) : 0));
            double best = 0;
            foreach ((double configured, double rated) in values)
            {
                double pick = configured > 0 ? configured : rated;
                if (pick > best) best = pick;
            }
            if (best > 0)
            {
                _ramClockFaulted = false;
                _cachedRamClock = best;
                return _cachedRamClock;
            }
        }
        catch (Exception ex) { _ramClockFaulted = Logger.WarnOnce(_ramClockFaulted, "RAM-clock WMI query failed", ex); }
        return _cachedRamClock;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(
        out FileTime idleTime,
        out FileTime kernelTime,
        out FileTime userTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;

        public readonly ulong ToUInt64() => ((ulong)HighDateTime << 32) | LowDateTime;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    // Display-only sampling belongs to its consumer, never to the safety timer.
    public List<ProcessInfo> GetTopProcesses(int count = 8, ResourcePressureState? resources = null)
    {
        var plan = WebViewResourceController.Resolve(resources?.Profile ?? ResourceProfile.Full,
            resources?.UiVisible ?? true);
        var interval = !plan.AllowProcessPolling || Latest.RamPct >= ProcessScanRamCutoffPct
            ? Timeout.InfiniteTimeSpan
            : plan.ProcessPollingInterval > _processPollingInterval
                ? plan.ProcessPollingInterval : _processPollingInterval;
        try
        {
            return _processMetrics.Read(count, interval, DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            Logger.Error("Process monitor update failed", ex);
            return _processMetrics.Read(count, Timeout.InfiniteTimeSpan, DateTime.UtcNow);
        }
    }

    public void Dispose()
    {
        Stop();
        lock (_cpuInfoGate)
        {
            if (_disposed) return;
            _disposed = true;
            _counterGeneration++;
            _cpuInfoReady = false;
            _diskInitQueued = false;
            _cpuInfoInitQueued = false;
            _diskCounter?.Dispose();
            _cpuFreqCounter?.Dispose();
            _cpuPerfCounter?.Dispose();
            _diskCounter = null;
            _cpuFreqCounter = null;
            _cpuPerfCounter = null;
        }
        _gpu.Dispose();
        _vram.Dispose();
        _sensors.Dispose();
        GC.SuppressFinalize(this);
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Host;

namespace VoltManager.Features.Monitoring;

public readonly record struct MonitorSamplingDemand(
    bool VisualDetails,
    bool GpuProcessDetection);

/// <summary>Configurable metrics loop on a background timer. Degrades per-metric on counter failure.</summary>
public partial class MonitorService : IDisposable
{
    internal readonly record struct SystemCpuTimes(ulong Idle, ulong Kernel, ulong User);
    private readonly SystemCpuRamSampler _system = new();
    private readonly CpuRamClockReader _clocks = new();
    private readonly object _cpuInfoGate = new();

    private readonly GpuCounterProvider _gpu;
    private readonly VramCounterProvider _vram;
    private readonly double _ramTotalGb;
    private System.Threading.Timer? _timer;
    private int _tickRunning; // reentrancy guard: skip a tick if the prior one is still in WMI
    private bool _tickFaulted; // throttles error logging to once per failure streak
    private int _visualDetailsRequested = 1;
    private int _gpuProcessDetectionRequested = 1;
    private int _foregroundRefreshRequested;
    private bool _disposed;

    private TimeSpan _interval = TimeSpan.FromSeconds(1);

    public event Action<MetricsSnapshot>? MetricsUpdated;
    public MetricsSnapshot Latest { get; private set; } = new();
    public MonitorSamplingDemand SamplingDemand => new(
        Volatile.Read(ref _visualDetailsRequested) != 0,
        Volatile.Read(ref _gpuProcessDetectionRequested) != 0);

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

    public MonitorService()
    {
        // No WMI/GetSystemInfo on the startup path: cores + RAM from free OS APIs.
        _ramTotalGb = HardwareInfoService.ReadInstalledRamGb();
        int cores = Environment.ProcessorCount;
        _processPollingInterval = TimeSpan.FromSeconds(_ramTotalGb < 8 || cores <= 2
            ? 10
            : _ramTotalGb < 16 || cores <= 4 ? 6 : 3);
        _gpu = new GpuCounterProvider();
        _vram = new VramCounterProvider();
        // Prime lightweight Win32 GetSystemTimes snapshot (zero PERFLIB overhead).
        // PhysicalDisk and Processor Information counters are initialized lazily on first demand.
        _system.Reset();
    }

    internal static double ComputeCpuUsagePercent(SystemCpuTimes previous, SystemCpuTimes current)
        => SystemCpuRamSampler.ComputeCpuUsagePercent(previous, current);

    internal static double? EffectiveCpuMhz(double baseMhz, double processorPerformancePct)
        => CpuRamClockReader.EffectiveCpuMhz(baseMhz, processorPerformancePct);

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

    public void SetInterval(TimeSpan interval)
    {
        lock (_cpuInfoGate)
        {
            _interval = NormalizeInterval(interval);
            _timer?.Change(_interval, _interval);
        }
    }

    public void SetSamplingDemand(MonitorSamplingDemand demand)
    {
        bool wasVisual = Volatile.Read(ref _visualDetailsRequested) != 0;
        Volatile.Write(ref _visualDetailsRequested, demand.VisualDetails ? 1 : 0);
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

    internal static bool ShouldSampleGpu(MonitorSamplingDemand demand)
        => demand.VisualDetails || demand.GpuProcessDetection;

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
            double cpu = _system.ReadCpuUsage(Latest.Cpu);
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
            double gpu = ShouldSampleGpu(demand)
                ? _gpu.Read(gpuInterval, demand.GpuProcessDetection, forceAccessoryRefresh)
                : Latest.Gpu;
            VramMemorySnapshot? vram = ShouldSampleVram(demand)
                ? _vram.Read(forceAccessoryRefresh)
                : null;
            var (usedGb, pct) = _system.ReadRam(Latest.RamUsedGb, Latest.RamPct);

            double? finalCpuClock = demand.VisualDetails
                ? _clocks.ReadCpuClock()
                : null;
            double? finalRamClock = demand.VisualDetails
                ? _clocks.ReadRamClockWmi()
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
                CpuClock = finalCpuClock,
                RamClock = finalRamClock,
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

    public void Dispose()
    {
        lock (_cpuInfoGate)
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            ResetDiskCounter();
            _clocks.Dispose();
        }
        _gpu.Dispose();
        _vram.Dispose();
        GC.SuppressFinalize(this);
    }
}

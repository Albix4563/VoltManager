using System.Diagnostics;
using VoltManager.Host;
using VoltManager.Interop;

namespace VoltManager.Features.Monitoring;

internal sealed class CpuRamClockReader : IDisposable
{
    private PerformanceCounter? _cpuFreqCounter;
    private PerformanceCounter? _cpuPerfCounter;
    private bool _clockFaulted; // and for the CPU-clock fallback chain
    private bool _ramClockFaulted;
    private double? _cachedCpuClock;
    private double? _cachedRamClock;
    private DateTime _nextCpuClockRefreshUtc;
    private DateTime _nextCpuClockWmiUtc;
    private bool _ramClockSampled;
    private volatile bool _cpuInfoReady;
    private bool _cpuInfoInitQueued;
    private readonly object _cpuInfoGate = new();
    private int _counterGeneration;
    private bool _disposed;

    private static readonly TimeSpan CpuClockRefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CpuClockWmiBackoff = TimeSpan.FromMinutes(1);

    internal bool HasCounters
    {
        get
        {
            lock (_cpuInfoGate)
                return _cpuFreqCounter != null || _cpuPerfCounter != null;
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

    internal void Reset()
    {
        lock (_cpuInfoGate)
        {
            if (_disposed) return;
            ResetCounters();
        }
    }

    public void Dispose()
    {
        lock (_cpuInfoGate)
        {
            if (_disposed) return;
            _disposed = true;
            ResetCounters();
        }
    }

    private void ResetCounters()
    {
        _counterGeneration++;
        _cpuInfoReady = false;
        _cpuInfoInitQueued = false;
        _cpuFreqCounter?.Dispose();
        _cpuPerfCounter?.Dispose();
        _cpuFreqCounter = null;
        _cpuPerfCounter = null;
        _cachedCpuClock = null;
        _nextCpuClockRefreshUtc = DateTime.MinValue;
        _nextCpuClockWmiUtc = DateTime.MinValue;
    }

    /// <summary>
    /// 1) Processor Information effective MHz (base × % performance)
    /// 2) WMI CurrentClockSpeed (base-only, last resort)
    /// </summary>
    internal double? ReadCpuClock()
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

            if (now < _nextCpuClockWmiUtc) return _cachedCpuClock;
            _nextCpuClockWmiUtc = now + CpuClockWmiBackoff;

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

    /// <summary>Effective MHz from base frequency and % Processor Performance.</summary>
    internal static double? EffectiveCpuMhz(double baseMhz, double processorPerformancePct)
    {
        if (baseMhz <= 0 || processorPerformancePct <= 0) return null;
        double mhz = baseMhz * (processorPerformancePct / 100.0);
        if (mhz < 100 || mhz > baseMhz * 10) return null;
        return Math.Round(mhz, 0);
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
                return EffectiveCpuMhz(baseMhz, perfPct);
            }
            catch (Exception ex)
            {
                _clockFaulted = Logger.WarnOnce(_clockFaulted, "CPU-clock perf counter read failed", ex);
                return null;
            }
        }
    }

    internal double? ReadRamClockWmi()
    {
        if (_ramClockSampled) return _cachedRamClock;
        _ramClockSampled = true;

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
}

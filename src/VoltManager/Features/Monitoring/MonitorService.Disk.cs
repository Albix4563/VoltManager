using System.Diagnostics;
using System.Runtime.InteropServices;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Host;

namespace VoltManager.Features.Monitoring;

public partial class MonitorService
{
    private PerformanceCounter? _diskCounter;
    private DateTime? _lastDiskSampleUtc;
    private bool _diskInitQueued;
    private int _counterGeneration;

    internal bool HasAnyPerformanceCountersAllocated
    {
        get
        {
            lock (_cpuInfoGate)
                return _diskCounter != null || _clocks.HasCounters;
        }
    }

    internal void ResetSamplingProviders()
    {
        lock (_cpuInfoGate)
        {
            if (_disposed) return;
            ResetDiskCounter();
            _clocks.Reset();
            _system.Reset();
        }
        _gpu.Reset();
        _vram.Reset();
    }

    private void ResetDiskCounter()
    {
        _counterGeneration++;
        _diskInitQueued = false;
        _diskCounter?.Dispose();
        _diskCounter = null;
        _lastDiskSampleUtc = null;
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
        try
        {
            disk?.NextValue();
        }
        catch (Exception ex)
        {
            disk?.Dispose();
            Logger.Warn("Disk counter initialization failed: " + ex.Message);
            return;
        }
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

    private static PerformanceCounter? TryCreate(string cat, string counter, string instance)
    {
        // One-shot at startup: if the perf-counter category is missing/corrupt the
        // metric degrades to 0 — log once so that's diagnosable, not invisible.
        try { return new PerformanceCounter(cat, counter, instance, readOnly: true); }
        catch (Exception ex) { Logger.Warn($"Perf counter '{cat}\\{counter}' unavailable: " + ex.Message); return null; }
    }

    private static double SafeRead(PerformanceCounter? c)
    {
        try { return c?.NextValue() ?? 0; }
        catch { return 0; }
    }
}

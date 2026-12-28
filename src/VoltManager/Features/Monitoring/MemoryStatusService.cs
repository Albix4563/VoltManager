using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using VoltManager.Models;

namespace VoltManager.Services;

/// <summary>
/// Reads detailed memory metrics (in-use, standby and free) without modifying system memory.
/// </summary>
public static partial class MemoryStatusService
{
    // ── P/Invoke declarations ──────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint  dwLength;
        public uint  dwMemoryLoad;        // % in use
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    // ── Performance counter for standby (cached) pages ────────────────────────
    // "Memory\Standby Cache Normal Priority Bytes" + "Reserve Bytes" + "Core Bytes"
    // Summing all three gives the full standby list visible in Task Manager.
    // Initialized strictly on first standby query to avoid eager PERFLIB loads at startup.
    private static readonly object StandbyCountersGate = new();
    private static PerformanceCounter? _standbyCore;
    private static PerformanceCounter? _standbyNormal;
    private static PerformanceCounter? _standbyReserve;
    private static volatile bool _standbyCountersInitialized;

    internal static bool AreStandbyCountersInitialized => _standbyCountersInitialized;

    private static void EnsureStandbyCountersInitialized()
    {
        if (_standbyCountersInitialized) return;
        lock (StandbyCountersGate)
        {
            if (_standbyCountersInitialized) return;
            _standbyCore = TryCounter("Memory", "Standby Cache Core Bytes");
            _standbyNormal = TryCounter("Memory", "Standby Cache Normal Priority Bytes");
            _standbyReserve = TryCounter("Memory", "Standby Cache Reserve Bytes");
            _standbyCountersInitialized = true;
        }
    }

    internal static void DisposeStandbyCounters()
    {
        lock (StandbyCountersGate)
        {
            if (!_standbyCountersInitialized) return;
            DisposeCounterQuietly(_standbyCore);
            DisposeCounterQuietly(_standbyNormal);
            DisposeCounterQuietly(_standbyReserve);
            _standbyCore = null;
            _standbyNormal = null;
            _standbyReserve = null;
            _standbyCountersInitialized = false;
        }
    }

    private static PerformanceCounter? TryCounter(string cat, string name)
    {
        try { return new PerformanceCounter(cat, name, true); }
        catch { return null; }
    }

    private static void DisposeCounterQuietly(PerformanceCounter? counter)
    {
        if (counter == null) return;
        try { counter.Dispose(); }
        catch { /* best-effort: performance counter cleanup is non-fatal. */ }
    }

    /// <summary>
    /// Returns a snapshot of the current memory layout (total, in-use, standby, free).
    /// </summary>
    public static MemoryStatus GetMemoryStatus()
    {
        var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref ms))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        double total   = ms.ullTotalPhys / 1_073_741_824.0;
        double avail   = ms.ullAvailPhys / 1_073_741_824.0;

        // Standby = sum of all standby-list performance counters
        EnsureStandbyCountersInitialized();
        double standbyBytes = 0;
        lock (StandbyCountersGate)
        {
            try
            {
                standbyBytes += _standbyCore?.NextValue()   ?? 0;
                standbyBytes += _standbyNormal?.NextValue() ?? 0;
                standbyBytes += _standbyReserve?.NextValue() ?? 0;
            }
            catch { /* counters may throw on some editions */ }
        }
        double standby = standbyBytes / 1_073_741_824.0;
        standby = Math.Min(standby, avail); // sanity-cap to available physical

        double free   = Math.Max(0, avail - standby);
        double inUse  = Math.Max(0, total - avail);

        return new MemoryStatus
        {
            TotalGb   = Math.Round(total,   2),
            InUseGb   = Math.Round(inUse,   2),
            StandbyGb = Math.Round(standby, 2),
            FreeGb    = Math.Round(free,    2),
            InUsePct  = total > 0 ? Math.Round(inUse  / total * 100, 1) : 0,
            StandbyPct = total > 0 ? Math.Round(standby / total * 100, 1) : 0,
        };
    }
}

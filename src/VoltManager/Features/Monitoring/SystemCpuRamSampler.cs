using System.Runtime.InteropServices;
using VoltManager.Host;
using SystemCpuTimes = VoltManager.Features.Monitoring.MonitorService.SystemCpuTimes;

namespace VoltManager.Features.Monitoring;

internal sealed partial class SystemCpuRamSampler
{
    private readonly object _gate = new();
    private bool _ramFaulted;  // same throttle for the native RAM query
    private SystemCpuTimes _lastCpuTimes;
    private bool _hasLastCpuTimes;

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

    internal void Reset()
    {
        lock (_gate)
            _hasLastCpuTimes = TryReadSystemCpuTimes(out _lastCpuTimes);
    }

    internal double ReadCpuUsage(double fallback)
    {
        lock (_gate)
        {
            if (!TryReadSystemCpuTimes(out SystemCpuTimes current))
                return fallback;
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

    internal (double usedGb, double pct) ReadRam(double fallbackGb, double fallbackPct)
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
        return (fallbackGb, fallbackPct);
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
}

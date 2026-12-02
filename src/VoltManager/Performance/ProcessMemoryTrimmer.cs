using System.Runtime;
using System.Runtime.InteropServices;
using VoltManager.Services;

namespace VoltManager.Performance;

/// <summary>
/// Performs gentle, rate-limited process working-set trimming after cold-start settle
/// and when transitioning into background/tray states. Never throws and enforces a cooldown
/// so repeated visibility transitions cannot cause page-fault thrashing.
/// </summary>
public sealed partial class ProcessMemoryTrimmer
{
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly TimeSpan _cooldown;
    private readonly Func<DateTime> _utcNow;
    private readonly Action<bool> _trimAction;
    private DateTime _lastTrimUtc = DateTime.MinValue;

    public ProcessMemoryTrimmer()
        : this(DefaultCooldown, static () => DateTime.UtcNow, DefaultTrim)
    {
    }

    internal ProcessMemoryTrimmer(
        TimeSpan cooldown,
        Func<DateTime>? utcNow = null,
        Action<bool>? trimAction = null)
    {
        _cooldown = cooldown < TimeSpan.Zero ? TimeSpan.Zero : cooldown;
        _utcNow = utcNow ?? (static () => DateTime.UtcNow);
        _trimAction = trimAction ?? DefaultTrim;
    }

    /// <summary>
    /// Attempts to trim excess pages from the process working set if the cooldown has elapsed.
    /// Returns true when the trim ran cleanly, false when rate-limited or if trimming failed.
    /// </summary>
    public bool TryTrim(bool compactGc = false)
    {
        DateTime nowUtc = _utcNow();
        lock (_gate)
        {
            if (_lastTrimUtc != DateTime.MinValue && nowUtc - _lastTrimUtc < _cooldown)
                return false;
            _lastTrimUtc = nowUtc;
        }

        try
        {
            _trimAction(compactGc);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn("Process memory trim failed: " + ex.Message);
            return false;
        }
    }

    private static void DefaultTrim(bool compactGc)
    {
        if (compactGc)
        {
            // Rate-limited, non-blocking background/post-startup settle compaction only.
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: true);
        }

        // Passing (-1, -1, 0) asks the OS memory manager to trim excess pages gently
        // without imposing hard working-set caps.
        _ = SetProcessWorkingSetSizeEx(GetCurrentProcess(), -1, -1, 0);
    }

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessWorkingSetSizeEx(
        IntPtr hProcess,
        nint dwMinimumWorkingSetSize,
        nint dwMaximumWorkingSetSize,
        uint flags);
}

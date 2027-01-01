using System.Runtime.InteropServices;
using VoltManager.Features.Gaming.GameDetection;
using VoltManager.Host;
using VoltManager.Interop;

namespace VoltManager.Features.Gaming;

/// <summary>
/// Tracks whether one of VoltManager's native surfaces is actually behind a protected
/// fullscreen window. EnumWindows already yields top-level windows in Z order, so the
/// decision can stay per-surface/per-monitor without treating focus loss as coverage.
/// </summary>
public sealed partial class ProtectedFullscreenCoverageService : IDisposable
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectShow = 0x8002;
    private const uint EventObjectHide = 0x8003;
    private const uint EventObjectLocationChange = 0x800B;
    private const int DwmwaCloaked = 14;
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;
    private const uint LwaColorKey = 0x1;
    private const uint LwaAlpha = 0x2;
    private static readonly TimeSpan ScanFallbackInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan EventCoalesceDelay = TimeSpan.FromMilliseconds(150);
    private static readonly EnumWindowsProc CoverageCallback = CollectCoverageWindow;
    private static readonly IntPtr CoverageCallbackPointer = Marshal.GetFunctionPointerForDelegate(CoverageCallback);

    private readonly Func<IReadOnlySet<int>> _protectedPids;
    private readonly object _gate = new();
    private readonly HashSet<IntPtr> _surfaces = new();
    private readonly Dictionary<IntPtr, bool> _coverage = new();
    private readonly Timer _coalesceTimer;
    private readonly Timer _fallbackTimer;
    private readonly WinEventDelegate _winEventDelegate;
    private readonly List<IntPtr> _hooks = new();
    private int _scanQueued;
    private int _scanRunning;
    private volatile bool _paused;
    private bool _disposed;

    public event Action<IntPtr, bool>? CoverageChanged;

    public ProtectedFullscreenCoverageService(Func<IReadOnlySet<int>> protectedPids)
    {
        _protectedPids = protectedPids;
        _winEventDelegate = OnWinEvent;
        _coalesceTimer = new Timer(_ => RunQueuedScan(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _fallbackTimer = new Timer(_ => QueueScan(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Start()
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_hooks.Count != 0) return;
            AddHook(EventSystemForeground);
            AddHook(EventObjectShow);
            AddHook(EventObjectHide);
            AddHook(EventObjectLocationChange);
            if (!_paused)
                _fallbackTimer.Change(ScanFallbackInterval, ScanFallbackInterval);
        }
        QueueScan();
    }

    public void Stop()
    {
        lock (_gate)
        {
            _coalesceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _fallbackTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            foreach (IntPtr hook in _hooks)
            {
                try { UnhookWinEvent(hook); } catch { /* best-effort: native hook cleanup must not block shutdown. */ }
            }
            _hooks.Clear();
            Interlocked.Exchange(ref _scanQueued, 0);
        }
    }

    public void RegisterSurface(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _disposed) return;
        lock (_gate)
        {
            _surfaces.Add(hwnd);
            _coverage.TryAdd(hwnd, false);
        }
        QueueScan();
    }

    public void UnregisterSurface(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        lock (_gate)
        {
            _surfaces.Remove(hwnd);
            _coverage.Remove(hwnd);
        }
    }

    public bool IsCovered(IntPtr hwnd)
    {
        lock (_gate) return _coverage.TryGetValue(hwnd, out bool covered) && covered;
    }

    public void NotifyProtectedProcessesChanged() => QueueScan();

    internal void SetPaused(bool paused)
    {
        lock (_gate)
        {
            if (_disposed || _paused == paused) return;
            _paused = paused;
            if (paused)
            {
                _coalesceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _fallbackTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                Interlocked.Exchange(ref _scanQueued, 0);
                return;
            }

            _fallbackTimer.Change(ScanFallbackInterval, ScanFallbackInterval);
        }
        QueueScan();
    }

    public void QueueScan()
    {
        lock (_gate)
        {
            if (_disposed || _paused) return;
            if (Interlocked.Exchange(ref _scanQueued, 1) != 0) return;
            _coalesceTimer.Change(EventCoalesceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void RunQueuedScan()
    {
        Interlocked.Exchange(ref _scanQueued, 0);
        if (_disposed || _paused || Interlocked.Exchange(ref _scanRunning, 1) != 0) return;
        try { Scan(); }
        catch (Exception ex) { Logger.Warn("Protected fullscreen coverage scan failed: " + ex.Message); }
        finally { Volatile.Write(ref _scanRunning, 0); }
    }

    private void Scan()
    {
        IntPtr[] surfaces;
        lock (_gate) surfaces = _surfaces.ToArray();
        if (surfaces.Length == 0) return;

        IReadOnlySet<int> protectedPids;
        try { protectedPids = _protectedPids(); }
        catch { protectedPids = new HashSet<int>(); }

        var windows = protectedPids.Count == 0 ? new List<CoverageWindow>() : CaptureTopLevelWindows();
        // One read per eligible HWND across all surfaces, never reuse style evidence across scans.
        var transparency = new Dictionary<IntPtr, bool>();
        foreach (IntPtr surface in surfaces)
        {
            bool covered = protectedPids.Count != 0 && IsSurfaceCovered(surface, windows, protectedPids, HasTransparency);
            bool changed;
            lock (_gate)
            {
                if (!_surfaces.Contains(surface)) continue;
                changed = !_coverage.TryGetValue(surface, out bool old) || old != covered;
                _coverage[surface] = covered;
            }
            if (changed) CoverageChanged?.Invoke(surface, covered);
        }

        bool HasTransparency(IntPtr hwnd)
        {
            if (!transparency.TryGetValue(hwnd, out bool observed))
                transparency.Add(hwnd, observed = ReadTransparencyEvidence(hwnd));
            return observed;
        }
    }

    internal static bool IsSurfaceCovered(
        IntPtr surface,
        IReadOnlyList<CoverageWindow> windows,
        IReadOnlySet<int> protectedPids,
        Func<IntPtr, bool> hasTransparency)
    {
        CoverageWindow? target = windows.FirstOrDefault(window => window.Hwnd == surface);
        if (target == null || !target.Visible || target.Minimized || target.Cloaked || target.Monitor == IntPtr.Zero)
            return false;

        foreach (var window in windows)
        {
            if (window.ZOrder >= target.ZOrder) break;
            if (!protectedPids.Contains(window.ProcessId)) continue;
            if (!window.Visible || window.Minimized || window.Cloaked) continue;
            if (window.Monitor != target.Monitor) continue;
            // A surface spanning monitors may still have visible content on the other display.
            if (target.Bounds.Width <= 0 || target.Bounds.Height <= 0 ||
                window.Bounds.X > target.Bounds.X || window.Bounds.Y > target.Bounds.Y ||
                window.Bounds.X + window.Bounds.Width < target.Bounds.X + target.Bounds.Width ||
                window.Bounds.Y + window.Bounds.Height < target.Bounds.Y + target.Bounds.Height)
                continue;
            if (!ForegroundProcessProbe.IsNearFullscreenRect(
                    (int)window.Bounds.X,
                    (int)window.Bounds.Y,
                    (int)(window.Bounds.X + window.Bounds.Width),
                    (int)(window.Bounds.Y + window.Bounds.Height),
                    (int)window.MonitorBounds.X,
                    (int)window.MonitorBounds.Y,
                    (int)(window.MonitorBounds.X + window.MonitorBounds.Width),
                    (int)(window.MonitorBounds.Y + window.MonitorBounds.Height)))
                continue;
            if (hasTransparency(window.Hwnd)) continue;
            return true;
        }
        return false;
    }

    private static bool ReadTransparencyEvidence(IntPtr hwnd)
    {
        int extendedStyle = NativeMethods.GetWindowLong(hwnd, GwlExStyle);
        // A zero style is valid, but the same return value with an error is no observation.
        if (extendedStyle == 0 && Marshal.GetLastPInvokeError() != 0) return false;

        return HasTransparencyEvidence(extendedStyle, () =>
            GetLayeredWindowAttributes(hwnd, IntPtr.Zero, out byte alpha, out uint flags)
                ? (alpha, flags)
                : null);
    }

    internal static bool HasTransparencyEvidence(int extendedStyle, Func<(byte Alpha, uint Flags)?> readLayeredAttributes)
    {
        if ((extendedStyle & WsExLayered) == 0) return false;
        // WS_EX_TRANSPARENT by itself is painting order. Combined with layered
        // composition it makes the window click-through.
        if ((extendedStyle & WsExTransparent) != 0) return true;

        // A color key may not appear in the surface. Per-pixel contents may have
        // no readable uniform attributes. Keep the existing decision in both cases.
        return readLayeredAttributes() is { } attributes &&
            (attributes.Flags & ~(LwaAlpha | LwaColorKey)) == 0 &&
            (attributes.Flags & LwaAlpha) != 0 && attributes.Alpha < byte.MaxValue;
    }

    private static List<CoverageWindow> CaptureTopLevelWindows()
    {
        var windows = new List<CoverageWindow>();
        GCHandle context = GCHandle.Alloc(windows);
        try
        {
            EnumWindows(CoverageCallbackPointer, GCHandle.ToIntPtr(context));
        }
        finally
        {
            context.Free();
        }
        return windows;
    }

    private static bool CollectCoverageWindow(IntPtr hwnd, IntPtr context)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd) ||
            !GetWindowRect(hwnd, out RECT rect) ||
            GCHandle.FromIntPtr(context).Target is not List<CoverageWindow> windows)
            return true;

        if (GetWindowThreadProcessId(hwnd, out uint pid) == 0) pid = 0;
        var bounds = new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        PixelRect monitorBounds = default;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            monitorBounds = new PixelRect(
                info.rcMonitor.Left,
                info.rcMonitor.Top,
                info.rcMonitor.Right - info.rcMonitor.Left,
                info.rcMonitor.Bottom - info.rcMonitor.Top);

        windows.Add(new CoverageWindow(hwnd, windows.Count, unchecked((int)pid), monitor, bounds, monitorBounds,
            Visible: true, Minimized: false, Cloaked: false));
        return true;
    }

    private void AddHook(uint eventId)
    {
        IntPtr hook = SetWinEventHook(
            eventId,
            eventId,
            IntPtr.Zero,
            Marshal.GetFunctionPointerForDelegate(_winEventDelegate),
            0,
            0,
            WineventOutOfContext | WineventSkipOwnProcess);
        if (hook != IntPtr.Zero) _hooks.Add(hook);
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        // Ignore child controls/caret events, which can arrive continuously during rendering.
        if (eventType == EventSystemForeground || (hwnd != IntPtr.Zero && idObject == 0 && idChild == 0))
            QueueScan();
    }

    internal static bool IsCloaked(IntPtr hwnd)
    {
        try
        {
            int cloaked = 0;
            int hr = DwmGetWindowAttribute(hwnd, DwmwaCloaked, out cloaked, sizeof(int));
            return hr == 0 && cloaked != 0;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        Stop();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _coalesceTimer.Dispose();
            _fallbackTimer.Dispose();
            _surfaces.Clear();
            _coverage.Clear();
        }
    }

    internal sealed record CoverageWindow(
        IntPtr Hwnd,
        int ZOrder,
        int ProcessId,
        IntPtr Monitor,
        PixelRect Bounds,
        PixelRect MonitorBounds,
        bool Visible,
        bool Minimized,
        bool Cloaked);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(IntPtr callback, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLayeredWindowAttributes(IntPtr hwnd, IntPtr colorKey, out byte alpha, out uint flags);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr eventHook,
        IntPtr callback,
        uint processId,
        uint threadId,
        uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWinEvent(IntPtr hook);
}

public readonly record struct PixelRect(double X, double Y, double Width, double Height);

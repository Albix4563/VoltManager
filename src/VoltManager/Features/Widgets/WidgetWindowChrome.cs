using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Drawing = System.Drawing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Bridge;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Services;

using VoltManager.Interop;
using static VoltManager.Interop.NativeMethods;

namespace VoltManager;

public partial class WidgetWindow
{
    private const int WmNcLButtonDown = 0xA1;
    private const int WmExitSizeMove = 0x0232;
    private static readonly IntPtr HtCaption = new(0x2);
    private static readonly IntPtr HtRight = new(0xB);
    private static readonly IntPtr HtBottom = new(0xF);

    // WS_EX_TOOLWINDOW excludes this window from the Alt+Tab switcher and taskbar
    // (in combination with WindowStyle=None + ShowInTaskbar=False in XAML).
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private const int NativeBoundsTolerancePx = 2;
    private HwndSource? _hwndSource;
    private bool _applyingPlacement;
    private bool _nativeResizeInProgress;
    private bool _relayoutPendingDuringNativeResize;

    public void ApplyPlacement(WidgetPlacement placement, string sizeKey, string? orientation)
    {
        string normalized = WidgetSettings.NormalizeSize(_type, sizeKey);
        bool sizeChanged = !string.Equals(_size, normalized, StringComparison.OrdinalIgnoreCase);
        string normalizedOrientation = WidgetSettings.IsLauncherType(_type)
            ? WidgetSettings.NormalizeOrientation(orientation)
            : "horizontal";
        bool orientationChanged = !string.Equals(_orientation, normalizedOrientation, StringComparison.OrdinalIgnoreCase);

        if (_nativeResizeInProgress)
        {
            _relayoutPendingDuringNativeResize = true;
            return;
        }

        _size = normalized;
        _orientation = normalizedOrientation;
        ConfigureResizeBounds(placement.EffectiveDisplay);

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            Width = placement.FinalBounds.Width;
            Height = placement.FinalBounds.Height;
            Left = placement.FinalBounds.X;
            Top = placement.FinalBounds.Y;
            return;
        }

        _applyingPlacement = true;
        try
        {
            int x = (int)Math.Round(placement.FinalBounds.X);
            int y = (int)Math.Round(placement.FinalBounds.Y);
            int w = (int)Math.Round(placement.FinalBounds.Width);
            int h = (int)Math.Round(placement.FinalBounds.Height);
            ApplyNativeBounds(hwnd, x, y, w, h);
            ApplyRoundedRegion();
            if (sizeChanged || orientationChanged)
            {
                try { NavigateWidgetIfReady(_webViewLifecycleBinding.Current); }
                catch (Exception ex) { Logger.Warn("Widget placement navigation failed: " + ex.Message); }
            }
        }
        finally
        {
            _applyingPlacement = false;
        }
    }

    private void ApplyNativeBounds(IntPtr hwnd, int x, int y, int width, int height)
    {
        RECT actual = default;
        bool positioned = SetWindowPos(
            hwnd,
            IntPtr.Zero,
            x,
            y,
            width,
            height,
            SwpNoActivate | SwpNoZOrder);
        int setWindowPosError = positioned ? 0 : Marshal.GetLastWin32Error();

        if (!positioned || !GetWindowRect(hwnd, out actual) ||
            !NativeBoundsMatch(actual, x, y, width, height))
        {
            // Some Windows/display-driver combinations can accept SetWindowPos without the
            // HWND ending up at the requested geometry. Verify the postcondition and use a
            // second Win32 path instead of silently keeping stale widget bounds.
            bool moved = MoveWindow(hwnd, x, y, width, height, true);
            int moveWindowError = moved ? 0 : Marshal.GetLastWin32Error();

            if (!moved || !GetWindowRect(hwnd, out actual) ||
                !NativeBoundsMatch(actual, x, y, width, height))
            {
                Logger.Warn(
                    $"Widget '{_type}' native placement failed. " +
                    $"Requested=({x},{y},{width},{height}), " +
                    $"Actual=({actual.Left},{actual.Top},{actual.Right - actual.Left},{actual.Bottom - actual.Top}), " +
                    $"SetWindowPosError={setWindowPosError}, MoveWindowError={moveWindowError}.");
            }
            else
            {
                Logger.Warn(
                    $"Widget '{_type}' placement required MoveWindow fallback " +
                    $"(SetWindowPosError={setWindowPosError}).");
            }
        }
    }

    private static bool NativeBoundsMatch(RECT rect, int x, int y, int width, int height)
        => Math.Abs(rect.Left - x) <= NativeBoundsTolerancePx
            && Math.Abs(rect.Top - y) <= NativeBoundsTolerancePx
            && Math.Abs((rect.Right - rect.Left) - width) <= NativeBoundsTolerancePx
            && Math.Abs((rect.Bottom - rect.Top) - height) <= NativeBoundsTolerancePx;

    private void ConfigureResizeBounds(DisplayInfo display)
    {
        if (!WidgetSettings.IsLauncherType(_type)) return;

        MinWidth = 0;
        MinHeight = 0;
        MaxWidth = double.PositiveInfinity;
        MaxHeight = double.PositiveInfinity;

        var range = WidgetManager.GetLauncherLengthRange(_size, _orientation, display);
        double thickness = WidgetSettings.LauncherThickness(_size);
        if (_orientation == "vertical")
        {
            MinWidth = thickness;
            MaxWidth = thickness;
            MinHeight = range.Min;
            MaxHeight = range.Max;
        }
        else
        {
            MinWidth = range.Min;
            MaxWidth = range.Max;
            MinHeight = thickness;
            MaxHeight = thickness;
        }
    }

    private void SetTopmostFromWidget(bool topmost)
    {
        Topmost = topmost;
        _manager.SetPinned(_type, topmost);
        _bridge?.PushEvent(BridgeEventNames.WidgetTopmostChanged, new { topmost });
    }

    private void BeginNativeDrag()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, WmNcLButtonDown, HtCaption, IntPtr.Zero);
    }

    private void BeginNativeResize()
    {
        if (!WidgetSettings.IsLauncherType(_type)) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        _nativeResizeInProgress = true;
        ResizeMode = ResizeMode.CanResize;
        try
        {
            ReleaseCapture();
            // Synchronous: returns when the native size loop ends (WM_EXITSIZEMOVE already handled).
            IntPtr hitTest = _orientation == "vertical" ? HtBottom : HtRight;
            SendMessage(hwnd, WmNcLButtonDown, hitTest, IntPtr.Zero);
        }
        finally
        {
            bool relayoutPending = _relayoutPendingDuringNativeResize;
            _nativeResizeInProgress = false;
            ResizeMode = ResizeMode.NoResize;
            if (relayoutPending)
            {
                _relayoutPendingDuringNativeResize = false;
                _manager.RequestRelayout();
            }
        }
    }

    private void HookWndProc()
    {
        _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
        _hwndSource?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmExitSizeMove && !_applyingPlacement && GetWindowRect(hwnd, out var rect))
        {
            if (_nativeResizeInProgress)
            {
                _nativeResizeInProgress = false;
                ResizeMode = ResizeMode.NoResize;
                double sx = 1;
                double sy = 1;
                if (PresentationSource.FromVisual(this) is HwndSource source)
                {
                    sx = source.CompositionTarget.TransformToDevice.M11;
                    sy = source.CompositionTarget.TransformToDevice.M22;
                    if (sx <= 0) sx = 1;
                    if (sy <= 0) sy = 1;
                }
                _manager.SaveCustomSize(_type,
                    (rect.Right - rect.Left) / sx,
                    (rect.Bottom - rect.Top) / sy);
            }
            else
            {
                _manager.SaveDragOffset(_type,
                    new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top));
            }
        }
        return IntPtr.Zero;
    }

    // WebView2 stays in a non-layered HWND. The region clips both opaque and native
    // backdrop materials to the card's 18px CSS border-radius.
    private void ApplyRoundedRegion()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source || source.Handle == IntPtr.Zero)
            return;

        var m = source.CompositionTarget.TransformToDevice;
        int w = (int)Math.Round(ActualWidth > 0 ? ActualWidth * m.M11 : Width * m.M11);
        int h = (int)Math.Round(ActualHeight > 0 ? ActualHeight * m.M22 : Height * m.M22);
        if (w <= 0 || h <= 0) return;
        int d = (int)Math.Round(18 * 2 * m.M11); // diameter = 2 × 18px radius
        IntPtr region = CreateRoundRectRgn(0, 0, w + 1, h + 1, d, d);
        if (region != IntPtr.Zero && SetWindowRgn(source.Handle, region, true) == 0)
            DeleteObject(region);
    }

    private void ApplyToolWindowStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        if ((exStyle & WS_EX_TOOLWINDOW) == 0
            && SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW) == 0)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 0)
                Logger.Warn($"ApplyToolWindowStyle SetWindowLong failed (Win32={err}).");
        }
    }
}

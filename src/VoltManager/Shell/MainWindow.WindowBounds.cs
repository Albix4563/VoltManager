using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Bridge;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;
using Media = System.Windows.Media;

using VoltManager.Interop;
using static VoltManager.Interop.NativeMethods;

namespace VoltManager;

public partial class MainWindow
{
    private const double DesiredMinWidth = 1200;
    private const double DesiredMinHeight = 820;
    private const int WmExitSizeMove = 0x0232;
    private const int MdtEffectiveDpi = 0;
    private const uint MonitorDefaultToNearest = 2;

    private void UpdateAdaptiveMinimumSize(bool clampBounds = true)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;

        var (scaleX, scaleY) = GetMonitorScale(monitor, hwnd);

        double workWidth = Math.Max(1, (info.rcWork.Right - info.rcWork.Left) / scaleX);
        double workHeight = Math.Max(1, (info.rcWork.Bottom - info.rcWork.Top) / scaleY);
        MinWidth = Math.Min(DesiredMinWidth, workWidth);
        MinHeight = Math.Min(DesiredMinHeight, workHeight);

        if (!clampBounds || WindowState != WindowState.Normal) return;

        double width = Math.Clamp(Width, MinWidth, workWidth);
        double height = Math.Clamp(Height, MinHeight, workHeight);
        if (!AreClose(Width, width)) Width = width;
        if (!AreClose(Height, height)) Height = height;

        double workLeft = info.rcWork.Left / scaleX;
        double workTop = info.rcWork.Top / scaleY;
        double workRight = info.rcWork.Right / scaleX;
        double workBottom = info.rcWork.Bottom / scaleY;
        double left = double.IsFinite(Left) ? Left : workLeft;
        double top = double.IsFinite(Top) ? Top : workTop;
        Left = Math.Clamp(left, workLeft, Math.Max(workLeft, workRight - width));
        Top = Math.Clamp(top, workTop, Math.Max(workTop, workBottom - height));
    }

    private (double X, double Y) GetMonitorScale(IntPtr monitor, IntPtr hwnd)
    {
        try
        {
            if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
                return (dpiX / 96d, dpiY / 96d);
        }
        catch (DllNotFoundException) { /* best-effort: optional native DPI API is unavailable. */ }
        catch (EntryPointNotFoundException) { /* best-effort: optional native DPI API is unavailable. */ }

        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi > 0)
            {
                double scale = dpi / 96d;
                return (scale, scale);
            }
        }
        catch (EntryPointNotFoundException) { /* best-effort: optional native DPI API is unavailable. */ }

        var fallback = Media.VisualTreeHelper.GetDpi(this);
        double fallbackX = fallback.DpiScaleX > 0 ? fallback.DpiScaleX : 1;
        double fallbackY = fallback.DpiScaleY > 0 ? fallback.DpiScaleY : 1;
        return (fallbackX, fallbackY);
    }

    private static bool AreClose(double left, double right)
        => Math.Abs(left - right) < 0.01;
}

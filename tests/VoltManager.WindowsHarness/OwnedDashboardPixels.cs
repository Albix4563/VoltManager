using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using VoltManager.Features.Gaming.GameDetection;
using VoltManager.Host;
using VoltManager.Shell;
using VoltManager.WebView;
using VisualTreeHelper = System.Windows.Media.VisualTreeHelper;

namespace VoltManager.WindowsHarness;

internal sealed partial class TrayLifecycleSmoke
{
    private sealed class DesktopNotVerified(string message) : Exception(message);
    private static bool IsHostedDesktop => OperatingSystem.IsWindows() && Environment.UserInteractive &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted";

    private static unsafe bool IsDefaultInputDesktop()
    {
        // OpenInputDesktop alone can succeed in a disconnected session. Require our own WTS session to be active too.
        if (!WTSQuerySessionInformationW(0, -1, 8 /* WTSConnectState */, out nint state, out int size)) return false;
        try { if (state == 0 || size < sizeof(int) || Marshal.ReadInt32(state) != 0 /* WTSActive */) return false; }
        finally { WTSFreeMemory(state); }
        nint desktop = OpenInputDesktop(0, false, 1 /* DESKTOP_READOBJECTS */);
        if (desktop == 0) return false;
        try
        {
            char* name = stackalloc char[32];
            return GetUserObjectInformationW(desktop, 2 /* UOI_NAME */, (nint)name, 64, out uint bytes) &&
                bytes is >= 14 and <= 16 && new ReadOnlySpan<char>(name, 7).Equals("Default", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(desktop); }
    }

    private static string? ReadClientPixels(MainWindow window, out DashboardClientPattern? sample, bool eligibilityOnly = false, nint plain = 0)
    {
        sample = null;
        // Never capture a personal/self-hosted desktop or read outside our own isolated WPF dashboard's client.
        if (!IsHostedDesktop || !ValidationEnvironmentIsolated()) throw new DesktopNotVerified("No eligible isolated hosted desktop.");
        if (WebViewSoftwareRendererFallback.IsRequested) throw new DesktopNotVerified("Runtime requested SwiftShader; cannot verify default renderer arguments.");
        if (!IsDefaultInputDesktop()) return "inactive, locked or inaccessible input desktop";
        nint hwnd = OwnedHandle(window);
        var origin = new NativePoint();
        if (!window.IsVisible || !IsWindowVisible(hwnd) || IsIconic(hwnd) || Cloaked(hwnd) != false ||
            !GetClientRect(hwnd, out var client) || !ClientToScreen(hwnd, ref origin))
            return "owner has no visible client";
        int width = client.Right, height = client.Bottom;
        var dpi = VisualTreeHelper.GetDpi(window);
        int X(double dips) => (int)Math.Round(dips * dpi.DpiScaleX);
        int Y(double dips) => (int)Math.Round(dips * dpi.DpiScaleY);
        if (width < X(540) || height < Y(275)) return "client too small for two independent landmarks";
        var layout = DashboardPixelLayout.For(width / dpi.DpiScaleX);
        Rectangle ToScreen(DashboardPixelRect r) => Rectangle.FromLTRB(origin.X + X(r.X), origin.Y + Y(r.Y),
            origin.X + X(r.X + r.Width), origin.Y + Y(r.Y + r.Height));
        var left = ToScreen(layout.Nav);
        var body = ToScreen(layout.Title);
        var clientArea = new Rectangle(origin.X, origin.Y, width, height);
        if (!clientArea.Contains(left) || !clientArea.Contains(body)) return "landmarks outside the owned client";
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, 2), ref monitor)) return "monitor unavailable";
        var screen = Rectangle.FromLTRB(monitor.Monitor.Left, monitor.Monitor.Top, monitor.Monitor.Right, monitor.Monitor.Bottom);
        if (!screen.Contains(left) || !screen.Contains(body)) return "client landmarks off screen";
        if (plain != 0)
        {
            // Even a behind/transparent fixture must be entirely on-screen and outside both measured rectangles.
            if (!GetWindowRect(plain, out var r)) throw new DesktopNotVerified("No independent WPF window bounds.");
            var area = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            if (area.IsEmpty || !screen.Contains(area) || area.IntersectsWith(left) || area.IntersectsWith(body))
                throw new DesktopNotVerified("Independent WPF window off-screen or intersecting a dashboard landmark.");
        }

        bool Unobstructed()
        {
            // Look at z-order and rectangles, not titles, processes or desktop content. Treat any potentially
            // intersecting visible top-level window as ineligible.
            int count = 0;
            for (nint above = GetWindow(hwnd, 3 /* GW_HWNDPREV */); above != 0; above = GetWindow(above, 3))
            {
                if (++count > 1024) return false;
                if (!IsWindowVisible(above) || IsIconic(above)) continue;
                if (!GetWindowRect(above, out var r)) return false;
                var area = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                if ((area.IntersectsWith(left) || area.IntersectsWith(body)) && Cloaked(above) != true) return false;
            }
            return true;
        }

        if (!Unobstructed()) return "covered client landmarks";
        if (eligibilityOnly) return null; // Diagnose a wait failure without copying any pixels.
        try
        {
            // CopyFromScreen uses a screen-DC BitBlt (not a window DC or WebView bitmap). Only the two
            // interior rectangles enter memory. No cursor capture, cursor movement, files or encoded images.
            int barBand = Y(layout.Nav.Y + layout.Nav.Height) - Y(layout.Nav.Y + layout.Nav.Height - DashboardPixelLayout.BarBandDip);
            var result = new DashboardClientPattern(ReadPatch(left, barBand), ReadPatch(body), layout)
                { GdiRegistration = (width, height, dpi.DpiScaleX, dpi.DpiScaleY) };
            var after = new NativePoint();
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || Cloaked(hwnd) != false || !ClientToScreen(hwnd, ref after) ||
                origin.X != after.X || origin.Y != after.Y || !GetClientRect(hwnd, out var end) ||
                end.Right != width || end.Bottom != height || !IsDefaultInputDesktop() || !Unobstructed())
                return "desktop or window changed during capture";
            if (WebViewSoftwareRendererFallback.IsRequested)
                throw new DesktopNotVerified("Runtime requested SwiftShader; cannot verify default renderer arguments.");
            sample = result;
            return null;
        }
        catch (System.ComponentModel.Win32Exception) { return "screen copy unavailable"; }
        catch (ExternalException) { return "screen copy unavailable"; }
    }

    private static bool ValidationEnvironmentIsolated() => ValidationEnvironment.IsActive &&
        ValidationEnvironment.SuppressPowerChanges &&
        ValidationEnvironment.RendererVariant == WebViewRendererVariant.HardwareDefault;

    private static DashboardPixelPattern ReadPatch(Rectangle rectangle, int barBand = 0)
    {
        using var bitmap = new Bitmap(rectangle.Width, rectangle.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(rectangle.Location, System.Drawing.Point.Empty, rectangle.Size, CopyPixelOperation.SourceCopy);
        var bits = bitmap.LockBits(new Rectangle(0, 0, rectangle.Width, rectangle.Height), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppRgb);
        try
        {
            if (bits.Stride != rectangle.Width * 4) throw new DesktopNotVerified("Cannot read the composed client pixel layout.");
            // The buffer is newly allocated format32bppRgb; do not retain its pixels beyond scoring.
            unsafe { return DashboardPixelPattern.Read(new ReadOnlySpan<int>((void*)bits.Scan0, rectangle.Width * rectangle.Height),
                rectangle.Width, rectangle.Height, barBand); }
        }
        finally { bitmap.UnlockBits(bits); }
    }

    private static bool? Cloaked(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 ? cloaked != 0 : null;
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int length);
    [LibraryImport("wtsapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSQuerySessionInformationW(nint server, int session, int info, out nint value, out int size);
    [LibraryImport("wtsapi32.dll")] private static partial void WTSFreeMemory(nint value);
    [LibraryImport("user32.dll")] private static partial nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseDesktop(nint desktop);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetUserObjectInformationW(nint value, int index, nint info, uint length, out uint needed);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint hwnd, uint command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint hwnd, out NativeRect rect);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint hwnd, ref NativePoint point);
}

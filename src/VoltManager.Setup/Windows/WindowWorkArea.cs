using System;
using System.Windows;
using Screen = System.Windows.Forms.Screen;
using System.Windows.Interop;
using System.Windows.Threading;

namespace VoltManager.Setup.Windows
{
    internal static class WindowWorkArea
    {
        internal static void Attach(Window window)
        {
            HwndSource? source = null;
            var applyLimits = CapturePreferredSize(window);
            var previous = Rect.Empty;
            bool pending = false, grew = false, centerAtLaunch = true, moving = false;

            void Refresh(bool place, bool growth = false)
            {
                if (moving || source == null || source.IsDisposed || window.WindowState != WindowState.Normal) return;
                var target = source.CompositionTarget;
                if (target == null) return;

                // Both values describe this HWND, not the primary screen. The setup manifest is
                // per-monitor aware; use the live WPF device transform instead of assuming 96 DPI.
                var pixels = Screen.FromHandle(source.Handle).WorkingArea;
                var scale = target.TransformToDevice;
                var area = ToDips(pixels.X, pixels.Y, pixels.Width, pixels.Height, scale.M11, scale.M22);
                if (area.IsEmpty) return; // Keep existing limits until Windows reports a usable area.
                bool changed = area != previous;
                previous = area;
                if (changed) applyLimits(area.Size);

                if (!place || !window.IsLoaded || !(centerAtLaunch || changed || growth)) return;
                window.UpdateLayout();
                var size = new Size(window.ActualWidth, window.ActualHeight);
                if (size.Width <= 0 || size.Height <= 0) return;
                var point = Place(area, size, new Point(window.Left, window.Top), centerAtLaunch);
                centerAtLaunch = false; // Preserve the user's placement on subsequent moves.
                if (window.Left != point.X) window.Left = point.X;
                if (window.Top != point.Y) window.Top = point.Y;
            }

            void Schedule(bool growth = false)
            {
                grew |= growth;
                if (pending) return;
                pending = true;
                // WM_MOVE and WM_DPICHANGED may arrive together: use the updated source transform.
                window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    bool growthPending = grew;
                    grew = pending = false;
                    Refresh(place: true, growth: growthPending);
                }));
            }

            IntPtr MoveLoop(IntPtr hwnd, int message, IntPtr wp, IntPtr lp, ref bool handled)
            {
                // Don't pull the window out from under the pointer during a native title-bar drag.
                if (message == 0x0231) moving = true; // WM_ENTERSIZEMOVE
                if (message == 0x0232) { moving = false; Schedule(); } // WM_EXITSIZEMOVE
                return IntPtr.Zero; // Leave the native messages unhandled.
            }

            window.SourceInitialized += (_, __) =>
            {
                source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
                source?.AddHook(MoveLoop);
                Refresh(place: false);
            };
            window.Closed += (_, __) => source = null; // HwndSource releases its hooks on disposal.
            window.Loaded += (_, __) => Refresh(place: true);
            window.LocationChanged += (_, __) => Schedule();
            window.DpiChanged += (_, __) => Schedule();
            window.StateChanged += (_, __) => Schedule();
            window.SizeChanged += (_, e) =>
            {
                if (e.NewSize.Width > e.PreviousSize.Width || e.NewSize.Height > e.PreviousSize.Height)
                    Schedule(growth: true); // e.g. expanding the updater's log near the taskbar.
            };
        }

        internal static Action<Size> CapturePreferredSize(Window window)
        {
            // WPF writes native resizes back to Width/Height. Restore each fixed XAML dimension
            // on a larger monitor; leave SizeToContent axes (NaN at construction) under WPF control.
            double width = window.Width, height = window.Height;
            double minWidth = window.MinWidth, minHeight = window.MinHeight;
            return limit =>
            {
                window.MinWidth = Math.Min(minWidth, limit.Width);
                window.MinHeight = Math.Min(minHeight, limit.Height);
                window.MaxWidth = limit.Width;
                window.MaxHeight = limit.Height;
                if (!double.IsNaN(width)) window.Width = Math.Min(width, limit.Width);
                if (!double.IsNaN(height)) window.Height = Math.Min(height, limit.Height);
            };
        }

        internal static Rect ToDips(int x, int y, int width, int height, double scaleX, double scaleY)
        {
            if (width <= 0 || height <= 0 || !(scaleX > 0) || !(scaleY > 0) ||
                double.IsInfinity(scaleX) || double.IsInfinity(scaleY)) return Rect.Empty;
            double w = Math.Floor(width / scaleX), h = Math.Floor(height / scaleY);
            return w >= 1 && h >= 1 ? new Rect(x / scaleX, y / scaleY, w, h) : Rect.Empty;
        }

        internal static Point Place(Rect area, Size windowSize, Point position, bool center)
        {
            double Fit(double start, double available, double length, double current)
            {
                double slack = Math.Max(0, available - length);
                return center || double.IsNaN(current) ? start + slack / 2 :
                    Math.Max(start, Math.Min(current, start + slack));
            }
            return new Point(Fit(area.Left, area.Width, windowSize.Width, position.X),
                Fit(area.Top, area.Height, windowSize.Height, position.Y));
        }
    }
}

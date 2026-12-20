using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Services;

namespace VoltManager.WindowsHarness;

internal sealed partial class TrayLifecycleSmoke
{
    private static bool IsBoundaryScenario(string s) => s is "diag-boundary-reopen" or "diag-boundary-calibration";
    private BoundaryEvidence? _boundary;

    private sealed class BoundaryEvidence(string scenario)
    {
        internal TrayLayoutTrial Profiles { get; } = new(false); // Fresh-folder checks only; NO layout hook.
        internal ulong? ReadyNavigation { get; set; }
        internal bool LatchedMismatch => Trigger is "latched-zero" or "mixed-mismatch";
        internal bool Calibrated => Trigger == "startup-reference" && GuardsVerified && CaptureState == "completed" &&
            Before == "match" && After == "match" && Preview == "match";
        public string Role => scenario == "diag-boundary-calibration" ? "calibration" : "reopen";
        public bool FreshProfile => Profiles.FreshProfile;
        public bool StartupProfileVerified => Profiles.StartupProfileVerified;
        public bool ReplacementProfileVerified => Profiles.ReplacementProfileVerified;
        public string Trigger { get; set; } = "not-reached";
        public string Before { get; set; } = "not-sampled";
        public string Preview { get; set; } = "not-sampled";
        public string After { get; set; } = "not-sampled";
        public int CaptureAttempts { get; set; }
        public string CaptureState { get; set; } = "not-attempted";
        public string NativeCompletion { get; set; } = "not-started";
        public string? RuntimeVersion { get; set; }
        public BoundaryGeometry? Geometry { get; set; }
        public bool GuardsVerified { get; set; }
        public int? EncodedBytes { get; set; }
        public int? PreviewSidebarCells { get; set; }
        public int? PreviewContentCells { get; set; }
        internal bool ReadRuntime(CoreWebView2 core)
        {
            // Only a numeric version survives; never store the raw environment or channel description.
            string version = core.Environment.BrowserVersionString.Split(' ', 2)[0];
            if (!Version.TryParse(version, out var v) || v.Revision < 0 || v.ToString(4) != version) return false;
            RuntimeVersion = version;
            return true;
        }
        internal void Invalidate()
        {
            GuardsVerified = false; CaptureState = "stale";
            if (CaptureAttempts > 0) Preview = "unavailable";
        }
    }

    private static ulong? BoundaryNavigation(MainWindow owner, CoreWebView2 core)
    {
#if VOLTMANAGER_VALIDATION_HOOKS
        return owner.ValidationOverviewNavigation(core);
#else
        return null;
#endif
    }

    private static readonly string BoundarySource = new DashboardRouteSession().DocumentUri(
        typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
    private static bool BoundaryExactSource(CoreWebView2 core) => core.Source == BoundarySource;

    private static BoundaryGeometry? ReadBoundaryGeometry(MainWindow owner, WebView2 view, nint hwnd)
    {
        // Read an existing HWND and its client; do not EnsureHandle, arrange, focus or resize anything.
        var dpi = VisualTreeHelper.GetDpi(view);
        var parentDpi = VisualTreeHelper.GetDpi(owner);
        nint host = view.Handle;
        var a = new NativePoint(); var b = new NativePoint();
        if (new WindowInteropHelper(owner).Handle != hwnd || host == 0 || !IsChild(hwnd, host) || !IsWindowVisible(host) ||
            PresentationSource.FromVisual(view) is not HwndSource source || source.Handle != hwnd ||
            !ReferenceEquals(source.RootVisual, owner) || !view.IsLoaded || !view.IsVisible || view.ZoomFactor != 1 ||
            dpi.DpiScaleX != parentDpi.DpiScaleX || dpi.DpiScaleY != parentDpi.DpiScaleY ||
            !GetClientRect(hwnd, out var client) || !GetClientRect(host, out var viewport) ||
            !ClientToScreen(hwnd, ref a) || !ClientToScreen(host, ref b)) return null;
        var p = view.PointToScreen(new Point(0, 0));
        var size = view.RenderSize;
        var x = view.PointToScreen(new Point(size.Width, 0));
        var y = view.PointToScreen(new Point(0, size.Height));
        if (Math.Round(p.X) != b.X || Math.Round(p.Y) != b.Y ||
            Math.Round(x.X) != b.X + viewport.Right || Math.Round(x.Y) != b.Y ||
            Math.Round(y.X) != b.X || Math.Round(y.Y) != b.Y + viewport.Bottom ||
            Math.Round(size.Width * dpi.DpiScaleX) != viewport.Right || Math.Round(size.Height * dpi.DpiScaleY) != viewport.Bottom ||
            Math.Round(dpi.PixelsPerInchX) != dpi.PixelsPerInchX || Math.Round(dpi.PixelsPerInchY) != dpi.PixelsPerInchY) return null;
        return new(client.Right, client.Bottom, b.X-a.X, b.Y-a.Y, viewport.Right, viewport.Bottom,
            (int)dpi.PixelsPerInchX, (int)dpi.PixelsPerInchY, 1000);
    }

    private async Task ObserveBoundaryAsync(MainWindow owner, WebView2 view, CoreWebView2 core, nint hwnd,
        ulong? navigation, DashboardClientPattern reference, Action ownership)
    {
        var e = _boundary!;
        bool watching = false, sourceChanged = false;
        void SourceChanged(object? _, CoreWebView2SourceChangedEventArgs __) => sourceChanged = true;
        bool Current()
        {
            ownership();
            return !sourceChanged && IsHostedDesktop && ValidationEnvironmentIsolated() && !WebViewSoftwareRendererFallback.IsRequested &&
                owner.Dispatcher.CheckAccess() && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA &&
                OwnedHandle(owner) == hwnd && ReferenceEquals(owner.WebView, view) && ReferenceEquals(view.CoreWebView2, core) &&
                ReferenceEquals(Window.GetWindow(view), owner) && owner.RootGrid.Children.Contains(view) && owner.IsVisible &&
                IsWindowVisible(hwnd) && !owner.DashboardStatusPanel.IsVisible && !owner.DashboardTrayWait.IsVisible &&
                !owner.Dispatcher.HasShutdownStarted && BoundaryRules.SameDocument(navigation, BoundaryNavigation(owner, core)) &&
                BoundaryExactSource(core) && !Application.Current.Windows.Cast<Window>().Any(w => w != owner && w.IsVisible);
        }
        bool Registered(DashboardClientPattern p, BoundaryGeometry g) => p.GdiRegistration is { } r &&
            r.Width == g.ClientWidth && r.Height == g.ClientHeight && r.ScaleX == g.DpiX / 96d && r.ScaleY == g.DpiY / 96d &&
            p.Layout == reference.Layout;
        string Screen(BoundaryGeometry g) => ReadClientPixels(owner, out var p) == null && p != null && Registered(p, g)
            ? BoundaryRules.Classify(p, reference) : "unavailable";
        try
        {
            if (!Current() || !VerifyLayoutProfile(e.Profiles, e.Role == "calibration", core))
            { e.CaptureState = "ineligible"; return; }
            if (!e.ReadRuntime(core)) { e.CaptureState = "ineligible"; return; }
            var g = ReadBoundaryGeometry(owner, view, hwnd);
            if (g == null || !Registered(reference, g) || !g.TryMap(reference.Layout, out var nav, out var title, out int rail))
            { e.CaptureState = "ineligible"; return; }
            e.Geometry = g;
            // Post-latch only. In addition to generation checks, reject even a same-document source change and back.
            core.SourceChanged += SourceChanged;
            watching = true;
            bool Same() => Current() && ReadBoundaryGeometry(owner, view, hwnd) == g;
            if (!Same()) { e.Invalidate(); return; }
            e.Before = Screen(g);
            if (!Same()) { e.Invalidate(); return; }
            if (e.Before != (e.Role == "reopen" ? "zero" : "match"))
            {
                e.GuardsVerified = e.Before != "unavailable"; // A late match is a clean observation, not permission to request a preview.
                return;
            }

            ++e.CaptureAttempts;
            e.Preview = "unavailable";
            var result = await BoundaryRules.AcquireAsync(s => core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, s),
                TimeSpan.FromSeconds(3));
            using var png = result.Image;
            e.CaptureState = result.State;
            e.NativeCompletion = result.NativeCompletion;
            if (!Same()) { e.Invalidate(); return; }
            if (result.State == "timeout" || result.NativeCompletion == "not-started") return; // Cannot order a post-native screen sample while the writer might still be running.
            e.After = Screen(g); // BEFORE decoding: observe any change attributable in time to the one native call.
            if (!Same()) { e.Invalidate(); return; }
            if (png == null) return;
            if (e.After == "unavailable") { e.CaptureState = "ineligible"; return; }
            e.EncodedBytes = checked((int)png.Length);
            var pattern = DecodeBoundary(png, g, reference.Layout, nav, title, rail);
            if (pattern == null) { e.CaptureState = "invalid-image"; return; }
            if (!Same()) { e.Invalidate(); return; }
            e.Preview = BoundaryRules.Classify(pattern, reference);
            e.PreviewSidebarCells = pattern.Sidebar.Count; e.PreviewContentCells = pattern.Content.Count;
            e.GuardsVerified = true;
        }
        catch (Exception) { e.Invalidate(); } // Neither stale bytes nor an SDK error can supply positive evidence.
        finally
        {
            if (watching)
            {
                try { core.SourceChanged -= SourceChanged; }
                catch (Exception) { e.Invalidate(); }
            }
        }
    }

    private static DashboardClientPattern? DecodeBoundary(PreviewBuffer png, BoundaryGeometry g, DashboardPixelLayout layout,
        DashboardPixelRect nav, DashboardPixelRect title, int rail)
    {
        if (!BoundaryRules.ValidPng(png.Encoded, g.ViewWidth, g.ViewHeight)) return null;
        try
        {
            png.Position = 0;
            var decoder = new PngBitmapDecoder(png, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
            if (decoder.Frames.Count != 1) return null;
            var frame = decoder.Frames[0];
            if (frame.PixelWidth != g.ViewWidth || frame.PixelHeight != g.ViewHeight) return null;
            var source = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            DashboardPixelPattern? Patch(DashboardPixelRect r, int column = 0)
            {
                // Only these two bounded patches are converted/scored. Transparent RGB cannot count as ink OR as a blank.
                var data = new int[checked(r.Width * r.Height)];
                source.CopyPixels(new Int32Rect(r.X, r.Y, r.Width, r.Height), data, checked(r.Width*4), 0);
                return BoundaryRules.ReadOpaque(data, r.Width, r.Height, column);
            }
            var left = Patch(nav, rail); var right = Patch(title);
            return left == null || right == null ? null : new(left, right, layout);
        }
        catch (Exception) { return null; } // A decoder failure is not a landmark mismatch.
    }
}

using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using H.NotifyIcon;
using Microsoft.Web.WebView2.Core;
using VoltManager.Services;

namespace VoltManager.WindowsHarness;

internal sealed partial class TrayLifecycleSmoke
{
    private sealed class VisualMismatch(string message) : Exception(message);

    private sealed class ScreenEvidence
    {
        public int EligibleSamples { get; set; }
        public int SidebarCells { get; set; }
        public int ContentCells { get; set; }
        public int ConsecutiveMatches { get; set; }
        public bool Stable { get; set; }
    }

    private sealed class VisualEvidence
    {
        public string Stage { get; set; } = "isolated first launch";
        public string Entry => "One WPF TrayLeftMouseUp on the XAML-bound icon; not an Explorer or physical click.";
        public string Capture => "OS screen pixels from the selected navigation rows and page heading in the owned client; no images retained.";
        public bool SyntheticControlsPassed { get; set; }
        public int TrayEventsSent { get; set; }
        public int NativeOpenRequests { get; set; }
        public int NativeAttachments { get; set; }
        public int NativeReadyEvents { get; set; }
        public string? RequestedRoute { get; set; }
        public bool OwnerVisibleAtAttachment { get; set; }
        public string? ReadyRoute { get; set; }
        public bool LifecycleOrdered { get; set; }
        public ScreenEvidence Startup { get; } = new();
        public ScreenEvidence Reopened { get; } = new();
        public ScreenEvidence Hardware { get; } = new();
        public ScreenEvidence Returned { get; } = new();
    }

    private VisualEvidence? _visual;

    private static async Task<DashboardClientPattern> StablePixelsAsync(MainWindow window, ScreenEvidence evidence,
        Func<DashboardClientPattern, bool> expected, string stage, Action? checkOwner = null, bool firstLaunch = false)
    {
        var clock = Stopwatch.StartNew();
        TimeSpan? steady = null;
        DashboardClientPattern? previous = null;
        string? unavailable = null;
        // Passive samples only: never re-show, resize, focus, demand rendering, or run WebView script here.
        while (clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            checkOwner?.Invoke();
            unavailable = ReadClientPixels(window, out var current);
            if (current != null)
            {
                evidence.EligibleSamples++;
                evidence.SidebarCells = current.Sidebar.Count;
                evidence.ContentCells = current.Content.Count;
            }
            if (current != null && expected(current))
            {
                if (previous == null || !current.Matches(previous))
                {
                    steady = clock.Elapsed;
                    evidence.ConsecutiveMatches = 0;
                }
                evidence.ConsecutiveMatches++;
                previous = current;
                if (evidence.ConsecutiveMatches >= 4 && clock.Elapsed - steady >= TimeSpan.FromMilliseconds(900))
                {
                    evidence.Stable = true;
                    return current;
                }
            }
            else { steady = null; previous = null; evidence.ConsecutiveMatches = 0; }
            await Task.Delay(250);
        }
        if (unavailable != null || evidence.EligibleSamples < 4)
            throw new DesktopNotVerified(stage + ": no stable unobstructed hosted desktop: " + (unavailable ?? "insufficient samples"));
        if (firstLaunch) throw new DesktopNotVerified("Could not establish the first-launch Overview screen reference.");
        throw new VisualMismatch(stage + ": the eligible owned screen did not show both expected route landmarks.");
    }

    private static async Task<DashboardRouteLandmarks> RouteLandmarksAsync(CoreWebView2 core, string route)
    {
        using var doc = JsonDocument.Parse(await core.ExecuteScriptAsync(
            $"__voltTrayEvidence.landmarks({JsonSerializer.Serialize(route)})").WaitAsync(Timeout));
        var r = doc.RootElement;
        Require(r.ValueKind == JsonValueKind.Object, "No scoped, hit-tested layout reference for " + route);
        return new(r.GetProperty("rowTop").GetDouble(), r.GetProperty("rowBottom").GetDouble(),
            r.GetProperty("titleLeft").GetDouble(), r.GetProperty("titleRight").GetDouble());
    }

    private async Task ExerciseVisualAsync(App app, MainWindow window, bool withWidget)
    {
        var evidence = _visual = new VisualEvidence { SyntheticControlsPassed = DashboardPixelControls.Pass() };
        Require(evidence.SyntheticControlsPassed, "Visual oracle self-test failed; cannot use screen evidence.");
        await UntilAsync(() => window.IsVisible && window.WebView?.IsVisible == true &&
            DashboardRouteSession.IsDashboardDocument(window.WebView?.CoreWebView2?.Source),
            "first launch reached a visible dashboard in a fresh profile");
        var first = window.WebView!.CoreWebView2!;
        WidgetWindow? widget = null;
        if (withWidget)
        {
            await UntilAsync(() => app.Windows.OfType<WidgetWindow>().SingleOrDefault() is { IsVisible: true } w &&
                w.WebView.CoreWebView2?.Source.StartsWith("https://app.local/widgets.html?", StringComparison.Ordinal) == true, "startup widget");
            widget = app.Windows.OfType<WidgetWindow>().Single();
        }
        var widgetCore = widget?.WebView.CoreWebView2;
        bool WidgetUnchanged() => withWidget
            ? ReferenceEquals(app.Windows.OfType<WidgetWindow>().SingleOrDefault(), widget) && widget!.IsVisible &&
                ReferenceEquals(widget.WebView.CoreWebView2, widgetCore)
            : !app.Windows.OfType<WidgetWindow>().Any();
        Require(WidgetUnchanged(), "Unexpected startup widget configuration.");

        evidence.Stage = "first-launch composed client";
        nint hwnd = OwnedHandle(window);
        var startup = await StablePixelsAsync(window, evidence.Startup, p => p.OverviewSlot, evidence.Stage, firstLaunch: true);
        int before = _dashboardControls;
        evidence.Stage = "close to tray";
        CloseToTray(window);
        await UntilAsync(() => !window.IsVisible && !IsWindowVisible(hwnd) && window.WebView == null,
            "actual WM_CLOSE released the dashboard and hid its HWND");
        await Task.Delay(350);
        Require(window.WebView == null && !IsWindowVisible(hwnd) && WidgetUnchanged(), "Did not remain at a hard tray boundary.");
        var order = new SingleTrayEntry(first);
        string? observerError = null;
        void Observe(string stage, string? route)
        {
            // Never interrupt the app or force Ensure from a callback, even when the evidence is invalid.
            try
            {
                var view = window.WebView;
                var core = view?.CoreWebView2;
                bool nativeVisible = IsWindowVisible(hwnd);
                bool sameOwner = new WindowInteropHelper(window).Handle == hwnd &&
                    (view == null || (window.RootGrid.Children.Contains(view) && ReferenceEquals(Window.GetWindow(view), window)));
                order.Observe(stage, route, sameOwner, window.IsVisible, nativeVisible,
                    view, core, stage == "ready" && DashboardRouteSession.IsDashboardDocument(core?.Source));
                evidence.NativeOpenRequests = order.Requests; evidence.NativeAttachments = order.Attachments; evidence.NativeReadyEvents = order.Readies;
                if (stage == "requested") evidence.RequestedRoute = route;
                if (stage == "attached") evidence.OwnerVisibleAtAttachment = window.IsVisible && nativeVisible;
                if (stage == "ready") evidence.ReadyRoute = route;
            }
            catch (Exception) { observerError ??= "Could not observe the owned tray checkpoint."; }
        }
        void CheckOwner()
        {
            if (observerError != null || order.Error != null) throw new VisualMismatch(observerError ?? order.Error!);
            var view = window.WebView;
            if (OwnedHandle(window) != hwnd || !window.IsVisible || !IsWindowVisible(hwnd) ||
                view?.IsVisible != true || !ReferenceEquals(Window.GetWindow(view), window) || !window.RootGrid.Children.Contains(view) ||
                !order.Owns(view, view.CoreWebView2) || !WidgetUnchanged() || _dashboardControls != before + 1 ||
                window.DashboardStatusPanel.IsVisible || window.DashboardTrayWait.IsVisible)
                throw new VisualMismatch("Lost the original owner, replacement core, ordinary dashboard or widget state.");
        }
        void EligibleOwner()
        {
            CheckOwner();
            if (ReadClientPixels(window, out _, eligibilityOnly: true) is { } reason)
                throw new DesktopNotVerified("No eligible isolated client: " + reason);
        }

        window.TrayPresentationProbe += Observe;
        try
        {
            evidence.Stage = "single routed tray entry and native readiness";
            ++evidence.TrayEventsSent;
            window.TrayIcon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayLeftMouseUpEvent));
            await UntilAsync(() => observerError != null || order.Error != null || order.Complete, "ordered readiness for the single tray entry");
            CheckOwner();
            // The first Overview may correctly be identical to its original image. Verify it passively,
            // then challenge that SAME already-visible owner below; never repair or trigger the initial paint.
            evidence.Stage = "passive reopened Overview";
            var reopened = await StablePixelsAsync(window, evidence.Reopened, p => p.Matches(startup), evidence.Stage, CheckOwner);

            evidence.Stage = "post-passive live Overview reference";
            EligibleOwner();
            var replaced = window.WebView!.CoreWebView2!;
            await AssertClosedCoreAsync(first);
            await InstallProbeAsync(replaced, "index.html");
            Require(await replaced.ExecuteScriptAsync("__voltTrayEvidence.firstHit('overview')").WaitAsync(Timeout) == "true",
                "The passively observed Overview was not live and accessible.");
            Require((await EvaluateAsync(replaced, "__voltTrayEvidence.prepare()")).GetString() == "ready", "Scoped navigation probe not eligible.");
            var overview = await RouteLandmarksAsync(replaced, "overview");
            Require(startup.At(overview) && reopened.At(overview), "Overview screen did not contain the registered row and title text.");

            evidence.Stage = "live Hardware screen challenge";
            EligibleOwner();
            await ClickRouteAsync(replaced, "monitoring/hardware"); // Existing target-only trusted input; no OS cursor or second Show.
            var target = await RouteLandmarksAsync(replaced, "monitoring/hardware");
            var hardware = await StablePixelsAsync(window, evidence.Hardware,
                p => p.HardwareChangeFrom(reopened, target), evidence.Stage, CheckOwner);

            evidence.Stage = "return to original Overview";
            EligibleOwner();
            await ClickRouteAsync(replaced, "overview");
            var back = await RouteLandmarksAsync(replaced, "overview");
            await StablePixelsAsync(window, evidence.Returned,
                p => p.At(back) && p.Matches(startup) && p.Matches(reopened) && hardware.HardwareChangeFrom(p, target), evidence.Stage, CheckOwner);
            EligibleOwner();
            evidence.LifecycleOrdered = order.Complete;
        }
        finally { window.TrayPresentationProbe -= Observe; }
        evidence.Stage = "completed";
        _passed.Add("single tray entry: passive composed Overview; same live host changed its selected row and title to Hardware/Monitoring and back");
    }
}

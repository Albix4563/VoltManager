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
        public int BothZero { get; set; }
        public int? SidebarMin { get; set; }
        public int? SidebarMax { get; set; }
        public int? ContentMin { get; set; }
        public int? ContentMax { get; set; }
        public string Verdict { get; set; } = "not-reached";
        public int ConsecutiveMatches { get; set; }
        public bool Stable { get; set; }
    }

    private sealed class VisualEvidence(string scenario)
    {
        public string Stage { get; set; } = "isolated first launch";
        public string Entry => scenario == "diag-boundary-calibration" ? "Startup only, no tray entry." : "One WPF TrayLeftMouseUp on the XAML-bound icon; not an Explorer or physical click.";
        public string Capture => IsBoundaryScenario(scenario) ? "Owned GDI landmarks; at most one bounded in-memory WebView preview, never retained." : "OS screen pixels from the selected navigation rows and page heading in the owned client; no images retained.";
        public bool SyntheticControlsPassed { get; set; }
        public int TrayEventsSent { get; set; }
        public int NativeOpenRequests { get; set; }
        public int NativeAttachments { get; set; }
        public int NativeReadyEvents { get; set; }
        public string? RequestedRoute { get; set; }
        public bool OwnerVisibleAtAttachment { get; set; }
        public string? ReadyRoute { get; set; }
        public bool LifecycleOrdered { get; set; }
        public IsolationObservation Isolation { get; } = new(scenario);
        public ScreenEvidence Startup { get; } = new();
        public ScreenEvidence Reopened { get; } = new();
        public ScreenEvidence Hardware { get; } = new();
        public ScreenEvidence Returned { get; } = new();

        internal void Finish(bool notVerified)
        {
            foreach (var sample in new[] { Startup, Reopened, Hardware, Returned })
                if (sample.Verdict == "sampling") sample.Verdict = notVerified ? "not-verified" : "interrupted";
            Isolation.Finish(notVerified);
        }
    }

    private VisualEvidence? _visual;

    private static async Task<DashboardClientPattern> StablePixelsAsync(MainWindow window, ScreenEvidence evidence,
        Func<DashboardClientPattern, bool> expected, string stage, Action? checkOwner = null, bool firstLaunch = false, nint plain = 0,
        Action<DashboardClientPattern?>? observeSample = null)
    {
        evidence.Verdict = "sampling";
        var clock = Stopwatch.StartNew();
        TimeSpan? steady = null;
        DashboardClientPattern? previous = null;
        string? unavailable = null;
        // Passive samples only: never re-show, resize, focus, demand rendering, or run WebView script here.
        while (clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            checkOwner?.Invoke();
            unavailable = ReadClientPixels(window, out var current, plain: plain);
            observeSample?.Invoke(current);
            if (current != null)
            {
                evidence.EligibleSamples++;
                evidence.SidebarCells = current.Sidebar.Count;
                evidence.ContentCells = current.Content.Count;
                if (evidence.SidebarCells == 0 && evidence.ContentCells == 0) evidence.BothZero++;
                evidence.SidebarMin = Math.Min(evidence.SidebarMin ?? evidence.SidebarCells, evidence.SidebarCells);
                evidence.SidebarMax = Math.Max(evidence.SidebarMax ?? evidence.SidebarCells, evidence.SidebarCells);
                evidence.ContentMin = Math.Min(evidence.ContentMin ?? evidence.ContentCells, evidence.ContentCells);
                evidence.ContentMax = Math.Max(evidence.ContentMax ?? evidence.ContentCells, evidence.ContentCells);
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
                    evidence.Stable = true; evidence.Verdict = "match";
                    return current;
                }
            }
            else { steady = null; previous = null; evidence.ConsecutiveMatches = 0; }
            await Task.Delay(250);
        }
        evidence.Verdict = "not-verified";
        if (unavailable != null || evidence.EligibleSamples < 4)
            throw new DesktopNotVerified(stage + ": no stable unobstructed hosted desktop: " + (unavailable ?? "insufficient samples"));
        if (firstLaunch) throw new DesktopNotVerified("Could not establish the first-launch Overview screen reference.");
        evidence.Verdict = "eligible-mismatch";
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

    // Keep the SDK getter (and its delegate) entirely outside the five stock test paths.
    private static bool VerifyLayoutProfile(TrayLayoutTrial trial, bool startup, CoreWebView2 core) =>
        trial.VerifyRuntimeProfile(startup, () => core.Environment.UserDataFolder);

    private async Task ExerciseVisualAsync(App app, MainWindow window, string scenario)
    {
        bool withWidget = scenario == "visual-widget";
        var evidence = _visual = new VisualEvidence(scenario) { SyntheticControlsPassed = DashboardPixelControls.Pass() };
        using var isolation = evidence.Isolation;
        Require(evidence.SyntheticControlsPassed, "Visual oracle self-test failed; cannot use screen evidence.");
        await UntilAsync(() => window.IsVisible && window.WebView?.IsVisible == true &&
            DashboardRouteSession.IsDashboardDocument(window.WebView?.CoreWebView2?.Source),
            "first launch reached a visible dashboard in a fresh profile");
        var first = window.WebView!.CoreWebView2!;
        if (_layout is { } trial && !VerifyLayoutProfile(trial, true, first))
            throw new DesktopNotVerified(trial.Scope);
        var boundary = _boundary;
        if (boundary != null && !VerifyLayoutProfile(boundary.Profiles, true, first))
            throw new DesktopNotVerified("Startup runtime profile unverified.");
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
        if (scenario is "visual-empty" or "visual-widget")
        {
            evidence.Stage = "resident close and single mapped entry";
            await ResidentCycleAsync(app, window, "overview", "mapped", WidgetUnchanged, visualChallenge: async checkOwner =>
            {
                void EligibleOwner()
                {
                    checkOwner();
                    if (ReadClientPixels(window, out _, eligibilityOnly: true) is { } why)
                        throw new DesktopNotVerified("No eligible resident client: " + why);
                }
                void Registered(DashboardClientPattern? p)
                {
                    if (p != null && (p.GdiRegistration != startup.GdiRegistration || p.Layout != startup.Layout))
                        throw new DesktopNotVerified("The desktop landmark registration changed.");
                }
                evidence.Stage = "passive reopened resident Overview";
                var reopened = await StablePixelsAsync(window, evidence.Reopened, p => p.Matches(startup),
                    evidence.Stage, checkOwner, observeSample: Registered);
                await ExerciseLiveLandmarksAsync(window, evidence, null, startup, reopened, EligibleOwner, checkOwner, 0, Registered);
            });
            evidence.Stage = "completed";
            evidence.LifecycleOrdered = true;
            _passed.Add("single mapped warm entry: original document, passive Overview, real Hardware/Overview pointer and pixels, fresh metrics");
            return;
        }
        // Historical diagnostics below compare replacement surfaces. They are never a resident release gate.
        if (boundary != null)
        {
            void CheckStartup()
            {
                if (_dashboardControls != 1 || !WidgetUnchanged() || !ReferenceEquals(window.WebView?.CoreWebView2, first) ||
                    app.Windows.Cast<Window>().Any(w => w.IsVisible && w != window))
                    throw new DesktopNotVerified("No single owned startup dashboard.");
            }
            CheckStartup();
            var startupNavigation = BoundaryNavigation(window, first);
            if (startupNavigation == null || !BoundaryExactSource(first))
                throw new DesktopNotVerified("Startup is not the mounted, loaded fixture Overview.");
            if (boundary.Role == "calibration")
            {
                evidence.Stage = "startup calibration";
                boundary.Trigger = "startup-reference";
                await ObserveBoundaryAsync(window, window.WebView!, first, hwnd, startupNavigation, startup, CheckStartup);
                if (!boundary.Calibrated) throw new DesktopNotVerified("Startup preview did not calibrate both landmarks.");
                evidence.Stage = "completed";
                _passed.Add("Startup-only preview matched the isolated live GDI Overview reference; no tray input.");
                return;
            }
        }
        int before = _dashboardControls;
        evidence.Stage = "close to tray";
        isolation.Prepare(app, window, first);
        isolation.Close();
        CloseToTray(window);
        await UntilAsync(() => !window.IsVisible && !IsWindowVisible(hwnd) && window.WebView == null,
            "actual WM_CLOSE released the dashboard and hid its HWND");
        isolation.Hidden();
        await Task.Delay(350);
        Require(window.WebView == null && !IsWindowVisible(hwnd) && WidgetUnchanged(), "Did not remain at a hard tray boundary.");
        await isolation.BeforeEntryAsync(app, window);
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
                if (stage == "timeout" && window.HasVisibleResourceSurface) _layout?.SawVisibleTimeout();
                evidence.LifecycleOrdered = order.Complete;
                if (stage == "attached")
                {
                    if (_layout != null) _layoutEntryChild ??= view;
                    evidence.OwnerVisibleAtAttachment = window.IsVisible && nativeVisible;
                    isolation.AtTrayAttachment = Geometry.Read(window, view);
                }
                if (stage == "ready")
                {
                    evidence.ReadyRoute = route;
                    if (boundary != null && core != null && order.Owns(view, core))
                        boundary.ReadyNavigation = BoundaryNavigation(window, core);
                    if (_layout != null && core is { } replacement && order.Owns(view, replacement))
                        VerifyLayoutProfile(_layout, false, replacement);
                    isolation.Replacement(core);
                    isolation.AtNativeReady = Geometry.Read(window, view);
                }
            }
            catch (Exception) { observerError ??= "Could not observe the owned tray checkpoint."; }
        }
        void CheckOwner()
        {
            isolation.CheckPlainAndWindows(app, window);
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
            if (ReadClientPixels(window, out _, eligibilityOnly: true, plain: isolation.PlainHandle) is { } reason)
                throw new DesktopNotVerified("No eligible isolated client: " + reason);
        }

        window.TrayPresentationProbe += Observe;
        try
        {
            evidence.Stage = "single routed tray entry and native readiness";
            ++evidence.TrayEventsSent;
            isolation.Entry();
            window.TrayIcon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayLeftMouseUpEvent));
            await UntilAsync(() => observerError != null || order.Error != null || order.Complete || _layout?.Blocked == true,
                "ordered readiness for the single tray entry");
            if (_layout is { Scope: not "eligible" } row) throw new DesktopNotVerified(row.Scope);
            CheckOwner();
            if (boundary != null && !VerifyLayoutProfile(boundary.Profiles, false, window.WebView!.CoreWebView2!))
                throw new DesktopNotVerified("Replacement runtime profile unverified.");
            // The first Overview may correctly be identical to its original image. Verify it passively,
            // then challenge that SAME already-visible owner below; never repair or trigger the initial paint.
            evidence.Stage = "passive reopened Overview";
            DashboardClientPattern reopened;
            try { reopened = await StablePixelsAsync(window, evidence.Reopened, p => p.Matches(startup), evidence.Stage, CheckOwner, plain: isolation.PlainHandle); }
            catch (VisualMismatch) when (boundary != null && evidence.Reopened.Verdict == "eligible-mismatch")
            {
                // Latch the stock red before any supplemental reads; nothing below can convert it to a pass or skip.
                var r = evidence.Reopened;
                bool zero = BoundaryRules.LatchedZero(r.Verdict, r.EligibleSamples, r.BothZero, r.SidebarMax, r.ContentMax);
                boundary.Trigger = zero ? "latched-zero" : "mixed-mismatch";
                if (zero)
                {
                    try
                    {
                        CheckOwner();
                        var liveView = window.WebView!;
                        await ObserveBoundaryAsync(window, liveView, liveView.CoreWebView2!, hwnd,
                            boundary.ReadyNavigation, startup, CheckOwner);
                    }
                    catch (Exception) { boundary.Invalidate(); } // Preserve the original VisualMismatch.
                }
                throw;
            }
            catch (VisualMismatch) when (IsIsolationScenario(scenario) && evidence.Reopened.Verdict == "eligible-mismatch")
            {
                // Initial screen result is already final. No input, repaint, DOM geometry or extra screen sample after it.
                try
                {
                    EligibleOwner();
                    var live = window.WebView!.CoreWebView2!;
                    if (DashboardRouteSession.IsDashboardDocument(live.Source) &&
                        string.Equals(System.IO.Path.TrimEndingDirectorySeparator(live.Environment.UserDataFolder),
                            WebViewDiskCacheMaintenance.UserDataFolder, StringComparison.OrdinalIgnoreCase))
                        isolation.PostMismatchDocument = await live.ExecuteScriptAsync("document.readyState==='complete' && document.visibilityState==='visible'")
                            .WaitAsync(TimeSpan.FromSeconds(1)) == "true" ? "complete-visible" : "not-complete-visible";
                }
                catch (Exception) { isolation.PostMismatchDocument = "unavailable"; }
                throw;
            }
            finally { if (boundary == null) isolation.AfterPassiveVerdict = Geometry.Read(window, window.WebView); }

            if (boundary != null)
            {
                boundary.Trigger = "passive-match";
                CheckOwner();
                if (!boundary.ReadRuntime(window.WebView!.CoreWebView2!) ||
                    !BoundaryRules.SameDocument(boundary.ReadyNavigation, BoundaryNavigation(window, window.WebView.CoreWebView2!)) ||
                    !BoundaryExactSource(window.WebView.CoreWebView2!))
                    throw new DesktopNotVerified("Passive match is not bound to the same loaded fixture document.");
                evidence.Stage = "completed";
                _passed.Add("Ordinary passive reopen matched; no preview or further input.");
                return;
            }

            await ExerciseLiveLandmarksAsync(window, evidence, first, startup, reopened, EligibleOwner, CheckOwner, isolation.PlainHandle);
            evidence.LifecycleOrdered = order.Complete;
        }
        finally { window.TrayPresentationProbe -= Observe; }
        evidence.Stage = "completed";
        _passed.Add("single tray entry: passive composed Overview; same live host changed its selected row and title to Hardware/Monitoring and back");
    }

    private static async Task ExerciseLiveLandmarksAsync(MainWindow window, VisualEvidence evidence, CoreWebView2? retired,
        DashboardClientPattern startup, DashboardClientPattern reopened, Action eligibleOwner, Action checkOwner, nint plain,
        Action<DashboardClientPattern?>? observeSample = null)
    {
        evidence.Stage = "post-passive live Overview reference";
        eligibleOwner();
        var live = window.WebView!.CoreWebView2!;
        if (retired != null) await AssertClosedCoreAsync(retired);
        await InstallProbeAsync(live, "index.html");
        Require(await live.ExecuteScriptAsync("__voltTrayEvidence.firstHit('overview')").WaitAsync(Timeout) == "true",
            "The passively observed Overview was not live and accessible.");
        Require((await EvaluateAsync(live, "__voltTrayEvidence.prepare()")).GetString() == "ready", "Scoped navigation probe not eligible.");
        var overview = await RouteLandmarksAsync(live, "overview");
        Require(startup.At(overview) && reopened.At(overview), "Overview screen did not contain the registered row and title text.");

        evidence.Stage = "live Hardware screen challenge";
        eligibleOwner();
        await ClickRouteAsync(live, "monitoring/hardware"); // Existing target-only trusted input; no OS cursor or second Show.
        var target = await RouteLandmarksAsync(live, "monitoring/hardware");
        var hardware = await StablePixelsAsync(window, evidence.Hardware,
            p => p.HardwareChangeFrom(reopened, target), evidence.Stage, checkOwner, plain: plain, observeSample: observeSample);

        evidence.Stage = "return to original Overview";
        eligibleOwner();
        await ClickRouteAsync(live, "overview");
        var back = await RouteLandmarksAsync(live, "overview");
        await StablePixelsAsync(window, evidence.Returned,
            p => p.At(back) && p.Matches(startup) && p.Matches(reopened) && hardware.HardwareChangeFrom(p, target), evidence.Stage, checkOwner, plain: plain, observeSample: observeSample);
        eligibleOwner();
    }
}

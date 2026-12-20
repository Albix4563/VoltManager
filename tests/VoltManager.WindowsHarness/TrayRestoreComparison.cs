using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using H.NotifyIcon;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Services;

namespace VoltManager.WindowsHarness;

internal sealed partial class TrayLifecycleSmoke
{
    private static bool IsRestoreScenario(string scenario) => scenario is "diag-restore-modern" or "diag-restore-legacy";
    private RestoreEvidence? _restore;

    internal sealed record RestoreGeometry(int ClientWidth, int ClientHeight, int DpiX, int DpiY)
    {
        internal static RestoreGeometry? From(DashboardClientPattern? p) => p?.GdiRegistration is { } g &&
            g.Width > 0 && g.Height > 0 && g.ScaleX > 0 && g.ScaleY > 0
            ? new(g.Width, g.Height, (int)Math.Round(g.ScaleX * 96), (int)Math.Round(g.ScaleY * 96)) : null;
    }

    internal sealed partial class RestoreEvidence
    {
        internal readonly TrayLayoutTrial Profiles = new(false); // UDF identity only; never installs a layout trial.
        public bool FreshProfile => Profiles.FreshProfile;
        public bool StartupProfileVerified => Profiles.StartupProfileVerified;
        public bool ReplacementProfileVerified => Profiles.ReplacementProfileVerified;
        public bool HardClosed => Sequence?.HardClosed == true;
        public bool Disposed => Sequence?.Disposed == true;
        public bool SingleMappedEntry => Sequence?.SingleMappedEntry == true;
        public string SelectedPath => Sequence?.SelectedPath ?? "not-selected";
        public bool OneOwnedReplacement => Sequence?.OneOwnedReplacement == true;
        public bool Ordered => Sequence?.Ordered == true;
        public int? EligibilityMs { get; set; }
        public int? PassiveMs { get; set; }
        public string? RuntimeVersion { get; set; }
        public RestoreGeometry? Geometry { get; set; }

        internal Exception Reject(string outcome, string message)
        {
            Outcome = Started ? outcome : "not-started";
            if (outcome is not ("live-failed" or "partial-mismatch" or "passive-zero")) Eligible = false;
            return outcome == "ineligible" ? new DesktopNotVerified(message) : new VisualMismatch(message);
        }
    }

    private async Task ExerciseRestoreAsync(App app, MainWindow window, RestoreEvidence row)
    {
#if VOLTMANAGER_VALIDATION_HOOKS
        var pixels = _visual = new VisualEvidence("diag-restore-" + row.Arm) { SyntheticControlsPassed = DashboardPixelControls.Pass() };
        Require(pixels.SyntheticControlsPassed, "Visual self-test failed; cannot use screen evidence.");
        bool NoOtherWindow() => app.Windows.OfType<MainWindow>().Count() == 1 && !app.Windows.OfType<WidgetWindow>().Any() &&
            !app.Windows.Cast<Window>().Any(w => w != window && w.IsVisible);
        bool OwnChild(WebView2 child, nint hwnd) =>
            ReferenceEquals(Window.GetWindow(child), window) && window.RootGrid.Children.Contains(child) &&
            PresentationSource.FromVisual(child) is HwndSource source && !source.IsDisposed &&
            source.Handle == hwnd && ReferenceEquals(source.RootVisual, window) &&
            child.Handle is var host && host != 0 && IsChild(hwnd, host); // Read existing HWND; never EnsureHandle.
        bool VisibleChild(WebView2 child, nint hwnd) => window.HasVisibleResourceSurface && IsWindowVisible(hwnd) &&
            child.IsLoaded && child.IsVisible && IsWindowVisible(child.Handle) &&
            !window.DashboardStatusPanel.IsVisible && !window.DashboardTrayWait.IsVisible;
        static string? Runtime(CoreWebView2 core)
        {
            string v = core.Environment.BrowserVersionString.Split(' ', 2)[0];
            return Version.TryParse(v, out var version) && version.Revision >= 0 && version.ToString(4) == v ? v : null;
        }
        await UntilAsync(() => window.IsVisible && window.WebView is { IsVisible: true, CoreWebView2: { } c } &&
            BoundaryExactSource(c) && BoundaryNavigation(window, c).HasValue, "isolated, mounted startup Overview");
        var old = window.WebView!;
        var first = old.CoreWebView2!;
        nint hwnd = OwnedHandle(window);
        ulong? firstNavigation = BoundaryNavigation(window, first);
        if (!VerifyLayoutProfile(row.Profiles, true, first) || (row.RuntimeVersion = Runtime(first)) == null ||
            window.ValidationRestoreLifetime(first) is not { CanBeCanceled: true, IsCancellationRequested: false } oldLifetime)
            throw row.Reject("ineligible", "Unverified startup generation, runtime or isolated runtime profile.");
        void StartupOwner()
        {
            if (!ReferenceEquals(window.WebView, old) || !ReferenceEquals(old.CoreWebView2, first) ||
                _dashboardControls != 1 || OwnedHandle(window) != hwnd || !OwnChild(old, hwnd) || !VisibleChild(old, hwnd) || !NoOtherWindow() ||
                !BoundaryRules.SameDocument(firstNavigation, BoundaryNavigation(window, first)) || !BoundaryExactSource(first))
                throw row.Reject("ineligible", "Startup reference lost its isolated owner or mounted Overview.");
        }
        pixels.Stage = "first-launch composed client";
        var startup = await StablePixelsAsync(window, pixels.Startup, p => p.OverviewSlot, pixels.Stage, StartupOwner, firstLaunch: true);
        row.Geometry = RestoreGeometry.From(startup) ?? throw row.Reject("ineligible", "Unregistered startup screen landmarks.");

        var seq = row.Sequence = new(old, first, row.Arm == "legacy");
        bool challenge = false;
        void Observe(string stage, WebView2? view, CoreWebView2? core)
        {
            // Callbacks must not steer, interrupt or execute code in the WPF app, even on invalid evidence.
            try
            {
                if (stage is "timeout" or "app-error") { row.Interrupt(stage); return; }
                if (stage == "other-route") { if (!challenge) row.Interrupt("wrong-route"); return; }
                bool sameOwner = new WindowInteropHelper(window).Handle == hwnd &&
                    (stage is not ("created" or "wired") || view != null && ReferenceEquals(window.WebView, view) &&
                    ReferenceEquals(Window.GetWindow(view), window) && window.RootGrid.Children.Contains(view));
                seq.Observe(stage, view, core, sameOwner);
            }
            catch (Exception) { row.Interrupt("wrong-owner"); }
        }
        // Optional explanatory counters only. A modern ready, feedback, or attached marker never qualifies an arm.
        void Presentation(string stage, string? route)
        {
            switch (stage)
            {
                case "requested": ++pixels.NativeOpenRequests; pixels.RequestedRoute = route; break;
                case "attached": ++pixels.NativeAttachments; pixels.OwnerVisibleAtAttachment = window.IsVisible && IsWindowVisible(hwnd); break;
                case "ready": ++pixels.NativeReadyEvents; pixels.ReadyRoute = route; break;
                case "timeout": row.Interrupt("timeout"); break;
            }
        }
        void Healthy()
        {
            if ((row.Interruption ?? seq.Error) is { } cause)
            {
                if (cause == "wrong-route") row.CurrentOverview = false;
                throw row.Reject(cause, "Tray restore observation interrupted: " + cause + ".");
            }
            if (OwnedHandle(window) != hwnd || !NoOtherWindow() || _dashboardControls > 2 || window.Dispatcher.HasShutdownStarted)
                throw row.Reject("wrong-owner", "The held owner, replacement count or no-widget scope changed.");
            if (!ValidationEnvironmentIsolated() || WebViewSoftwareRendererFallback.IsRequested)
                throw row.Reject("ineligible", "The default, isolated renderer is no longer available.");
        }
        bool Hidden() => !window.IsVisible && !IsWindowVisible(hwnd) && window.WebView == null &&
            !window.RootGrid.Children.Contains(old) && Window.GetWindow(old) == null && oldLifetime.IsCancellationRequested;
        static int Coarse(Stopwatch clock) => (int)(clock.ElapsedMilliseconds / 100 * 100);

        window.ValidationRestoreTrial(row.Arm == "legacy", Observe);
        window.TrayPresentationProbe += Presentation;
        try
        {
            pixels.Stage = "close to tray";
            CloseToTray(window);
            await UntilAsync(() => { Healthy(); return Hidden(); }, "actual hard close and retired generation");
            seq.Close(Hidden());
            Healthy();
            await Task.Delay(350);
            Healthy();
            if (!Hidden() || !seq.Disposed || _dashboardControls != 1)
                throw row.Reject("ineligible", "The original dashboard did not stay disposed and hidden.");

            pixels.Stage = "single mapped tray entry and common eligibility";
            seq.Start();
            row.Outcome = "ineligible"; // Until the first complete, eligible passive observation.
            var input = Stopwatch.StartNew(); // Immediately before the ONLY input; synchronous WPF work consumes its budget.
            ++pixels.TrayEventsSent;
            window.TrayIcon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayLeftMouseUpEvent));
            WebView2? child = null;
            CoreWebView2? replacement = null;
            ulong? navigation = null;
            bool awaitingDesktop = false;
            while (input.Elapsed < Timeout)
            {
                Healthy();
                child = window.WebView;
                replacement = child?.CoreWebView2;
                if (seq.Ordered && !seq.Owns(child, replacement))
                    throw row.Reject("wrong-owner", "The first bound replacement changed before eligibility.");
                if (child != null && replacement != null && seq.Owns(child, replacement))
                {
                    if (window.ValidationRestoreWrongRoute(replacement))
                        throw row.Reject("wrong-route", "The fresh document committed another initial route.");
                    if (!row.ReplacementProfileVerified && (!VerifyLayoutProfile(row.Profiles, false, replacement) ||
                        Runtime(replacement) != row.RuntimeVersion))
                        throw row.Reject("ineligible", "Replacement runtime or isolated profile does not match startup.");
                    navigation = BoundaryNavigation(window, replacement);
                    if (navigation.HasValue && !BoundaryExactSource(replacement))
                        throw row.Reject("wrong-route", "The mounted replacement is not the exact fixture Overview document.");
                    if (navigation.HasValue && !OwnChild(child, hwnd))
                        throw row.Reject("wrong-owner", "The mounted replacement is not the held owner's native child.");
                    awaitingDesktop = navigation.HasValue && VisibleChild(child, hwnd) && _dashboardControls == 2;
                    if (awaitingDesktop && ReadClientPixels(window, out _, eligibilityOnly: true) == null) break;
                }
                await Task.Delay(20);
            }
            if (input.Elapsed >= Timeout || child == null || replacement == null || !navigation.HasValue)
                throw row.Reject(awaitingDesktop ? "ineligible" : "timeout", "No eligible mounted Overview within 30 seconds of the single tray entry.");

            // This same owner/core/document is pinned from FIRST common eligibility, not from modern ready.
            row.EligibilityMs = Coarse(input);
            var passive = Stopwatch.StartNew();
            row.CurrentOverview = true;
            void Owner()
            {
                Healthy();
                if (_dashboardControls != 2 || !ReferenceEquals(window.WebView, child) || !ReferenceEquals(child.CoreWebView2, replacement) ||
                    !seq.Owns(child, replacement) || !OwnChild(child, hwnd))
                    throw row.Reject("wrong-owner", "Lost the first replacement control, core or original owner.");
                if (!VisibleChild(child, hwnd))
                    throw row.Reject("ineligible", "The held owner or its ordinary dashboard is no longer visible.");
                if (!BoundaryRules.SameDocument(navigation, challenge ? window.ValidationRestoreDocument(replacement) : BoundaryNavigation(window, replacement)) ||
                    (challenge ? !DashboardRouteSession.IsDashboardDocument(replacement.Source) : !BoundaryExactSource(replacement)))
                {
                    row.CurrentOverview = false;
                    throw row.Reject("wrong-route", "The replacement document or its initial route changed.");
                }
            }
            void EligibleOwner()
            {
                Owner();
                if (ReadClientPixels(window, out _, eligibilityOnly: true) != null)
                    throw row.Reject("ineligible", "No eligible unobstructed hosted client.");
            }
            void Registered(DashboardClientPattern? pattern)
            {
                if (pattern == null || RestoreGeometry.From(pattern) != row.Geometry ||
                    pattern.GdiRegistration != startup.GdiRegistration || pattern.Layout != startup.Layout)
                    throw row.Reject("ineligible", "Desktop eligibility or startup landmark registration changed.");
            }
            pixels.Stage = "passive reopened Overview";
            DashboardClientPattern reopened;
            try
            {
                reopened = await StablePixelsAsync(window, pixels.Reopened, p => p.Matches(startup), pixels.Stage, Owner, observeSample: Registered);
            }
            catch (VisualMismatch) when (pixels.Reopened.Verdict == "eligible-mismatch")
            {
                EligibleOwner();
                var r = pixels.Reopened;
                bool zero = BoundaryRules.LatchedZero(r.Verdict, r.EligibleSamples, r.BothZero, r.SidebarMax, r.ContentMax);
                if (!zero && r.EligibleSamples == r.BothZero)
                    throw row.Reject("ineligible", "Insufficient eligible samples to latch both landmarks at zero.");
                row.Eligible = true;
                throw row.Reject(zero ? "passive-zero" : "partial-mismatch",
                    zero ? "Original owner's replacement remained blank at both landmarks." : "Eligible landmarks did not match the first Overview.");
            }
            finally { row.PassiveMs = Coarse(passive); }
            EligibleOwner();
            row.Eligible = true;
            // Deliberate route input is legal only AFTER stable passive Overview; pixels alone might be a stale frame.
            row.Outcome = "live-failed";
            challenge = true;
            await ExerciseLiveLandmarksAsync(window, pixels, first, startup, reopened, EligibleOwner, Owner, 0, Registered);
            EligibleOwner();
            if (!BoundaryRules.SameDocument(navigation, BoundaryNavigation(window, replacement)))
                throw row.Reject("wrong-route", "The challenge did not return to Overview in the original replacement.");
            row.Outcome = "live-match";
            pixels.Stage = "completed";
            _passed.Add("One mapped warm entry, same owned replacement, passive Overview and live Hardware/Overview round trip.");
        }
        finally
        {
            pixels.LifecycleOrdered = row.Ordered;
            window.TrayPresentationProbe -= Presentation;
            window.ValidationRestoreTrial(false, null);
        }
#else
        await Task.CompletedTask;
        throw new DesktopNotVerified("The restore comparison requires an isolated validation build.");
#endif
    }
}

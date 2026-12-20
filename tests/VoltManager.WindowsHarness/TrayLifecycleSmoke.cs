using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Services;

namespace VoltManager.WindowsHarness;

// A fresh runner process hosts the actual App, its WPF windows, packaged web assets and native bridges.
// This is not a fake transport, a second production instance, or a command endpoint in the shipped app.
internal sealed partial class TrayLifecycleSmoke
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly ConditionalWeakTable<WebView2, object> _seen = new();
    private int _dashboardControls;
    private Action<WebView2>? _nextDashboardControl;
    private readonly List<string> _passed = new();
    private readonly List<string> _coldInterruption = new(4);
    private const string PlainIconUri = "pack://application:,,,/Assets/voltmanager.ico";
    private const string OpeningIconUri = "pack://application:,,,/VoltManager;component/Assets/voltmanager-opening.ico";
    private sealed class ReopenInterval(string route, string signal)
    {
        public string Route { get; } = route;
        public string Signal { get; } = signal;
        public double? ShowSignalToNativeDispatchMs { get; set; }
        public double? NativeDispatchToReadyHandshakeMs { get; set; }
        public double? ShowSignalToReadyHandshakeMs { get; set; }
        public string? ReadyRoute { get; set; }
        public double? VisibleHwndToReadyHandshakeMs { get; set; }
        public bool OwnerVisibleAtAttachment { get; set; }
        public double? ShowSignalToObservedVisibleHwndMs { get; set; }
        public double? ShowSignalToFirstHitTestMs { get; set; }
        public double? ShowSignalToRouteFrameAndReadonlyRpcMs { get; set; }
        public bool ObservedTrayFeedbackAtDispatch { get; set; }
        public bool ObservedDistinctOpeningTrayArtwork { get; set; }
        public bool ObservedPlainTrayIconRestored { get; set; }
        public bool ObservedFallback { get; set; }
    }
    private readonly List<ReopenInterval> _intervals = new();
    private static readonly Lazy<string> PageProbe = new(() =>
    {
        using var reader = new StreamReader(typeof(TrayLifecycleSmoke).Assembly.GetManifestResourceStream("TrayReadiness.js")
            ?? throw new InvalidDataException("Tray evidence probe is missing from this harness."));
        return reader.ReadToEnd();
    });
    private static readonly JsonSerializerOptions ReportJson = new() { WriteIndented = true };

    internal static int Run(HarnessOptions options, string[] args)
    {
        var probe = new TrayLifecycleSmoke { _layout = IsLayoutScenario(options.Scenario)
            ? new(options.Scenario == "diag-layout-gated") : null,
            _boundary = IsBoundaryScenario(options.Scenario) ? new(options.Scenario) : null,
            _restore = IsRestoreScenario(options.Scenario) ? new(options.Scenario) : null };
        string? failure = null;
        bool visual = IsVisualScenario(options.Scenario), notVerified = false;
        void RecordFailure(Exception ex)
        {
            if (ex is DesktopNotVerified) { notVerified = true; failure = ex.Message; }
            else if (!visual) failure = ex.ToString(); // Existing route/duplicate/fault reports.
            else failure = ex is VisualMismatch ? ex.Message :
                $"Visual gate did not finish {probe._visual?.Stage ?? "isolated startup"} ({ex.GetType().Name}).";
        }
        int? appExitCode = null;
        Dispatcher? observedDispatcher = null;
        Exception? firstDispatcherException = null;
        void ObserveDispatcher(object _, DispatcherUnhandledExceptionEventArgs e) => firstDispatcherException ??= e.Exception;
        try
        {
            if (visual && (!IsHostedDesktop || !IsDefaultInputDesktop()))
                throw new DesktopNotVerified("Needs an active, unlocked, disposable GitHub-hosted Windows desktop.");
            Require(OperatingSystem.IsWindows() && Environment.UserInteractive &&
                    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
                "Requires the disposable, interactive GitHub-hosted Windows runner; no personal desktop is used.");
            // App reads this process's command line. In particular, never accept --command/--plan/--updated.
            static bool AllowedSwitch(string value) => value is "--mode" or "--scenario" or "--output" or "--supervised" or "--minimized";
            string[] switches = args.Where(s => s.StartsWith("--", StringComparison.Ordinal)).ToArray();
            bool cold = options.Scenario == "cold-empty";
            // Report only recognized switch names, never an argument value or an unknown token.
            string observed = string.Join(", ", switches.Select(s => AllowedSwitch(s) ? s : "<unrecognized>"));
            Require(switches.All(AllowedSwitch) && args.Contains("--supervised", StringComparer.Ordinal) &&
                    (visual || options.Scenario is "cold-empty" or "warm-empty" or "warm-widget") &&
                    args.Contains("--minimized", StringComparer.Ordinal) == cold,
                $"Unexpected app arguments. Expected --supervised {(cold ? "with" : "without")} --minimized; received {args.Length} arguments, switches [{observed}].");
            string runnerTemp = Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? throw new InvalidOperationException("Missing private runner temp.");
            string profile = Path.Combine(runnerTemp, "volt-tray-" + Guid.NewGuid().ToString("N"));
            StartupBenchmarkRunner.PrepareProfile(profile, "fresh");
            Environment.SetEnvironmentVariable(ValidationEnvironment.RootVariable, profile);
            Environment.SetEnvironmentVariable(ValidationEnvironment.RendererVariable, visual ? "hardware" : "swiftshader");
            Environment.SetEnvironmentVariable(ValidationEnvironment.SuppressPowerVariable, "1");
            Require(ValidationEnvironment.IsActive && ValidationEnvironment.ApplicationDataRoot == profile &&
                    ValidationEnvironment.SuppressPowerChanges && ValidationEnvironment.RendererVariant == (visual ? WebViewRendererVariant.HardwareDefault : WebViewRendererVariant.SwiftShader),
                "Not an isolated validation build. Refusing to start.");
            Require(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER")) &&
                    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")),
                "A WebView runtime override would invalidate the isolated profile/renderer.");
            Require(File.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html")) &&
                    !File.Exists(Path.Combine(AppContext.BaseDirectory, "VoltManagerPlanSwitch.exe")), "Expected harness assets without jump-list helper.");
            AppBenchmarkRunner.WriteBenchmarkSettings(profile,
                options with { Scenario = options.Scenario is "warm-widget" or "visual-widget" ? "tray-widget" : "dashboard-active" }, Environment.ProcessPath!);
            var cfg = new SettingsService().Current;
            Require(cfg.CloseToTray && cfg.WelcomeCompleted && cfg.TourCompleted && !cfg.MasterAutomationEnabled && !cfg.AutoUpdates.Enabled &&
                    !cfg.StartWithWindows && !StartupService.NeedsMigration(cfg.AutostartTaskSchemaVersion) && !cfg.KeepAwake.Enabled &&
                    !cfg.AutoShutdown.Enabled && !cfg.GlobalHotkeys.Enabled && !cfg.HeavyAppDetection.Enabled && !cfg.IdlePowerGuard.Enabled &&
                    !cfg.PowerSourcePlan.Enabled && !cfg.AppPowerProfiles.Enabled, "Unsafe or unreadable test profile.");

            // First, but entirely passive: App's own handler still decides how to handle and shut down.
            observedDispatcher = Dispatcher.CurrentDispatcher;
            observedDispatcher.UnhandledException += ObserveDispatcher;
            if (probe._layout != null || probe._boundary != null || probe._restore != null)
            {
                string folder = WebViewDiskCacheMaintenance.UserDataFolder;
                if (!ValidationEnvironmentIsolated() || Directory.Exists(folder))
                    throw new DesktopNotVerified("Expected a fresh isolated default WebView profile.");
                probe._boundary?.Profiles.RecordFreshFolder(folder);
                probe._restore?.Profiles.RecordFreshFolder(folder);
                if (probe._layout != null)
                {
                    probe._layout.RecordFreshFolder(folder);
                    probe.SetLayoutHook(true);
                }
            }
            var app = new App();
            app.InitializeComponent();
            EventManager.RegisterClassHandler(typeof(WebView2), FrameworkElement.LoadedEvent, new RoutedEventHandler(probe.OnWebViewLoaded), handledEventsToo: true);
            bool finished = false;
            app.Startup += (_, _) => app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
            {
                try { await probe.ExerciseAsync(app, options.Scenario); finished = true; }
                catch (Exception ex) { RecordFailure(ex); }
                finally { app.ExitApp(); }
            }));
            appExitCode = app.Run();
            Require(failure is not null || (finished && appExitCode == 0), $"App exited without verified completion (exit {appExitCode}).");
            // The owned profile stays exclusively in RUNNER_TEMP, not in the uploaded diagnostics or user AppData.
        }
        catch (Exception ex) { RecordFailure(ex); }
        finally
        {
            if (probe._layout != null) probe.SetLayoutHook(false);
            if (observedDispatcher != null) observedDispatcher.UnhandledException -= ObserveDispatcher;
        }
        bool rendererFallbackRequested = WebViewSoftwareRendererFallback.IsRequested;
        if (visual && rendererFallbackRequested && probe._boundary?.LatchedMismatch != true)
            RecordFailure(new DesktopNotVerified("Runtime requested SwiftShader; cannot certify the default-arguments path."));
        // A rethrown fatal fault or a secondary shutdown exception must not leak its full text through 'failure'.
        if (firstDispatcherException != null)
            failure = appExitCode is { } code ? $"Unhandled dispatcher exception (app exit {code})." : "Unhandled dispatcher exception.";
        if (probe._layout is { Scope: not "eligible" } trial && firstDispatcherException == null)
            RecordFailure(new DesktopNotVerified(failure == null || failure == trial.Scope ? trial.Scope : trial.Scope + "; " + failure));
        probe._restore?.Finish(appExitCode, firstDispatcherException, rendererFallbackRequested);
        probe._visual?.Finish(notVerified);
        var report = new { scenario = options.Scenario, diagnosticOnly = IsIsolationScenario(options.Scenario) || probe._layout != null || probe._boundary != null || probe._restore != null, layoutProbe = probe._layout, boundaryProbe = probe._boundary, status = failure == null ? "passed" : notVerified && firstDispatcherException == null ? "not_verified" : "failed", failure,
            appExitCode, firstDispatcherException = firstDispatcherException == null ? null : TrayFaultEvidence.From(firstDispatcherException),
            coldInterruption = probe._coldInterruption,
            visualEvidence = probe._visual, rendererFallbackRequested, rendererRequested = !visual ? "swiftshader" : rendererFallbackRequested ? "swiftshader-recovery-requested" : "production-default", hardwareAB = "not_measured", dashboardControlsLoaded = probe._dashboardControls,
            usabilityEndpoint = probe._restore != null ? "Diagnostic only: first eligible mounted replacement Overview pixels, then same-document live round trip only on a stable match." : probe._boundary != null ? "Diagnostic only; no route challenge or release verdict." : visual ? "Passive same-Overview pixels after ordered native readiness, then same-owner Hardware/Overview screen round trip. Each screen endpoint requires at least four matching samples spanning 900ms." :
                "Native owner reveal before attachment; route readiness and first hit-test. Diagnostic: duplicate setup reads, router-handled pointer, read-only RPC and two visible frames. Keyboard tested separately.",
            comparison = probe._restore != null ? "Same-source ordinary versus requestless coordinator; not a historical build." : "Candidate-only observations with no matched baseline or claimed speedup.",
            checks = probe._passed, reopenIntervals = probe._intervals };
        string json = JsonSerializer.Serialize(report, ReportJson);
        if (probe._restore != null)
        {
            var diagnostic = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
            diagnostic["restoreProbe"] = JsonSerializer.SerializeToNode(probe._restore, ReportJson);
            json = diagnostic.ToJsonString(ReportJson);
        }
        File.WriteAllText(Path.Combine(options.OutputDirectory, "tray-lifecycle.json"), json);
        Console.WriteLine(json);
        return failure == null ? 0 : 1;
    }

    private void OnWebViewLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is WebView2 view && Window.GetWindow(view) is MainWindow) CountControl(view);
    }

    private void CountControl(WebView2 view)
    {
        if (_seen.TryGetValue(view, out _)) return;
        _seen.Add(view, new object());
        _dashboardControls++;
        var next = _nextDashboardControl;
        _nextDashboardControl = null;
        next?.Invoke(view);
    }

    private async Task ExerciseAsync(App app, string scenario)
    {
        var window = app.Windows.OfType<MainWindow>().Single();
        // A physically hidden WPF owner need not produce a Loaded event. Count that attachment too.
        void Attached(string phase, string? _) { if (phase == "attached" && window.WebView is { } view) CountControl(view); }
        window.TrayPresentationProbe += Attached;
        try { await ExerciseWindowAsync(app, window, scenario); }
        finally { window.TrayPresentationProbe -= Attached; }
    }

    private async Task ExerciseWindowAsync(App app, MainWindow window, string scenario)
    {
        if (_restore != null)
        {
            await ExerciseRestoreAsync(app, window, _restore);
            return;
        }
        if (IsVisualScenario(scenario))
        {
            try { await ExerciseVisualAsync(app, window, scenario); }
            catch (Exception ex) when (_boundary?.LatchedMismatch != true && ex is (TimeoutException or InvalidDataException or VisualMismatch))
            {
                // Coverage can suppress the app's own route acknowledgement before the pixel wait even starts.
                // Keep a missing desktop distinct from a genuinely blank, eligible window; both still block release.
                if (!IsDefaultInputDesktop())
                    throw new DesktopNotVerified("Visual check lost its active, unlocked input desktop.");
                if (window.IsVisible && ReadClientPixels(window, out _, eligibilityOnly: true) is { } unavailable)
                    throw new DesktopNotVerified("No eligible client at the failed visual check: " + unavailable);
                throw;
            }
            return;
        }
        if (scenario == "cold-empty")
        {
            await ObserveTrayAsync(app, window, null);
            Require(_dashboardControls == 0 && !Directory.Exists(WebViewDiskCacheMaintenance.UserDataFolder),
                "Cold minimized startup constructed a dashboard or WebView profile before a deliberate open.");
            _passed.Add("cold / no widget: no controller, profile or visible window");

            // Interrupt an actual controller attachment before its document is ready. Don't wait for ready then hide.
            bool completedBeforeClose = false;
            bool closingObserved = false;
            void SawClosing(object? _, System.ComponentModel.CancelEventArgs e)
            {
                if (!closingObserved) _coldInterruption.Add("owned-window-closing");
                closingObserved = true;
            }
            var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _nextDashboardControl = view =>
            {
                try
                {
                    _coldInterruption.Add("controller-attached");
                    Require(window.IsVisible && IsWindowVisible(new WindowInteropHelper(window).Handle) &&
                        (view.CoreWebView2 is null || string.IsNullOrEmpty(view.CoreWebView2.Source) || view.CoreWebView2.Source == "about:blank"),
                        "Missed the controller creation race; no evidence for interruption during initialization.");
                    ulong? navigation = null;
                    view.NavigationStarting += (_, e) => { if (e.Uri.StartsWith("https://app.local/index.html", StringComparison.Ordinal)) navigation = e.NavigationId; };
                    view.NavigationCompleted += (_, e) => { if (e.NavigationId == navigation && e.IsSuccess) completedBeforeClose = true; };
                    CloseToTray(window);
                    _coldInterruption.Add("owned-wm-close-posted");
                    interrupted.SetResult();
                }
                catch (Exception ex) { interrupted.SetException(ex); }
            };
            window.Closing += SawClosing;
            try
            {
                AppBenchmarkRunner.SignalShowWindow();
                await interrupted.Task.WaitAsync(Timeout);
                await UntilAsync(() => closingObserved && !window.IsVisible && window.WebView is null, "actual close and detach during owner-visible controller creation");
                _coldInterruption.Add("hidden-and-detached");
            }
            finally { window.Closing -= SawClosing; }
            await ObserveTrayAsync(app, window, null);
            Require(!completedBeforeClose, "The interrupted dashboard finished navigation; initialization race not verified.");
            _passed.Add("close during attachment: stale work did not recreate a hidden dashboard");
            var dashboard = await ReopenAsync(window, "overview");
            await ClickRouteAsync(dashboard, "monitoring");
            CloseToTray(window);
            await UntilAsync(() => !window.IsVisible, "close before scheduler shortcut");
            await ObserveTrayAsync(app, window, null);
            await AssertClosedCoreAsync(dashboard);
            await ReopenAsync(window, "automations/scheduled", signal: "openScheduler");
            Require(!app.Settings.Current.AutoShutdown.Enabled, "Opening the schedule page changed the scheduled action.");
            _passed.Add("private Open Scheduler shortcut took priority over Monitoring without scheduling a power action");
            return;
        }

        var first = await UsableDashboardAsync(window, "overview");
        if (scenario == "warm-empty")
        {
            await CheckWindowFloorAsync(window); // Restore the original geometry before any tray interval.
            await first.ExecuteScriptAsync("window.__voltTaskbarDocument=true; window.__voltLauncherNotices=0; Host.on('launchersChanged',()=>++window.__voltLauncherNotices)");
            WindowState original = window.WindowState;
            window.WindowState = WindowState.Minimized; // Ordinary taskbar minimize is not a close-to-tray request.
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Require(window.IsVisible && ReferenceEquals(View(window)?.CoreWebView2, first), "Taskbar minimize discarded the dashboard.");
            // The same service signal a widget raises after changing its list; no files, settings or scans.
            app.Launchers.NotifyChanged();
            app.Launchers.NotifyChanged();
            window.WindowState = original;
            var restored = await UsableDashboardAsync(window, "overview");
            Require(ReferenceEquals(restored, first) && await restored.ExecuteScriptAsync("window.__voltTaskbarDocument === true") == "true",
                "Taskbar restore created a different document.");
            Require(await restored.ExecuteScriptAsync("window.__voltLauncherNotices") == "1",
                "A hidden dashboard must receive exactly one launcher invalidation when presented again.");
            _passed.Add("ordinary taskbar minimize/restore kept the live dashboard document and coalesced launcher changes");
        }
        WidgetSurface? widget = null;
        if (scenario == "warm-widget")
        {
            await UntilAsync(() => app.Windows.OfType<WidgetWindow>().SingleOrDefault()?.WebView.CoreWebView2?.Source
                .StartsWith("https://app.local/widgets.html?", StringComparison.Ordinal) == true, "real startup widget");
            var liveWidget = app.Windows.OfType<WidgetWindow>().Single();
            widget = new(liveWidget, liveWidget.WebView, liveWidget.WebView.CoreWebView2, Guid.NewGuid().ToString("N"));
            await UntilAsync(async () => await widget.Core.ExecuteScriptAsync("Boolean(document.querySelector('[data-widget-type=usage] #usage-cpu') && window.Host?.available)") == "true", "usage widget mounted");
            await InstallProbeAsync(widget.Core, "widgets.html");
            await widget.Core.ExecuteScriptAsync($"window.__voltTrayDocument='{widget.DocumentToken}'");
        }
        await ClickRouteAsync(first, "monitoring");
        for (int i = 0; i < 2; i++)
        {
            var old = await UsableDashboardAsync(window, "monitoring");
            await old.ExecuteScriptAsync("window.__voltRetiredDocument=true");
            CloseToTray(window);
            await UntilAsync(() => !window.IsVisible, "actual WM_CLOSE sent to main window");
            await ObserveTrayAsync(app, window, widget);
            await AssertClosedCoreAsync(old);
            // Also exercise a later scheduler shortcut superseding an ordinary show already in flight.
            bool lateScheduler = scenario == "warm-empty" && i == 1;
            var current = await ReopenAsync(window, lateScheduler ? "automations/scheduled" : "monitoring/hardware",
                signal: lateScheduler ? "showThenOpenScheduler" : "show");
            Require(!ReferenceEquals(current, old) && await current.ExecuteScriptAsync("typeof window.__voltRetiredDocument === 'undefined'") == "true",
                "Dashboard retained a previous core or document.");
            // Exercise the new router, not just its hash/selected label, then leave it on the remembered page.
            await ClickRouteAsync(current, "overview");
            await ClickRouteAsync(current, "monitoring");
            if (widget != null) Require(widget.IsSameLiveSurface(app) &&
                await widget.Core.ExecuteScriptAsync($"window.__voltTrayDocument === '{widget.DocumentToken}'") == "true", "Reopen replaced the widget or its document.");
            Require(!app.Settings.Current.AutoShutdown.Enabled, "Opening or testing a page unexpectedly scheduled a power action.");
            _passed.Add($"cycle {i + 1}: retired core closed, new document usable; {(lateScheduler ? "later scheduler intent won" : "exact previous route restored")}");
        }
    }

    private async Task CheckWindowFloorAsync(MainWindow window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        Require(hwnd != 0 && GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == Environment.ProcessId &&
            HwndSource.FromHwnd(hwnd)?.RootVisual == window && window.WindowState == WindowState.Normal && IsWindowVisible(hwnd),
            "Expected the test's own visible, normal dashboard HWND.");
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        Require(GetMonitorInfoW(MonitorFromWindow(hwnd, 2), ref info) && info.Work.Right > info.Work.Left && info.Work.Bottom > info.Work.Top,
            "Could not measure the actual dashboard monitor's work area.");
        var dpi = VisualTreeHelper.GetDpi(window);
        double workW = (info.Work.Right - info.Work.Left) / dpi.DpiScaleX, workH = (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY;
        double w = Math.Min(1200, workW), h = Math.Min(820, workH);
        string axes = $"width {(workW >= 1200 ? "uncapped" : "capped")}, height {(workH >= 820 ? "uncapped" : "capped")}";
        Require(Math.Abs(window.MinWidth - w) < 0.01 && Math.Abs(window.MinHeight - h) < 0.01,
            $"Expected minimum {w:F2}×{h:F2} DIP from the work area ({axes}), got {window.MinWidth:F2}×{window.MinHeight:F2}.");
        var original = (window.Width, window.Height, window.Left, window.Top);
        try
        {
            // Exercise the real resize path; neither assigning Width/Height nor reading MinWidth/MinHeight proves the result.
            window.Width = Math.Max(1, w - 80);
            window.Height = Math.Max(1, h - 80);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Require(GetWindowRect(hwnd, out var outer), "Could not read the resized outer HWND.");
            int pxW = outer.Right - outer.Left, pxH = outer.Bottom - outer.Top;
            string observed = $"{axes}; work {workW:F2}×{workH:F2} DIP, actual {window.ActualWidth:F2}×{window.ActualHeight:F2} DIP, outer {pxW}×{pxH} px";
            Require(Math.Abs(pxW - w * dpi.DpiScaleX) <= 1 && Math.Abs(pxH - h * dpi.DpiScaleY) <= 1 &&
                Math.Abs(window.ActualWidth - w) * dpi.DpiScaleX <= 1 && Math.Abs(window.ActualHeight - h) * dpi.DpiScaleY <= 1,
                $"Resize below {w:F2}×{h:F2} DIP did not stop at the work-area floor: {observed}");
            _passed.Add("dashboard floor on this runner monitor: " + observed);
        }
        finally
        {
            (window.Width, window.Height, window.Left, window.Top) = original;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private async Task<CoreWebView2> ReopenAsync(MainWindow window, string route, string signal = "show")
    {
        int before = _dashboardControls;
        var interval = new ReopenInterval(route, signal);
        _intervals.Add(interval); // Partial evidence is retained on failure. Never write 0 for an unseen endpoint.
        nint hwnd = OwnedHandle(window);
        var source = HwndSource.FromHwnd(hwnd)!;
        Require(!window.IsVisible && !IsWindowVisible(hwnd) && window.WebView is null, "Reopen did not start at a hard tray boundary.");
        nint plainIcon = CurrentTrayHandle(window, PlainIconUri), openingCopy = 0;
        Require(plainIcon != 0, "The idle tray icon did not have its packaged plain source and a native icon.");
        byte[] plainPixels = TrayPixels(plainIcon); // Outside every measured interval.
        string openingTooltip = ((App)Application.Current).Loc.T("Tray_OpeningDashboard");
        long request = 0, dispatch = 0, ready = 0;
        bool firstShowRequested = false, secondaryIntentSent = false;
        string? failure = null;
        CoreWebView2? readyCore = null;
        double Since(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        void Probe(string stage, string? destination)
        {
            switch (stage)
            {
                case "requested":
                    if (dispatch != 0) { failure ??= "Duplicate open reset the measured request."; break; }
                    dispatch = Stopwatch.GetTimestamp();
                    interval.ShowSignalToNativeDispatchMs = Stopwatch.GetElapsedTime(request, dispatch).TotalMilliseconds;
                    nint icon = CurrentTrayHandle(window, OpeningIconUri);
                    interval.ObservedTrayFeedbackAtDispatch = icon != 0 && window.TrayIcon.ToolTipText == openingTooltip;
                    // H.NotifyIcon disposes its borrowed HICON on restore. Hold an independent copy;
                    // no pixel conversion, waiting, file reads or shell inspection on this path.
                    if (icon != 0) openingCopy = CopyIcon(icon);
                    break;
                case "attached" when !secondaryIntentSent:
                    ObserveVisible();
                    interval.OwnerVisibleAtAttachment = firstShowRequested && window.IsVisible && IsWindowVisible(hwnd);
                    if (!interval.OwnerVisibleAtAttachment) failure ??= "Dashboard controller attached before its native owner was visible.";
                    secondaryIntentSent = true;
                    // The initial private signal is consumed. Exercise a genuine second entry, while the
                    // first controller awaits initialization, without racing a second observer thread.
                    window.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                    {
                        if (signal == "showThenOpenScheduler") window.ShowSchedulerFromTray();
                        else window.ShowFromTray();
                    }));
                    break;
                case "ready":
                    if (ready != 0 || dispatch == 0) { failure ??= "Readiness duplicate or missing initial dispatch."; break; }
                    ready = Stopwatch.GetTimestamp();
                    interval.ShowSignalToReadyHandshakeMs = Stopwatch.GetElapsedTime(request, ready).TotalMilliseconds;
                    interval.NativeDispatchToReadyHandshakeMs = Stopwatch.GetElapsedTime(dispatch, ready).TotalMilliseconds;
                    interval.ReadyRoute = destination;
                    readyCore = window.WebView?.CoreWebView2;
                    if (destination != route || readyCore == null || !DashboardRouteSession.IsDashboardDocument(readyCore.Source) ||
                        !interval.OwnerVisibleAtAttachment || !window.IsVisible || !IsWindowVisible(hwnd))
                        failure ??= $"The live {route} checkpoint did not follow its visible owner and attached controller (received {destination}).";
                    if (interval.ShowSignalToObservedVisibleHwndMs is { } visibleMs)
                        interval.VisibleHwndToReadyHandshakeMs = interval.ShowSignalToReadyHandshakeMs - visibleMs;
                    break;
                case "slow" or "timeout":
                    interval.ObservedFallback = true;
                    failure ??= "An ordinary hosted reopen needed the slow surface or Retry.";
                    break;
            }
        }

        void ObserveVisible()
        {
            if (interval.ShowSignalToObservedVisibleHwndMs is not null || !IsWindowVisible(hwnd)) return;
            long visible = Stopwatch.GetTimestamp();
            interval.ShowSignalToObservedVisibleHwndMs = Stopwatch.GetElapsedTime(request, visible).TotalMilliseconds;
        }

        nint Win32Visibility(nint handle, int message, nint wparam, nint lparam, ref bool handled)
        {
            if (handle != hwnd || request == 0) return 0;
            // WPF's IsVisibleChanged alone is not proof of a physical reveal. Observe the actual HWND's
            // WM_SHOWWINDOW / SetWindowPos show flag separately from the later attachment and readiness.
            if (message == 0x0018 && wparam != 0 || message is 0x0046 or 0x0047 && lparam != 0 &&
                (Marshal.PtrToStructure<NativeWindowPos>(lparam).Flags & 0x0040) != 0)
            {
                firstShowRequested = true;
                if (dispatch == 0) failure ??= "The owner was shown before the explicit open request.";
            }
            if (message is 0x0018 or 0x0046 or 0x0047) ObserveVisible();
            return 0;
        }

        void FallbackVisible(object _, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is true) { interval.ObservedFallback = true; failure ??= "A native status surface appeared during a normal hard reopen."; }
        }
        window.TrayPresentationProbe += Probe;
        window.DashboardTrayWait.IsVisibleChanged += FallbackVisible;
        window.DashboardStatusPanel.IsVisibleChanged += FallbackVisible;
        source.AddHook(Win32Visibility);
        try
        {
            request = Stopwatch.GetTimestamp();
            if (signal == "openScheduler")
            {
                // UI-only event scoped to the disposable profile; never launch a helper or schedule power.
                string global = RemoteCommandProtocol.EventName(RemoteCommandProtocol.OpenSchedulerKey);
                string isolated = ValidationEnvironment.NamedObject(global);
                Require(isolated != global, "Refusing an unscoped Open Scheduler event.");
                using var openScheduler = EventWaitHandle.OpenExisting(isolated);
                Require(openScheduler.Set(), "Private Open Scheduler event was not delivered.");
            }
            else AppBenchmarkRunner.SignalShowWindow();
            await UntilAsync(() =>
            {
                ObserveVisible();
                return failure != null || (window.IsVisible && window.WindowState != WindowState.Minimized &&
                    window.WebView?.IsVisible == true && readyCore != null && interval.ShowSignalToObservedVisibleHwndMs != null);
            }, "actual owned Win32 reveal");
            Require(failure == null, failure ?? "");
            Require(OwnedHandle(window) == hwnd && firstShowRequested && secondaryIntentSent && readyCore != null,
                "Missing owned HWND, route or duplicate intent evidence.");

            var core = readyCore!;
            await InstallProbeAsync(core, "index.html");
            await UntilAsync(async () => await core.ExecuteScriptAsync("!document.hidden && innerWidth > 0 && innerHeight > 0") == "true",
                "visible replacement document viewport");
            Require(await core.ExecuteScriptAsync($"__voltTrayEvidence.firstHit({JsonSerializer.Serialize(route)})") == "true",
                $"The first visible viewport did not hit-test the exact {route} before diagnostics or input.");
            interval.ShowSignalToFirstHitTestMs = Since(request);
            var usable = await UsableDashboardAsync(window, route);
            interval.ShowSignalToRouteFrameAndReadonlyRpcMs = Since(request); // Supplemental diagnostic endpoint, NOT raw open-to-ready.
            Require(ReferenceEquals(usable, core), "A different controller satisfied the diagnostic endpoint.");
            await PressRouteAsync(core, route);
            Require(failure == null && _dashboardControls == before + 1,
                failure ?? "The joined opens did not produce exactly one replacement dashboard.");
            // Separate from the readiness and input endpoints. Compare actual notification artwork,
            // not handle identity: restoring the same resource normally creates a different HICON.
            nint restoredIcon = CurrentTrayHandle(window, PlainIconUri);
            if (openingCopy != 0)
            {
                var openingPixels = TrayPixels(openingCopy);
                interval.ObservedDistinctOpeningTrayArtwork = openingPixels.Length == plainPixels.Length &&
                    !openingPixels.AsSpan().SequenceEqual(plainPixels);
            }
            interval.ObservedPlainTrayIconRestored = restoredIcon != 0 &&
                !string.IsNullOrEmpty(window.TrayIcon.ToolTipText) && window.TrayIcon.ToolTipText != openingTooltip &&
                TrayPixels(restoredIcon).AsSpan().SequenceEqual(plainPixels);
            Require(interval.ObservedTrayFeedbackAtDispatch && interval.ObservedDistinctOpeningTrayArtwork && interval.ObservedPlainTrayIconRestored,
                "Expected a distinct native opening badge and localized tooltip, followed by the plain native icon and ordinary tooltip.");
            return core;
        }
        finally
        {
            if (openingCopy != 0) DestroyIcon(openingCopy); // Only our CopyIcon, never a library-owned handle.
            source.RemoveHook(Win32Visibility);
            window.DashboardStatusPanel.IsVisibleChanged -= FallbackVisible;
            window.DashboardTrayWait.IsVisibleChanged -= FallbackVisible;
            window.TrayPresentationProbe -= Probe;
        }
    }

    private static nint CurrentTrayHandle(MainWindow window, string expectedUri)
    {
        string? uri = window.TrayIcon.IconSource switch
        {
            BitmapImage image => image.UriSource?.OriginalString,
            BitmapFrame frame => frame.ToString(CultureInfo.InvariantCulture),
            _ => null
        };
        if (!string.Equals(uri, expectedUri, StringComparison.OrdinalIgnoreCase)) return 0;
        try { return window.TrayIcon.Icon?.Handle ?? 0; }
        catch (ObjectDisposedException) { return 0; }
    }

    private static byte[] TrayPixels(nint icon)
    {
        var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var bitmap = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
        int stride = checked(bitmap.PixelWidth * 4);
        var pixels = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private async Task ObserveTrayAsync(App app, MainWindow window, WidgetSurface? widget)
    {
        int before = _dashboardControls;
        void Check()
        {
            Require(!window.IsVisible && View(window) == null && _dashboardControls == before, "Dashboard WebView attached or appeared while trayed.");
            Require(widget == null ? !app.Windows.Cast<Window>().Any(w => w.IsVisible) && !app.Windows.OfType<WidgetWindow>().Any()
                : widget.IsSameLiveSurface(app), "Incorrect widget or visible window while trayed.");
        }
        Check();
        if (widget != null)
        {
            // The owned readouts must change from sentinels to a real post-hide sample, even for identical percentages.
            bool rendered = await EvaluateBoolAsync(widget.Core,
                $"__voltTrayEvidence.widgetFrame({JsonSerializer.Serialize(widget.DocumentToken)})");
            Require(rendered, "Same widget document failed to present its new native metrics while the dashboard was absent.");
            _passed.Add("same widget window/control/core/document rendered a post-hide metrics sample");
        }
        // Observe through the queued native recovery/retry window. Count every newly loaded dashboard, even between samples.
        var dwell = Stopwatch.StartNew();
        do { await Task.Delay(50); Check(); } while (dwell.Elapsed < TimeSpan.FromSeconds(2));
    }

    private sealed record WidgetSurface(WidgetWindow Window, WebView2 View, CoreWebView2 Core, string DocumentToken)
    {
        internal bool IsSameLiveSurface(App app) => Window.IsVisible && app.Windows.OfType<WidgetWindow>().SingleOrDefault() == Window &&
            ReferenceEquals(Window.WebView, View) && ReferenceEquals(View.CoreWebView2, Core);
    }

    private static async Task AssertClosedCoreAsync(CoreWebView2 old)
    {
        try { await old.ExecuteScriptAsync("location.href").WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (InvalidOperationException) { return; } // Includes ObjectDisposedException.
        catch (COMException ex) when (unchecked((uint)ex.HResult) is 0x8007139F or 0x80010108 or 0x80000013) { return; } // invalid state / disconnected / closed
        // A timeout (e.g. suspended renderer) throws and fails; a successful read means the old controller is alive.
        throw new InvalidDataException("Retired dashboard core still executes script.");
    }

    // The logical content grid survives Hide() even if WPF disconnects the window visual from its HWND.
    private static WebView2? View(MainWindow window) => Find(window.RootGrid);
    private static WebView2? Find(DependencyObject node)
    {
        if (node is WebView2 view) return view;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (Find(VisualTreeHelper.GetChild(node, i)) is { } child) return child;
        return null;
    }

    private static async Task InstallProbeAsync(CoreWebView2 core, string document)
    {
        Require(Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) &&
            uri.GetLeftPart(UriPartial.Path) == $"https://app.local/{document}" &&
            string.Equals(Path.TrimEndingDirectorySeparator(core.Environment.UserDataFolder), WebViewDiskCacheMaintenance.UserDataFolder,
                StringComparison.OrdinalIgnoreCase), "Refusing to probe a different document or non-test WebView profile.");
        await core.ExecuteScriptAsync(PageProbe.Value).WaitAsync(Timeout);
    }

    private static async Task<CoreWebView2> UsableDashboardAsync(MainWindow window, string route)
    {
        bool VisibleShell() => window.IsVisible && window.WindowState != WindowState.Minimized && !window.DashboardStatusPanel.IsVisible;
        await UntilAsync(async () => VisibleShell() && View(window) is { IsVisible: true, CoreWebView2: { } core }
            && Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) && uri.GetLeftPart(UriPartial.Path) == "https://app.local/index.html"
            && await core.ExecuteScriptAsync("Boolean(window.Host?.available && window.VoltSetup?.ready && window.__voltSettings && window.__voltUiReorganizationLoaded)") == "true",
            $"visible mounted dashboard and startup settings on {route}");
        var live = View(window)!.CoreWebView2;
        await InstallProbeAsync(live, "index.html");
        string? setup = (await EvaluateAsync(live, "__voltTrayEvidence.prepare()")).GetString();
        Require(setup == "ready", "Dashboard not usable: " + setup + ". No machine settings were changed.");
        // Observe the restored destination BEFORE sending any navigation; the probe must never repair a wrong restore.
        await UntilAsync(() => RouteReadyAsync(live, route), $"restored route {route} accessible and unobstructed before input");
        await ClickRouteAsync(live, route);
        Require(VisibleShell() && ReferenceEquals(View(window)?.CoreWebView2, live), "Input/paint was not on the visible dashboard.");
        return live;
    }

    private static async Task ClickRouteAsync(CoreWebView2 core, string route)
    {
        // All input goes to this WebView2 target in CSS viewport pixels. No foreground change, OS mouse, or setup clicks.
        string destination = JsonSerializer.Serialize(route);
        using var point = JsonDocument.Parse(await core.ExecuteScriptAsync($"__voltTrayEvidence.arm({destination})").WaitAsync(Timeout));
        Require(point.RootElement.ValueKind == JsonValueKind.Object, $"Refusing to click: {route} is not an unobstructed allowed sidebar link.");
        double x = point.RootElement.GetProperty("x").GetDouble(), y = point.RootElement.GetProperty("y").GetDouble();
        bool handled;
        try
        {
            foreach (string type in new[] { "mousePressed", "mouseReleased" })
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    JsonSerializer.Serialize(new { type, x, y, button = "left", clickCount = 1 })).WaitAsync(Timeout);
        }
        finally { handled = await core.ExecuteScriptAsync("__voltTrayEvidence.finish()").WaitAsync(Timeout) == "true"; }
        Require(handled, $"No trusted, router-handled click on the intended {route} sidebar link.");
        await UntilAsync(() => RouteReadyAsync(core, route), $"committed and unobstructed route {route} after pointer input");
        Require(await EvaluateBoolAsync(core, $"__voltTrayEvidence.committed({destination})"),
            $"Route {route} did not remain accessible through its read-only RPC and two frames.");
    }

    private static async Task<bool> RouteReadyAsync(CoreWebView2 core, string route) =>
        await core.ExecuteScriptAsync($"__voltTrayEvidence.routeReady({JsonSerializer.Serialize(route)})") == "true";

    private static async Task PressRouteAsync(CoreWebView2 core, string route)
    {
        Require(await core.ExecuteScriptAsync($"__voltTrayEvidence.armKeyboard({JsonSerializer.Serialize(route)})").WaitAsync(Timeout) == "true",
            $"Refusing keyboard input: {route} is not a focused and unobstructed allowed sidebar link.");
        bool handled;
        try
        {
            foreach (string type in new[] { "rawKeyDown", "keyUp" })
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new
                    { type, key = "Enter", code = "Enter", windowsVirtualKeyCode = 13, nativeVirtualKeyCode = 13 })).WaitAsync(Timeout);
        }
        finally { handled = await core.ExecuteScriptAsync("__voltTrayEvidence.finish()").WaitAsync(Timeout) == "true"; }
        Require(handled && await RouteReadyAsync(core, route), $"No trusted, router-handled Enter on the intended {route} sidebar link.");
    }

    // ExecuteScriptAsync does not await a returned Promise. The native API below awaits this exact document's RPC or frame.
    private static async Task<JsonElement> EvaluateAsync(CoreWebView2 core, string expression)
    {
        string json = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
            { expression, awaitPromise = true, returnByValue = true })).WaitAsync(Timeout);
        using var doc = JsonDocument.Parse(json);
        Require(!doc.RootElement.TryGetProperty("exceptionDetails", out _), "Native bridge or page probe threw before evidence was complete.");
        return doc.RootElement.GetProperty("result").GetProperty("value").Clone();
    }

    private static async Task<bool> EvaluateBoolAsync(CoreWebView2 core, string expression) =>
        (await EvaluateAsync(core, expression)).ValueKind == JsonValueKind.True;

    private static Task UntilAsync(Func<bool> ready, string condition) => UntilAsync(() => Task.FromResult(ready()), condition);
    private static async Task UntilAsync(Func<Task<bool>> ready, string condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < Timeout)
        {
            TimeSpan remaining = Timeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            if (await ready().WaitAsync(remaining)) return;
            await Task.Delay(20);
        }
        throw new TimeoutException("No evidence for " + condition);
    }

    private static nint OwnedHandle(MainWindow main)
    {
        nint hwnd = new WindowInteropHelper(main).Handle; // Only the known WPF main window of this test process; never PID/title discovery.
        var source = HwndSource.FromHwnd(hwnd);
        Require(hwnd != 0 && GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == Environment.ProcessId &&
            source != null && source.Dispatcher == main.Dispatcher && (source.RootVisual == main || source.RootVisual is null && !main.IsVisible),
            "Expected the test's own WPF dashboard HWND.");
        return hwnd;
    }

    private static void CloseToTray(MainWindow main) =>
        Require(PostMessageW(OwnedHandle(main), 0x0010, 0, 0), "Could not send WM_CLOSE to the test's own dashboard HWND.");

    [StructLayout(LayoutKind.Sequential)] private struct NativeWindowPos { public nint Hwnd, After; public int X, Y, Cx, Cy; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint hwnd, out NativeRect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint message, nuint wparam, nint lparam);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport("user32.dll")] private static partial nint CopyIcon(nint icon);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint icon);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hwnd);
    private static void Require(bool ok, string error) { if (!ok) throw new InvalidDataException(error); }
}

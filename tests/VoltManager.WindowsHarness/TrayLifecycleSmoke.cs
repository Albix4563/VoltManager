using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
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
    private sealed class ReopenInterval(string route)
    {
        public string Route { get; } = route;
        public string Signal => Route == "automations/scheduled" ? "openScheduler" : "show";
        public double? ShowSignalToObservedVisibleHwndMs { get; set; }
        public double? ShowSignalToRouteFrameAndReadonlyRpcMs { get; set; }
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
        var probe = new TrayLifecycleSmoke();
        string? failure = null;
        try
        {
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
                    options.Scenario is "cold-empty" or "warm-empty" or "warm-widget" &&
                    args.Contains("--minimized", StringComparer.Ordinal) == cold,
                $"Unexpected app arguments. Expected --supervised {(cold ? "with" : "without")} --minimized; received {args.Length} arguments, switches [{observed}].");
            string runnerTemp = Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? throw new InvalidOperationException("Missing private runner temp.");
            string profile = Path.Combine(runnerTemp, "volt-tray-" + Guid.NewGuid().ToString("N"));
            StartupBenchmarkRunner.PrepareProfile(profile, "fresh");
            Environment.SetEnvironmentVariable(ValidationEnvironment.RootVariable, profile);
            Environment.SetEnvironmentVariable(ValidationEnvironment.RendererVariable, "swiftshader");
            Environment.SetEnvironmentVariable(ValidationEnvironment.SuppressPowerVariable, "1");
            Require(ValidationEnvironment.IsActive && ValidationEnvironment.ApplicationDataRoot == profile &&
                    ValidationEnvironment.SuppressPowerChanges && ValidationEnvironment.RendererVariant == WebViewRendererVariant.SwiftShader,
                "Not an isolated validation build. Refusing to start.");
            Require(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER")) &&
                    string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")),
                "A WebView runtime override would invalidate the isolated profile/renderer.");
            Require(File.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html")) &&
                    !File.Exists(Path.Combine(AppContext.BaseDirectory, "VoltManagerPlanSwitch.exe")), "Expected harness assets without jump-list helper.");
            AppBenchmarkRunner.WriteBenchmarkSettings(profile,
                options with { Scenario = options.Scenario == "warm-widget" ? "tray-widget" : "dashboard-active" }, Environment.ProcessPath!);
            var cfg = new SettingsService().Current;
            Require(cfg.CloseToTray && cfg.WelcomeCompleted && cfg.TourCompleted && !cfg.MasterAutomationEnabled && !cfg.AutoUpdates.Enabled &&
                    !cfg.StartWithWindows && !StartupService.NeedsMigration(cfg.AutostartTaskSchemaVersion) && !cfg.KeepAwake.Enabled &&
                    !cfg.AutoShutdown.Enabled && !cfg.GlobalHotkeys.Enabled && !cfg.HeavyAppDetection.Enabled && !cfg.IdlePowerGuard.Enabled &&
                    !cfg.PowerSourcePlan.Enabled && !cfg.AppPowerProfiles.Enabled, "Unsafe or unreadable test profile.");

            var app = new App();
            app.InitializeComponent();
            EventManager.RegisterClassHandler(typeof(WebView2), FrameworkElement.LoadedEvent, new RoutedEventHandler(probe.OnWebViewLoaded), handledEventsToo: true);
            bool finished = false;
            app.Startup += (_, _) => app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
            {
                try { await probe.ExerciseAsync(app, options.Scenario); finished = true; }
                catch (Exception ex) { failure = ex.ToString(); }
                finally { app.ExitApp(); }
            }));
            int code = app.Run();
            Require(failure is not null || (finished && code == 0), $"App exited without verified completion (exit {code}).");
            // The owned profile stays exclusively in RUNNER_TEMP, not in the uploaded diagnostics or user AppData.
        }
        catch (Exception ex) { failure = ex.ToString(); }
        var report = new { scenario = options.Scenario, status = failure == null ? "passed" : "failed", failure,
            rendererRequested = "swiftshader", hardwareAB = "not_measured", dashboardControlsLoaded = probe._dashboardControls,
            usabilityEndpoint = "Restored route hit-tested before input, router-handled CDP click on the safe sidebar link, read-only RPC and two visible frames",
            checks = probe._passed, reopenIntervals = probe._intervals };
        string json = JsonSerializer.Serialize(report, ReportJson);
        File.WriteAllText(Path.Combine(options.OutputDirectory, "tray-lifecycle.json"), json);
        Console.WriteLine(json);
        return failure == null ? 0 : 1;
    }

    private void OnWebViewLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not WebView2 view || Window.GetWindow(view) is not MainWindow || _seen.TryGetValue(view, out _)) return;
        _seen.Add(view, new object());
        _dashboardControls++;
        var next = _nextDashboardControl;
        _nextDashboardControl = null;
        next?.Invoke(view);
    }

    private async Task ExerciseAsync(App app, string scenario)
    {
        var window = app.Windows.OfType<MainWindow>().Single();
        if (scenario == "cold-empty")
        {
            await ObserveTrayAsync(app, window, null);
            Require(_dashboardControls == 0 && !Directory.Exists(WebViewDiskCacheMaintenance.UserDataFolder),
                "Cold minimized startup constructed a dashboard or WebView profile before a deliberate open.");
            _passed.Add("cold / no widget: no controller, profile or visible window");

            // Interrupt an actual controller attachment before its document is ready. Don't wait for ready then hide.
            bool completedBeforeClose = false;
            var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _nextDashboardControl = view =>
            {
                try
                {
                    Require(view.CoreWebView2 is null || string.IsNullOrEmpty(view.CoreWebView2.Source) || view.CoreWebView2.Source == "about:blank",
                        "Missed the controller creation race; no evidence for interruption during initialization.");
                    ulong? navigation = null;
                    view.NavigationStarting += (_, e) => { if (e.Uri.StartsWith("https://app.local/index.html", StringComparison.Ordinal)) navigation = e.NavigationId; };
                    view.NavigationCompleted += (_, e) => { if (e.NavigationId == navigation && e.IsSuccess) completedBeforeClose = true; };
                    CloseToTray(window);
                    interrupted.SetResult();
                }
                catch (Exception ex) { interrupted.SetException(ex); }
            };
            AppBenchmarkRunner.SignalShowWindow();
            await interrupted.Task.WaitAsync(Timeout);
            await UntilAsync(() => !window.IsVisible, "close during controller creation");
            await ObserveTrayAsync(app, window, null);
            Require(!completedBeforeClose, "The interrupted dashboard finished navigation; initialization race not verified.");
            _passed.Add("close during attachment: stale work did not recreate a hidden dashboard");
            var dashboard = await ReopenAsync(window, "overview");
            await ClickRouteAsync(dashboard, "monitoring");
            CloseToTray(window);
            await UntilAsync(() => !window.IsVisible, "close before scheduler shortcut");
            await ObserveTrayAsync(app, window, null);
            await AssertClosedCoreAsync(dashboard);
            await ReopenAsync(window, "automations/scheduled");
            Require(!app.Settings.Current.AutoShutdown.Enabled, "Opening the schedule page changed the scheduled action.");
            _passed.Add("private Open Scheduler shortcut took priority over Monitoring without scheduling a power action");
            return;
        }

        var first = await UsableDashboardAsync(window, "overview");
        if (scenario == "warm-empty")
        {
            await CheckWindowFloorAsync(window); // Restore the original geometry before any tray interval.
            await first.ExecuteScriptAsync("window.__voltTaskbarDocument=true");
            WindowState original = window.WindowState;
            window.WindowState = WindowState.Minimized; // Ordinary taskbar minimize is not a close-to-tray request.
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Require(window.IsVisible && ReferenceEquals(View(window)?.CoreWebView2, first), "Taskbar minimize discarded the dashboard.");
            window.WindowState = original;
            var restored = await UsableDashboardAsync(window, "overview");
            Require(ReferenceEquals(restored, first) && await restored.ExecuteScriptAsync("window.__voltTaskbarDocument === true") == "true",
                "Taskbar restore created a different document.");
            _passed.Add("ordinary taskbar minimize/restore kept the live dashboard document");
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
            var current = await ReopenAsync(window, "monitoring");
            Require(!ReferenceEquals(current, old) && await current.ExecuteScriptAsync("typeof window.__voltRetiredDocument === 'undefined'") == "true",
                "Dashboard retained a previous core or document.");
            // Exercise the new router, not just its hash/selected label, then leave it on the remembered page.
            await ClickRouteAsync(current, "overview");
            await ClickRouteAsync(current, "monitoring");
            if (widget != null) Require(widget.IsSameLiveSurface(app) &&
                await widget.Core.ExecuteScriptAsync($"window.__voltTrayDocument === '{widget.DocumentToken}'") == "true", "Reopen replaced the widget or its document.");
            _passed.Add($"cycle {i + 1}: retired core closed, new document and native bridge usable, previous route restored");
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

    private async Task<CoreWebView2> ReopenAsync(MainWindow window, string route)
    {
        int before = _dashboardControls;
        var interval = new ReopenInterval(route);
        _intervals.Add(interval); // Preserve partial observations; an unverified endpoint always stays null.
        bool? shellBeforeCore = null;
        void VisibleChanged(object _, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is true) shellBeforeCore ??= View(window)?.CoreWebView2 is null;
        }
        window.IsVisibleChanged += VisibleChanged;
        long request = Stopwatch.GetTimestamp();
        try
        {
            if (route == "automations/scheduled")
            {
                // Only open the scheduler UI, never launch the helper or signal a remote power/schedule action.
                string global = RemoteCommandProtocol.EventName(RemoteCommandProtocol.OpenSchedulerKey);
                string isolated = ValidationEnvironment.NamedObject(global);
                Require(isolated != global, "Refusing an unscoped Open Scheduler event.");
                using var openScheduler = EventWaitHandle.OpenExisting(isolated);
                Require(openScheduler.Set(), "Private Open Scheduler event was not delivered.");
            }
            else AppBenchmarkRunner.SignalShowWindow(); // Same ShowFromTray entry as the tray, no second instance.
            await UntilAsync(() => window.IsVisible && window.WindowState != WindowState.Minimized &&
                IsWindowVisible(new WindowInteropHelper(window).Handle), "visible native dashboard shell");
        }
        finally { window.IsVisibleChanged -= VisibleChanged; }
        Require(shellBeforeCore == true, "Native shell waited for a live dashboard controller before becoming visible.");
        interval.ShowSignalToObservedVisibleHwndMs = Stopwatch.GetElapsedTime(request).TotalMilliseconds;
        AppBenchmarkRunner.SignalShowWindow(); // Duplicate show after the first was consumed must not replace the core or supersede scheduler intent.
        var core = await UsableDashboardAsync(window, route);
        interval.ShowSignalToRouteFrameAndReadonlyRpcMs = Stopwatch.GetElapsedTime(request).TotalMilliseconds;
        Require(_dashboardControls == before + 1, "A duplicate show did not produce exactly one replacement dashboard.");
        return core;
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

    private static void CloseToTray(MainWindow main)
    {
        nint hwnd = new WindowInteropHelper(main).Handle; // Only the known WPF main window of this test process; never PID/title discovery.
        Require(hwnd != 0 && GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == Environment.ProcessId &&
            HwndSource.FromHwnd(hwnd)?.RootVisual == main && PostMessageW(hwnd, 0x0010, 0, 0), "Could not send WM_CLOSE to the test's own dashboard HWND.");
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint hwnd, out NativeRect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, uint message, nuint wparam, nint lparam);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hwnd);
    private static void Require(bool ok, string error) { if (!ok) throw new InvalidDataException(error); }
}

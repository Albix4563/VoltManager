using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using H.NotifyIcon;
using Microsoft.Web.WebView2.Core;
using VoltManager;
using VoltManager.Host;
using VoltManager.Shell;
using VoltManager.WebView;

namespace VoltManager.WindowsHarness;

internal sealed partial class TrayLifecycleSmoke
{
    private sealed class ResidentInterval(string route, string entry)
    {
        public string Route { get; } = route;
        public string Entry { get; } = entry;
        public int MappedClicks { get; set; }
        public int HardOpenSignals { get; set; }
        public int Navigations { get; set; }
        public int QuietDashboardRpcs { get; set; }
        public long? QuietMonitorTicks { get; set; }
        public long? QuietUiMetricPublications { get; set; } // All live surfaces, not dashboard-only with a widget.
        public long HiddenMs { get; set; }
        public bool SchedulerAcknowledged { get; set; }
        public bool Verified { get; set; }
    }

    private readonly List<ResidentInterval> _residentIntervals = new();
    private bool _parkedExitReleased;
    private Action? _quitAndCheckParked;

    private static (ulong? Navigation, CancellationToken? Lifetime) Mounted(MainWindow window, CoreWebView2 core)
    {
#if VOLTMANAGER_VALIDATION_HOOKS
        return (window.ValidationDocumentNavigation(core), window.ValidationControllerLifetime(core));
#else
        throw new InvalidDataException("A mounted document can only be verified in the isolated validation build.");
#endif
    }

    private async Task ResidentCycleAsync(App app, MainWindow window, string route, string entry,
        Func<bool> widgetsUnchanged, bool longDwell = false, WidgetSurface? widget = null,
        Func<Action, Task>? visualChallenge = null)
    {
        var row = new ResidentInterval(route, entry);
        _residentIntervals.Add(row);
        var view = window.WebView ?? throw new InvalidDataException("No visible dashboard to park.");
        var core = view.CoreWebView2!;
        var binding = Mounted(window, core);
        Require(binding.Navigation.HasValue && binding.Lifetime is { CanBeCanceled: true, IsCancellationRequested: false },
            "Expected the original mounted dashboard generation.");
        var hwnd = OwnedHandle(window);
        var count = _dashboardControls;
        string token = JsonSerializer.Serialize(Guid.NewGuid().ToString("N"));
        await InstallProbeAsync(core, "index.html");
        Require(await core.ExecuteScriptAsync($"__voltTrayEvidence.armResident({token})").WaitAsync(Timeout) == "true",
            "Could not arm the current live document.");
        bool observingQuiet = false, opened = false, loader = false;
        void HardSignal(string stage, string? _)
        {
            if (stage is "requested" or "attached" or "ready" or "slow" or "timeout") row.HardOpenSignals++;
            if (_visual is not { } visual) return;
            if (stage == "requested") visual.NativeOpenRequests++;
            if (stage == "attached") visual.NativeAttachments++;
            if (stage == "ready") visual.NativeReadyEvents++;
        }
        void Navigation(object? _, CoreWebView2NavigationStartingEventArgs e) => row.Navigations++;
        void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if ((!observingQuiet && (!opened || route != DashboardRouteSession.Scheduler)) ||
                !DashboardRouteSession.IsDashboardDocument(e.Source)) return;
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var msg = json.RootElement;
            if (observingQuiet && msg.ValueKind == JsonValueKind.Object && msg.TryGetProperty("method", out _))
                row.QuietDashboardRpcs++;
            if (opened && msg.ValueKind == JsonValueKind.String &&
                msg.GetString() == "volt:dashboard-route:automations/scheduled") row.SchedulerAcknowledged = true;
        }
        void Panel(object _, DependencyPropertyChangedEventArgs e) { if (e.NewValue is true) loader = true; }
        void CheckOwner()
        {
            Require(OwnedHandle(window) == hwnd && window.RootGrid.Children.Contains(view) &&
                ReferenceEquals(window.WebView, view) && ReferenceEquals(view.CoreWebView2, core) &&
                !binding.Lifetime!.Value.IsCancellationRequested && Mounted(window, core) == binding &&
                _dashboardControls == count && widgetsUnchanged() && row.HardOpenSignals == 0 && row.Navigations == 0,
                "Warm transition replaced the owner, control, document or widget, or entered cold-open/navigation.");
            Require(!loader && !window.DashboardStatusPanel.IsVisible && !window.DashboardTrayWait.IsVisible,
                "A wait, loading or error panel appeared on ordinary warm reopen.");
        }
        void CheckHidden()
        {
            CheckOwner();
            Require(!window.HasVisibleResourceSurface && !window.IsVisible && !IsWindowVisible(hwnd) &&
                view.Visibility == Visibility.Hidden && !view.IsVisible &&
                (view.Handle == 0 || !IsWindowVisible(view.Handle)), "Owner or dashboard was not parked.");
        }
        void CheckShown()
        {
            CheckOwner();
            Require(window.HasVisibleResourceSurface && window.IsVisible && IsWindowVisible(hwnd) &&
                view.IsVisible && view.Handle != 0 && IsChild(hwnd, view.Handle) && IsWindowVisible(view.Handle),
                "The original dashboard is not an ordinary, visible child of its original owner.");
        }
        window.TrayPresentationProbe += HardSignal;
        core.NavigationStarting += Navigation;
        core.WebMessageReceived += Message;
        window.DashboardStatusPanel.IsVisibleChanged += Panel;
        window.DashboardTrayWait.IsVisibleChanged += Panel;
        try
        {
            CloseToTray(window);
            await UntilAsync(() => !window.IsVisible && !IsWindowVisible(hwnd), "the actual close hid its HWND");
            var dwell = Stopwatch.StartNew();
            long quietFrom = 0, latestBeforeOpen = 0;
            CheckHidden();
            if (longDwell)
            {
                // Leave time for work already dispatched BEFORE X. No call into the parked dashboard,
                // renderer status poll, JS, forced paint, or pending-suspend await at either boundary.
                await Task.Delay(750);
                CheckHidden();
                observingQuiet = true;
                quietFrom = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var before = ValidationMetrics.Snapshot();
                if (widget != null)
                {
                    Require(await EvaluateBoolAsync(widget.Core,
                        $"__voltTrayEvidence.widgetFrame({JsonSerializer.Serialize(widget.DocumentToken)})"),
                        "The same active widget did not render a post-hide native sample.");
                    _passed.Add("same widget window, control, core and in-memory token rendered fresh metrics while the dashboard was parked");
                }
                while (dwell.Elapsed < TimeSpan.FromSeconds(30)) { await Task.Delay(200); CheckHidden(); }
                var after = ValidationMetrics.Snapshot();
                row.QuietMonitorTicks = after["MonitorTicks"] - before["MonitorTicks"];
                row.QuietUiMetricPublications = after["UiMetricPublications"] - before["UiMetricPublications"];
                observingQuiet = false;
                // A resume may legitimately publish the *latest* hidden sample. Earlier samples from
                // this quiet interval must not be delivered, even as a backlog when the document wakes.
                latestBeforeOpen = new DateTimeOffset(app.Monitor.Latest.TimestampUtc).ToUnixTimeMilliseconds();
                Require(latestBeforeOpen > quietFrom && row.QuietDashboardRpcs == 0 && row.QuietMonitorTicks > 0 &&
                    (widget == null ? row.QuietUiMetricPublications == 0 : row.QuietUiMetricPublications > 0),
                    "Expected silent dashboard RPCs, live native monitoring and metrics only for a visible widget.");
            }
            row.HiddenMs = dwell.ElapsedMilliseconds;
            var openedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            opened = true;
            if (entry == "openScheduler") SignalPrivateScheduler();
            else
            {
                // Mapped WPF input, not a physical Explorer notification-area click. No second show
                // for normal entry. The separate override case injects only its explicit Scheduler intent.
                row.MappedClicks++;
                if (_visual is { } visual) visual.TrayEventsSent++;
                window.TrayIcon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayLeftMouseUpEvent));
                if (entry == "mappedThenScheduler") window.ShowSchedulerFromTray();
            }
            await UntilAsync(() => { CheckOwner(); return window.HasVisibleResourceSurface && view.IsVisible && IsWindowVisible(hwnd) &&
                view.Handle != 0 && IsChild(hwnd, view.Handle) && IsWindowVisible(view.Handle); },
                "deliberate warm entry revealed the retained dashboard");
            CheckShown();
            if (visualChallenge != null) await visualChallenge(CheckShown); // GDI verdict BEFORE any post-open JS or input.
            if (route == DashboardRouteSession.Scheduler)
                await UntilAsync(() => row.SchedulerAcknowledged, "same-document Scheduler route acknowledgement");
            if (visualChallenge == null)
            {
                Require(ReferenceEquals(await UsableDashboardAsync(window, route), core), "Route input used another core.");
                await PressRouteAsync(core, route);
            }
            await UntilAsync(async () => await core.ExecuteScriptAsync($"__voltTrayEvidence.residentReady({token},{openedAt},{quietFrom},{latestBeforeOpen})") == "true",
                "original in-memory token, resumed state and a post-open native metrics sample");
            CheckShown();
            Require(!app.ScheduledPowerActions.GetState().Enabled, "An open changed the scheduled power action.");
            row.Verified = true;
        }
        finally
        {
            window.TrayPresentationProbe -= HardSignal;
            window.DashboardTrayWait.IsVisibleChanged -= Panel;
            window.DashboardStatusPanel.IsVisibleChanged -= Panel;
            if (ReferenceEquals(window.WebView?.CoreWebView2, core))
            {
                core.NavigationStarting -= Navigation;
                core.WebMessageReceived -= Message;
            }
        }
    }

    private static void SignalPrivateScheduler()
    {
        string global = RemoteCommandProtocol.EventName(RemoteCommandProtocol.OpenSchedulerKey);
        string isolated = ValidationEnvironment.NamedObject(global);
        Require(isolated != global, "Refusing an unscoped Open Scheduler event.");
        using var openScheduler = EventWaitHandle.OpenExisting(isolated);
        Require(openScheduler.Set(), "Private Open Scheduler event was not delivered.");
    }

    private async Task PrepareParkedExitAsync(App app, MainWindow window, WidgetSurface? widget)
    {
        var view = window.WebView!;
        var core = view.CoreWebView2!;
        var binding = Mounted(window, core);
        Require(binding.Lifetime is { CanBeCanceled: true, IsCancellationRequested: false } &&
            !app.ScheduledPowerActions.GetState().Enabled, "Cannot exercise ordinary explicit quit.");
        CloseToTray(window);
        await UntilAsync(() => !window.IsVisible && !IsWindowVisible(OwnedHandle(window)), "park before explicit quit");
        // WPF can stop dispatching continuations once ExitApp requests shutdown. Invoke this
        // synchronously in the OUTERMOST harness callback, after every async exercise has unwound.
        _quitAndCheckParked = () =>
        {
            Require(!window.IsVisible && ReferenceEquals(window.WebView, view) && Mounted(window, core) == binding &&
                (widget == null || widget.IsSameLiveSurface(app)), "Explicit quit did not start from a live parked dashboard.");
            window.TrayExitItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(window.WebView == null && !window.RootGrid.Children.Contains(view) && binding.Lifetime!.Value.IsCancellationRequested &&
                (widget == null || !widget.Window.IsVisible), "Explicit quit did not retire the parked dashboard and widgets.");
            _parkedExitReleased = true;
        };
    }
}

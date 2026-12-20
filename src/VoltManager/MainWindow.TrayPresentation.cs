using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using VoltManager.Services;

namespace VoltManager;

public partial class MainWindow
{
    private DashboardTrayPresentation? _trayOpen;
    private string? _routeBeforeTrayOpen, _trayRetryTarget;
    private ImageSource? _normalTrayIcon, _openingTrayIcon;

    // Calls are omitted in published builds. The private Windows harness observes the real surfaces separately.
    internal event Action<string, string?>? TrayPresentationProbe;

    [Conditional("VOLTMANAGER_VALIDATION_HOOKS")]
    private void TraceTrayPresentation(string marker, string? route)
    {
        if (ValidationEnvironment.IsActive) TrayPresentationProbe?.Invoke(marker, route);
    }

    private bool OwnsTrayOpen(DashboardTrayPresentation open) =>
        ReferenceEquals(_trayOpen, open) && !_exiting && _runtimeStopped == 0 &&
        !open.Epoch.IsCancellationRequested;

    private async Task OpenDashboardFromHardTrayAsync(string target, bool fromRetry = false)
    {
        if (!_webViewTray.TryStartHiddenOpen(out var epoch)) return;
        var open = new DashboardTrayPresentation(target, epoch) { ShellPresented = fromRetry };
        _routeBeforeTrayOpen = _dashboardRoute.CommittedRoute;
        _trayOpen = open;
        _trayRetryTarget = null;
        _dashboardLoadFailed = false;
        // Install both deadlines before anything (including WPF callbacks / native Ensure) can reenter.
        _ = open.StartDeadlines(() => ShowSlowTrayOpen(open), () => FailTrayOpen(open, timedOut: true));
        try
        {
            if (fromRetry)
            {
                DashboardStatusPanel.Visibility = Visibility.Collapsed;
                DashboardTrayWait.Text = _app.Loc.T("Tray_OpeningDashboard");
                DashboardTrayWait.Visibility = Visibility.Visible;
            }
            SetOpeningTrayFeedback(true);
            TraceTrayPresentation("requested", target);
            if (OwnsTrayOpen(open)) await EnsureWebViewAsync(epoch); // Normal wiring starts navigation while the HWND stays hidden.
        }
        catch (Exception ex) when (OwnsTrayOpen(open))
        {
            Logger.Error("Dashboard tray initialization failed", ex);
            FailTrayOpen(open);
        }
        catch (Exception) when (!OwnsTrayOpen(open)) { }
    }

    private void ShowSlowTrayOpen(DashboardTrayPresentation open)
    {
        if (!OwnsTrayOpen(open) || open.ShellPresented) return;
        if (open.Expired) { FailTrayOpen(open, timedOut: true); return; }
        DashboardTrayWait.Text = _app.Loc.T("Tray_OpeningDashboard");
        DashboardTrayWait.Visibility = Visibility.Visible;
        open.ShellPresented = true;
        TraceTrayPresentation("slow", open.Target);
        if (OwnsTrayOpen(open)) _webViewTray.PresentWaitingShell(open.Epoch);
    }

    private void RequestTrayReveal(CoreWebView2 core)
    {
        var open = _trayOpen;
        if (open == null || !OwnsTrayOpen(open) || !_webViewReady || !IsDashboardRouterMounted ||
            !_webViewLifecycleBinding.IsCurrent(core) || !_dashboardMount.CanReceiveCheckpoints ||
            _dashboardMount.CurrentNavigation is not { } navigation ||
            !open.TryArm(core, navigation, out string token)) return;
        try
        {
            core.PostWebMessageAsJson(Bridge.BridgeRpc.FormatEvent("dashboardPrepareReveal", new { token, route = open.Target }));
        }
        catch (Exception ex) { Logger.Warn("Dashboard reveal request not delivered: " + ex.Message); }
    }

    private void OnTrayReady(CoreWebView2 core, string source, string? liveSource, string json)
    {
        var open = _trayOpen;
        if (open == null || !OwnsTrayOpen(open) || !IsDashboardRouterMounted ||
            !_webViewLifecycleBinding.IsCurrent(core) || !_dashboardMount.CanReceiveCheckpoints ||
            !DashboardRouteSession.IsDashboardDocument(source) || !DashboardRouteSession.IsDashboardDocument(liveSource) ||
            _dashboardMount.CurrentNavigation is not { } navigation ||
            !open.Accept(core, navigation, _dashboardRoute.CommittedRoute, json, out string actual)) return;

        // Never show a WPF window (or dispose on failure) inside a WebView2 message callback.
        // Another explicit route, process exit, hard close or new document may win this dispatcher turn.
        Dispatcher.BeginInvoke(() =>
        {
            bool Current() => OwnsTrayOpen(open) && !_dashboardLoadFailed && IsDashboardRouterMounted &&
                _webViewLifecycleBinding.IsCurrent(core) && _dashboardMount.IsCurrentNavigation(navigation) &&
                open.Accept(core, navigation, _dashboardRoute.CommittedRoute, json, out _);
            if (!Current()) return;
            TraceTrayPresentation("ready", actual);
            if (!Current()) return;
            bool showShell = !open.ShellPresented;
            try
            {
                DashboardTrayWait.Visibility = Visibility.Collapsed;
                if (_webViewTray.CommitHiddenOpen(open.Epoch, showShell, showShell || HasVisibleResourceSurface, Current))
                {
                    if (OwnsTrayOpen(open)) EndTrayPresentation();
                    UpdateWebViewVisibility();
                }
                else if (OwnsTrayOpen(open) && open.ShellPresented) DashboardTrayWait.Visibility = Visibility.Visible;
            }
            catch (Exception ex) when (OwnsTrayOpen(open))
            {
                Logger.Error("Dashboard tray presentation failed", ex);
                FailTrayOpen(open);
            }
            catch (Exception) when (!OwnsTrayOpen(open)) { }
        });
    }

    private void FailTrayOpen(DashboardTrayPresentation open, bool timedOut = false)
    {
        if (!OwnsTrayOpen(open)) return;
        if (timedOut)
        {
            TraceTrayPresentation("timeout", open.Target);
            if (!OwnsTrayOpen(open)) return;
            Logger.Warn("Dashboard tray-open deadline expired; waiting for manual retry.");
        }
        bool showShell = !open.ShellPresented;
        _trayRetryTarget = open.Target;
        _dashboardRoute.Park(_routeBeforeTrayOpen);
        EndTrayPresentation();
        // Revoke native Ensure, recovery and every queued message; a manual retry gets a new generation.
        _webViewTray.AbortHiddenOpen(open.Epoch);
        ShowDashboardErrorState();
        if (showShell && _trayRetryTarget != null) ShowWindowShell();
    }

    private void EndTrayPresentation()
    {
        var open = _trayOpen;
        _trayOpen = null;
        _routeBeforeTrayOpen = null;
        if (open == null) return;
        open.Dispose();
        DashboardTrayWait.Visibility = Visibility.Collapsed;
        SetOpeningTrayFeedback(false);
    }

    private void RefreshTrayTooltip() => TrayIcon.ToolTipText = _trayOpen != null
        ? _app.Loc.T("Tray_OpeningDashboard") : "VoltManager – " + PlanDisplayName(_app.ActivePlan);

    private void SetOpeningTrayFeedback(bool opening)
    {
        try
        {
            RefreshTrayTooltip();
            if (opening && TrayIcon.IconSource is { } icon)
            {
                _normalTrayIcon ??= icon;
                _openingTrayIcon ??= MakeOpeningTrayIcon(_normalTrayIcon);
                TrayIcon.IconSource = _openingTrayIcon;
            }
            else if (_normalTrayIcon != null) TrayIcon.IconSource = _normalTrayIcon;
        }
        catch (Exception ex) { Logger.Warn("Tray opening indicator was unavailable: " + ex.Message); }
    }

    private static BitmapSource MakeOpeningTrayIcon(ImageSource original)
    {
        // A single stationary badge on the existing icon, not a notification, timer or animation.
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.DrawImage(original, new Rect(0, 0, 32, 32));
            draw.DrawEllipse(Brushes.MidnightBlue, null, new Point(25, 25), 7, 7);
            draw.DrawEllipse(Brushes.White, null, new Point(25, 25), 4, 4);
        }
        var bitmap = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}

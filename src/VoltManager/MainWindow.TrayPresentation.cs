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
        DashboardTrayPresentation? open = null;
        void Install(CancellationToken epoch)
        {
            open = new DashboardTrayPresentation(target, epoch);
#if VOLTMANAGER_VALIDATION_HOOKS
            if (ValidationLayoutTrial != null)
                open.IsOrdinaryWarmLayoutTrial = !fromRetry && !_startMinimized && _hostEventsWired && _hardCloseRevision != 0;
#endif
            _routeBeforeTrayOpen = _dashboardRoute.CommittedRoute;
            _trayOpen = open;
            _trayRetryTarget = null;
            _dashboardLoadFailed = false;
            ArmTrayDeadlines(open);
            if (fromRetry) HideDashboardStatusState();
            SetOpeningTrayFeedback(true);
            TraceTrayPresentation("requested", target);
        }

        bool Healthy() => open != null && OwnsTrayOpen(open) && !_dashboardLoadFailed;
        try
        {
            await _webViewTray.OpenHardTrayAsync(!fromRetry, Install, Healthy);
        }
        catch (Exception ex) when (open != null && OwnsTrayOpen(open))
        {
            Logger.Error("Dashboard tray initialization failed", ex);
            FailTrayOpen(open);
        }
        catch (Exception) when (open == null || !OwnsTrayOpen(open)) { }
    }

    private void ArmTrayDeadlines(DashboardTrayPresentation open)
        => _ = open.StartDeadlines(() => ShowSlowTrayOpen(open), () => FailTrayOpen(open, timedOut: true));

    private void ShowSlowTrayOpen(DashboardTrayPresentation open)
    {
        if (!OwnsTrayOpen(open) || _dashboardLoadFailed || !HasVisibleResourceSurface) return;
        if (open.Expired) { FailTrayOpen(open, timedOut: true); return; }
        // Never obscure a router that's already on screen while the requested controls finish loading.
        if (WebView?.IsVisible == true) return;
        DashboardTrayWait.Text = _app.Loc.T("Tray_OpeningDashboard");
        DashboardTrayWait.Visibility = Visibility.Visible;
        TraceTrayPresentation("slow", open.Target);
    }

    private void RequestTrayReveal(CoreWebView2 core)
    {
        var open = _trayOpen;
        if (open == null || !OwnsTrayOpen(open) || _dashboardLoadFailed || !_webViewReady || !_webViewVisible ||
            !HasVisibleResourceSurface || WebView?.IsVisible != true || !IsDashboardRouterMounted ||
            !_webViewLifecycleBinding.IsCurrent(core) || !_dashboardMount.CanReceiveCheckpoints ||
            _dashboardMount.CurrentNavigation is not { } navigation ||
            !open.TryArm(core, navigation, out string token)) return;
        try
        {
            bool openScheduler = open.TakeSchedulerRedirect() || _dashboardRoute.SchedulerPending;
            core.PostWebMessageAsJson(Bridge.BridgeRpc.FormatEvent("dashboardPrepareReveal", new { token, route = open.Target, openScheduler }));
            if (openScheduler) _dashboardRoute.MarkSchedulerPosted();
        }
        catch (Exception ex) { Logger.Warn("Dashboard reveal request not delivered: " + ex.Message); }
    }

    private void OnTrayMessage(CoreWebView2 core, string source, string? liveSource, string json, bool selection)
    {
        var open = _trayOpen;
        if (open == null || !OwnsTrayOpen(open) || _dashboardLoadFailed || !IsDashboardRouterMounted ||
            !_webViewLifecycleBinding.IsCurrent(core) || !_dashboardMount.CanReceiveCheckpoints ||
            !DashboardRouteSession.IsDashboardDocument(source) || !DashboardRouteSession.IsDashboardDocument(liveSource) ||
            _dashboardMount.CurrentNavigation is not { } navigation) return;
        if (selection)
        {
            if (open.TrySelect(core, navigation, _dashboardRoute, json)) RequestTrayReveal(core);
            return;
        }
        if (!open.Accept(core, navigation, _dashboardRoute.CommittedRoute, json, out string actual)) return;

        // Never publish the initial host state (or dispose on failure) inside a WebView2 message callback.
        // Another explicit route, process exit, hard close or new document may win this dispatcher turn.
        Dispatcher.BeginInvoke(() =>
        {
            bool Current() => OwnsTrayOpen(open) && !_dashboardLoadFailed && _webViewVisible && HasVisibleResourceSurface &&
                WebView?.IsVisible == true && IsDashboardRouterMounted && _dashboardMount.CanReceiveCheckpoints &&
                _webViewLifecycleBinding.IsCurrent(core) && _dashboardMount.IsCurrentNavigation(navigation) &&
                open.Accept(core, navigation, _dashboardRoute.CommittedRoute, json, out _);
            if (!Current()) return;
            TraceTrayPresentation("ready", actual);
            if (!Current()) return;
            try
            {
                if (_webViewTray.TryCompleteHardOpen(open.Epoch, Current)) EndTrayPresentation();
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
            if (IsVisible && !HasVisibleResourceSurface) { open.PauseDeadlines(); return; }
            TraceTrayPresentation("timeout", open.Target);
            if (!OwnsTrayOpen(open)) return;
            if (IsVisible && !HasVisibleResourceSurface) { open.PauseDeadlines(); return; }
            Logger.Warn("Dashboard tray-open deadline expired; waiting for manual retry.");
        }
        _trayRetryTarget = open.Target;
        _dashboardRoute.Park(_routeBeforeTrayOpen);
        EndTrayPresentation();
        // Revoke native Ensure, recovery and every queued message; a manual retry gets a new generation.
        _webViewTray.AbortHardOpen(open.Epoch);
        if (_trayRetryTarget == null || _exiting || _runtimeStopped != 0) return;
        ShowDashboardErrorState();
        if (!IsVisible && _trayRetryTarget != null) ShowWindowShell(); // Only if showing the owner itself failed.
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
                // H.NotifyIcon reopens the ICO by URI; qualify the assembly even when WPF is hosted.
                _openingTrayIcon ??= new BitmapImage(new Uri(
                    "pack://application:,,,/VoltManager;component/Assets/voltmanager-opening.ico", UriKind.Absolute));
                TrayIcon.IconSource = _openingTrayIcon;
            }
            else if (_normalTrayIcon != null) TrayIcon.IconSource = _normalTrayIcon;
        }
        catch (Exception ex) { Logger.Warn("Tray opening indicator was unavailable: " + ex.Message); }
    }
}

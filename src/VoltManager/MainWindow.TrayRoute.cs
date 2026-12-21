using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using VoltManager.Services;

namespace VoltManager;

public partial class MainWindow
{
    private readonly DashboardRouteSession _dashboardRoute = new();

    private bool IsDashboardRouterMounted => _dashboardRoute.Mounted;

#if VOLTMANAGER_VALIDATION_HOOKS
    // Read existing router/watchdog state; no extra WebView event handlers, script or production code.
    internal ulong? ValidationOverviewNavigation(CoreWebView2 core) =>
        !_exiting && _runtimeStopped == 0 && !_dashboardLoadFailed && _controllerLifetime is { IsCancellationRequested: false } &&
        _webViewLifecycleBinding.IsCurrent(core) && _dashboardMount.CanReceiveCheckpoints && _dashboardRoute.Mounted &&
        _dashboardRoute.CommittedRoute == "overview" ? _dashboardMount.CurrentNavigation : null;
#endif

    private string GetDashboardDocumentUri() => _dashboardRoute.DocumentUri(AppDocumentVersion, _trayOpen?.Target);

    private void AttachDashboardRoute(CoreWebView2 core)
    {
        _dashboardRoute.ResetDocument();
        core.ContentLoading += OnDashboardDocumentChanging;
        if (_bridge != null) _bridge.DashboardRouteCheckpoint += OnDashboardRouteCheckpoint;
    }

    private void DetachDashboardRoute(CoreWebView2 core)
    {
        _dashboardRoute.ResetDocument();
        if (_bridge != null) _bridge.DashboardRouteCheckpoint -= OnDashboardRouteCheckpoint;
        core.ContentLoading -= OnDashboardDocumentChanging;
    }

    private void OnDashboardDocumentChanging(object? sender, CoreWebView2ContentLoadingEventArgs args)
    {
        // Not fired for fragment or same-document history changes.
        if (!_webViewLifecycleBinding.IsCurrent(sender) || !_dashboardMount.IsCurrentNavigation(args.NavigationId)) return;
        _dashboardRoute.ResetDocument();
        _bridge?.ResetDashboardLauncherDocument();
        if (!args.IsErrorPage) _dashboardMount.ContentLoading(args.NavigationId);
    }

    private void OnDashboardRouteCheckpoint(object? sender, string source, string json)
    {
        if (_exiting || _runtimeStopped != 0 || _dashboardLoadFailed || !_dashboardMount.CanReceiveCheckpoints ||
            sender is not CoreWebView2 core ||
            !_webViewLifecycleBinding.IsCurrent(core)) return;
        string? liveSource;
        try { liveSource = core.Source; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { return; }
        bool selection = json.StartsWith(DashboardRouteSession.JsonPrefix + "select:", StringComparison.Ordinal);
        if (selection || json.StartsWith(DashboardRouteSession.JsonPrefix + "ready:", StringComparison.Ordinal))
        {
            OnTrayMessage(core, source, liveSource, json, selection);
            return;
        }
        bool wasMounted = _dashboardRoute.Mounted;
        if (!_dashboardRoute.Accept(core, _webViewLifecycleBinding.Current, source, liveSource, json)) return;

#if VOLTMANAGER_VALIDATION_HOOKS
        if (_restoreTrial != null && _dashboardRoute.CommittedRoute != "overview")
            _restoreTrial("other-route", null, core);
#endif
        if (!wasMounted) OnDashboardRouterMounted(core);
        if (_trayOpen == null && _dashboardRoute.SchedulerPending) SendSchedulerIntent(core);
        RequestTrayReveal(core);
    }

    partial void OnDashboardRouterMounted(CoreWebView2 core);

    internal void ShowSchedulerFromTray()
    {
        // Record before showing: the new WebView may not exist yet, or may already be navigating.
        _dashboardRoute.RequestScheduler();
        _trayOpen?.RequestScheduler(mounted: _dashboardRoute.Mounted);
        if (_trayRetryTarget != null) _trayRetryTarget = DashboardRouteSession.Scheduler;
        ShowFromTray();
        if (_dashboardRoute.Mounted && _dashboardMount.CanReceiveCheckpoints && _webViewLifecycleBinding.Current is { } core)
        {
            if (_trayOpen == null && _dashboardRoute.SchedulerPending) SendSchedulerIntent(core);
            RequestTrayReveal(core);
        }
    }

    private void SendSchedulerIntent(CoreWebView2 core)
    {
        if (!_dashboardRoute.SchedulerPending || _dashboardRoute.SchedulerPosted || _trayOpen != null ||
            _exiting || _runtimeStopped != 0 || _dashboardLoadFailed || _webViewTray.PresentingResident ||
            !_webViewVisible || !HasVisibleResourceSurface || WebView?.IsVisible != true ||
            !_dashboardRoute.Mounted || !_dashboardMount.CanReceiveCheckpoints || !_webViewLifecycleBinding.IsCurrent(core)) return;
        try
        {
            if (!DashboardRouteSession.IsDashboardDocument(core.Source)) return;
            core.PostWebMessageAsJson("""{"event":"dashboardOpenScheduler","data":{}}""");
            _dashboardRoute.MarkSchedulerPosted();
        }
        catch (Exception ex)
        {
            // Keep the intent until a live router acknowledges it; the next document can consume it at boot.
            Logger.Warn("Dashboard scheduler route not delivered: " + ex.Message);
        }
    }
}

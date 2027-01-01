using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Features.Gaming;
using VoltManager.Host;
using VoltManager.Shell.Validation;
using VoltManager.WebView;
using Media = System.Windows.Media;

namespace VoltManager.Shell;

public partial class MainWindow
{
    private Task<CoreWebView2Environment>? _webViewEnvironment;
    internal WebView2? WebView { get; private set; }
    private Task<CoreWebView2Environment>? _failedDashboardEnvironment;
    private CancellationTokenSource? _controllerLifetime;
    private long _dashboardRevision;
    private HostBridge? _bridge;
    private bool _hostEventsWired;
    private bool _webViewReady;
    private readonly WebViewNavigationReadiness<CoreWebView2> _navigationReady = new();
    private AsyncSingleFlight _webViewInitialization = new();
    private readonly DashboardMountWatchdog _dashboardMount = new();
    private bool _dashboardLoadFailed;
    private DashboardNavigationGuard _dashboardNavigationGuard = new();
    private readonly WebViewLifecycleBinding<CoreWebView2> _webViewLifecycleBinding;
    private readonly SlidingFailureWindow _gpuFailureWindow = new(3, TimeSpan.FromMinutes(10));
    // Stable document version for HTTP/V8 code cache across tray reopens (not wall-clock).
    private static readonly string AppDocumentVersion =
        typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    private readonly Stopwatch _navStopwatch = new();
    private readonly TaskCompletionSource _initialDashboardNavigation =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task InitialDashboardNavigation => _initialDashboardNavigation.Task;

    private bool IsCurrentDashboard(WebView2 control, CancellationToken epoch)
        => !epoch.IsCancellationRequested && !_exiting && _runtimeStopped == 0 && ReferenceEquals(WebView, control);

    private Task EnsureWebViewAsync(CancellationToken epoch)
    {
        epoch.ThrowIfCancellationRequested();
        // A visibility notification must not recreate a failed controller before an explicit Retry.
        if (_dashboardLoadFailed || (_webViewReady && _webViewLifecycleBinding.Current != null)) return Task.CompletedTask;
        return _webViewInitialization.Run(() => InitWebViewAsync(epoch));
    }

    private WebView2 CreateDashboardControl(CancellationToken epoch)
    {
        var color = _app.Theme.CurrentPalette.Background;
        var control = new WebView2
        {
            Visibility = Visibility.Hidden,
            DefaultBackgroundColor = Drawing.Color.FromArgb(color.R, color.G, color.B)
        };
        _controllerLifetime = CancellationTokenSource.CreateLinkedTokenSource(epoch);
        WebView = control;
        control.CoreWebView2InitializationCompleted += OnThemeBootstrapCoreInitialized;
        // A controller created hidden can stay unpainted until its bounds change: resize it once per reveal.
        // ponytail: fixed delay, not a paint confirmation; use a real frame signal if a blank reveal recurs.
        control.IsVisibleChanged += async (_, _) =>
        {
            if (!control.IsVisible) return;
            control.Margin = new Thickness(0, 0, 0, 1);
            await Task.Delay(100);
            control.Margin = default;
        };
        RootGrid.Children.Insert(0, control);
        if (_trayOpen is { } open) TraceTrayPresentation("attached", open.Target);
        return control;
    }

    private async Task InitWebViewAsync(CancellationToken epoch)
    {
        epoch.ThrowIfCancellationRequested();
        if (WebView != null && _controllerLifetime == null) ReleaseDashboardControl();
        WebView2 control = WebView ?? CreateDashboardControl(epoch);
        if (!IsCurrentDashboard(control, epoch) || _controllerLifetime is not { } owned) return;
        CancellationToken lifetime = owned.Token;
        StartupValidationProbe.Mark("webview_environment_requested");
        // Never replace a healthy shared environment merely because this window closed or reopened.
        var environmentTask = _webViewEnvironment ??= _failedDashboardEnvironment is { } failed
            ? _app.RecoverWebViewEnvironment(failed) : _app.WebViewEnvironment;
        try
        {
            var environment = await environmentTask.WaitAsync(lifetime);
            if (!IsCurrentDashboard(control, lifetime)) return;
            StartupValidationProbe.Mark("webview_environment_ready");
            await WebViewDiskCacheMaintenance.InitializeDefaultControllerAsync(control, environment, lifetime);
            if (!IsCurrentDashboard(control, lifetime)) return;
            StartupValidationProbe.Mark("webview_core_ready");
            bool ready = await WireWebViewCoreAsync(control, !_hostEventsWired, lifetime);
            if (!IsCurrentDashboard(control, lifetime) || !ready) return;
            _webViewReady = true;
            _failedDashboardEnvironment = null;
            if (_webViewLifecycleBinding.Current is { } core) RequestTrayReveal(core);
        }
        catch (Exception) when (!IsCurrentDashboard(control, lifetime)) { /* retired while awaiting native work */ }
        catch
        {
            // A created environment can go stale while the app sits in the tray (for example
            // after a WebView2 Runtime update). Reusing it would fail every retry until restart.
            _failedDashboardEnvironment = environmentTask;
            Logger.Warn("Dashboard controller initialization failed; the next attempt uses a new WebView2 environment.");
            ReleaseDashboardControl();
            throw;
        }
    }

    /// <summary>
    /// Binds CoreWebView2 + HostBridge. App-level event subscriptions run once
    /// (firstBoot); recovery after BrowserProcessExited only re-binds the WebView.
    /// </summary>
    private async Task<bool> WireWebViewCoreAsync(WebView2 control, bool firstBoot, CancellationToken epoch)
    {
        var core = control.CoreWebView2
            ?? throw new InvalidOperationException("CoreWebView2 not ready");
        WebViewHostSetup.Configure(core);
        // Local dashboard: no form autofill state / password store to keep around.
        try { core.Settings.IsGeneralAutofillEnabled = false; } catch { /* older runtime */ }
        try { core.Settings.IsPasswordAutosaveEnabled = false; } catch { /* older runtime */ }
        _lastMemoryUsageTargetLevel = null;

        _bridge?.Dispose();
        _bridge = new HostBridge(control, _app.Hardware, _app.Power, _app.Settings, _app.Updates,
            _app.AutoStart, _app.Monitor, _app, dashboardUpdates: _manualUpdates.Handler);
        _bridge.Attach();
        _bridge.SetSurfaceVisible(_webViewVisible);
        // Queued, not inline: the requesting RPC must finish and reply before
        // ExitApp disposes the bridge it is still running on.
        _bridge.ExitRequested += RequestExitFromBridge;
        _bridge.MinimizeToTrayRequested += () =>
        {
            long request = _presentation.OpenIntentRevision;
            // Do not dispose the controller from inside its own RPC callback. The
            // queued request also loses authority to a later open or replacement.
            Dispatcher.BeginInvoke(() =>
            {
                if (request == _presentation.OpenIntentRevision && IsCurrentDashboard(control, epoch) &&
                    _webViewLifecycleBinding.IsCurrent(core))
                    HideToTray();
            });
        };
        _bridge.GamingModeRequested += _gamingMode.SetFromBridgeAsync;
        _bridge.GamingModeStateRequested += _gamingMode.GetState;
        _bridge.FreshStateRequested += PublishFreshAdaptiveStateAfterResume;

        if (firstBoot) WireAppDashboardEventsOnce();

        _webViewLifecycleBinding.Attach(core);
        AttachStartupProbe(core);

        if (!_webViewLifecycleBinding.IsCurrent(core) ||
            !await _navigationReady.WaitAsync(core, () => _app.PrepareWebViewCacheAsync(control), epoch) ||
            !IsCurrentDashboard(control, epoch) || !_webViewLifecycleBinding.IsCurrent(core)) return false;
        NavigateToAppDocument(core);
        return _webViewLifecycleBinding.IsCurrent(core);
    }

    // These are window-lifetime subscriptions. Keep them out of the controller
    // initializer so their targets can never capture its control, bridge or token.
    private void WireAppDashboardEventsOnce()
    {
        _app.Monitor.MetricsUpdated += OnMetricsUpdated;
        _app.PowerRequests.ActivePlanChanged += p => _bridge?.PushEvent(BridgeEventNames.ActivePlanChanged, new { plan = p?.PlanId, guid = p?.Guid, name = p?.Name });
        _app.Settings.SnapshotChanged += s => _bridge?.PushEvent(BridgeEventNames.AutomationStateChanged, new { masterEnabled = s.MasterAutomationEnabled, @override = s.Override });
        _app.PowerRequests.ManualOverrideChanged += o =>
        {
            _bridge?.PushEvent(BridgeEventNames.ManualOverrideChanged, new { @override = o });
            if (!GamingModeController.IsPerformanceOverride(o, DateTime.UtcNow))
                _gamingMode.StopReminder();
            _gamingMode.PushState();
        };
        _app.Awake.StateChanged += s => _bridge?.PushEvent(BridgeEventNames.KeepAwakeChanged, s);
        _app.PowerSourcePlans.StateChanged += s => _bridge?.PushEvent(BridgeEventNames.PowerSourcePlanChanged, s);
        _app.ScheduledPowerActions.StateChanged += state =>
        {
            _bridge?.PushEvent(BridgeEventNames.ScheduledPowerActionChanged, state);
            Dispatcher.BeginInvoke(() => RefreshScheduledPowerTrayState(state));
        };
        _hostEventsWired = true;
    }

    private void AttachWebViewLifecycle(CoreWebView2 core)
    {
        core.ProcessFailed += OnWebViewProcessFailed;
        core.NavigationCompleted += OnWebViewNavigationCompleted;
        core.NavigationStarting += OnWebViewNavigationStarting;
        core.NewWindowRequested += OnWebViewNewWindowRequested;
        AttachDashboardRoute(core);
        AttachAdaptiveNavigationCore(core);
    }

    private void DetachWebViewLifecycle(CoreWebView2 core)
    {
        DetachDashboardRoute(core);
        core.ProcessFailed -= OnWebViewProcessFailed;
        core.NavigationCompleted -= OnWebViewNavigationCompleted;
        core.NavigationStarting -= OnWebViewNavigationStarting;
        core.NewWindowRequested -= OnWebViewNewWindowRequested;
    }

    private void OnWebViewNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!_webViewLifecycleBinding.IsCurrent(sender)) { e.Cancel = true; return; }
        if (WebViewNavigationPolicy.IsAllowedTopLevelUri(e.Uri))
        {
            if (e.Cancel) return; // A gated theme bootstrap will replay with its own navigation ID.
            _trayOpen?.ResetDocument();
            bool dashboard = DashboardRouteSession.IsDashboardDocument(e.Uri);
            _dashboardMount.Reset(e.NavigationId, dashboard);
            if (dashboard) _dashboardNavigationGuard.BeginAppNavigation();
            _webViewTray.NotifyDashboardNavigationStarted(sender!, e.NavigationId);
            // Its visibility baseline belongs to this document, not to the later idle replay.
            _adaptiveNavigationStart = (e.NavigationId, _adaptiveSurfaceEpoch);
            return;
        }
        e.Cancel = true;
        if (WebViewNavigationPolicy.IsExternalHttpUri(e.Uri))
            WebViewNavigationPolicy.OpenExternal(e.Uri);
    }

    private void OnWebViewNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Never let a popup replace the app document; only external links leave the app.
        e.Handled = true;
        if (!_webViewLifecycleBinding.IsCurrent(sender)) return;
        if (WebViewNavigationPolicy.IsExternalHttpUri(e.Uri))
            WebViewNavigationPolicy.OpenExternal(e.Uri);
    }

    private void OnWebViewNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (sender is not CoreWebView2 core || !_webViewLifecycleBinding.IsCurrent(sender)) return;
        bool failure = _dashboardNavigationGuard.IsFailure(args.NavigationId, args.IsSuccess,
            args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled);
        if (!_dashboardMount.IsCurrentNavigation(args.NavigationId)) return; // Superseded completion on the same core.
        if (!args.IsSuccess)
        {
            if (!failure) return;
            Logger.Warn($"Dashboard navigation failed: {args.WebErrorStatus}, HTTP {args.HttpStatusCode}, id {args.NavigationId}");
            _dashboardNavigationGuard.EndAppNavigation();
            ShowDashboardErrorState();
            return;
        }

        _webViewTray.NotifyNavigationSucceeded();
        _ = _updateReady.NotifyNavigationCompletedAsync(
            core,
            args.NavigationId,
            args.IsSuccess,
            () => core.Source,
            (script, epoch) => core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                System.Text.Json.JsonSerializer.Serialize(new { expression = script, awaitPromise = true, returnByValue = true })).WaitAsync(epoch));
        string src = core.Source ?? "";
        if (!src.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
        {
            _dashboardNavigationGuard.EndAppNavigation();
            if (IsDashboardRouterMounted && !_dashboardLoadFailed && _trayOpen == null) HideDashboardStatusState();
            else if (_trayOpen == null && !_dashboardLoadFailed && DashboardRouteSession.IsDashboardDocument(src) &&
                _controllerLifetime is { IsCancellationRequested: false } lifetime)
                _ = _dashboardMount.OnNavigationSucceededAsync(args.NavigationId, lifetime.Token, OnDashboardMountTimedOut);
            if (_navStopwatch.IsRunning)
            {
                Logger.Info($"NavigationCompleted in {_navStopwatch.ElapsedMilliseconds}ms (source={src})");
                _navStopwatch.Reset();
            }
            StartupValidationProbe.Mark("navigation_completed");
            _ = StartStartupProbeAsync(core);
            _initialDashboardNavigation.TrySetResult();
        }

        if (_justUpdated)
            _ = _autoUpdates.PushUpdatedToastAsync(
                () => _webViewTray.TryGetActiveEpoch(out var epoch) ? epoch : null,
                () => _webViewLifecycleBinding.IsCurrent(core),
                payload => _bridge?.PushEvent(BridgeEventNames.AppUpdated, payload));
    }

    private void NavigateToAppDocument(CoreWebView2 core)
    {
        if (!_webViewLifecycleBinding.IsCurrent(core) || !_navigationReady.CanNavigate(core)) return;
        _dashboardMount.Reset(); // Revoke the old document before even a queued Retry navigation can start.
        _dashboardNavigationGuard.BeginAppNavigation();
        StartupValidationProbe.Mark("navigation_started");
        _navStopwatch.Restart();
        core.Navigate(GetDashboardDocumentUri());
    }

    // The local router emits this only after real controls (including a restored route)
    // have mounted. A navigation success or a bare controller is not a painted dashboard.
    partial void OnDashboardRouterMounted(CoreWebView2 core)
    {
        if (!_webViewLifecycleBinding.IsCurrent(core) || _dashboardLoadFailed ||
            _controllerLifetime is not { IsCancellationRequested: false }) return;
        _dashboardMount.Mounted(); // A soft-occluded but mounted document is healthy too.
        if (_dashboardMount.CurrentNavigation is { } navigation)
            _webViewTray.NotifyDashboardMounted(core, navigation);
        if (!_webViewVisible || !HasVisibleResourceSurface || WebView is not { } control) return;
        control.Visibility = Visibility.Visible;
        // A visible child is necessary for the new native surface, not a confirmation of paint.
        if (_trayOpen != null) { DashboardTrayWait.Visibility = Visibility.Collapsed; return; }
        if (_dashboardLoadFailed || !_webViewLifecycleBinding.IsCurrent(core)) return;
        HideDashboardStatusState();
    }

    private void OnDashboardMountTimedOut()
    {
        if (_exiting || _runtimeStopped != 0 || _dashboardLoadFailed || IsDashboardRouterMounted ||
            !_webViewTray.TryGetActiveEpoch(out _) || _controllerLifetime is not { IsCancellationRequested: false }) return;
        Logger.Warn("Dashboard HTML loaded but its router did not mount; waiting for manual retry.");
        ShowDashboardErrorState();
        // The failed document may still post a late mount. Drop it rather than reuse it for Retry.
        ReleaseDashboardControl();
    }

    private void OnWebViewProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (_runtimeStopped != 0 || !_webViewLifecycleBinding.IsCurrent(sender)) return;
        Logger.Warn($"WebView2 process failed: {e.ProcessFailedKind} (reason: {e.Reason})");
        WebViewProcessFailureAction action = WebViewProcessFailureClassifier.Classify(e.ProcessFailedKind, e.Reason);
        if (_webViewTray.IsParked && action != WebViewProcessFailureAction.LogOnly)
        {
            // Best-effort sleep can look unresponsive. Never launch while parked; the
            // next explicit open must prove that the local renderer still replies.
            if (action == WebViewProcessFailureAction.ReloadRendererOnce) return;
            if (action == WebViewProcessFailureAction.RecoverBrowser) _failedDashboardEnvironment = _webViewEnvironment;
            RetireDashboardCore(); // Invalidate immediately; don't dispose inside the native callback.
            Dispatcher.BeginInvoke(() => _webViewTray.DiscardParkedDashboard(sender!));
            return; // A deliberate open, not a hidden process event, may build a replacement.
        }
        switch (action)
        {
            case WebViewProcessFailureAction.RecoverBrowser:
                // Also revoke a replacement that exits while the shared recovery is still pending.
                _failedDashboardEnvironment = _webViewEnvironment;
                RetireDashboardCore();
                _ = _webViewTray.HandleProcessFailureAsync(WebViewFailureKind.BrowserProcessExited);
                break;
            case WebViewProcessFailureAction.ReloadRenderer:
                _ = _webViewTray.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
                break;
            case WebViewProcessFailureAction.ReloadRendererOnce:
                _ = _webViewTray.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
                break;
            case WebViewProcessFailureAction.LogOnly:
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.GpuProcessExited)
                {
                    FailureWindowObservation observation = _gpuFailureWindow.Record();
                    if (observation.ThresholdReachedNow)
                    {
                        WebViewSoftwareRendererFallback.Request();
                        Logger.Error(
                            $"WebView2 GPU process exited {observation.Count} times within 10 minutes; " +
                            "SwiftShader fallback will be used on the next browser environment creation.");
                    }
                }
                break;
        }
    }

    private void RetireDashboardCore()
    {
        _trayOpen?.ResetDocument();
        _dashboardMount.Reset();
        ++_dashboardRevision;
        var lifetime = _controllerLifetime;
        _controllerLifetime = null;
        _webViewReady = false;
        _dashboardNavigationGuard = new();
        _navStopwatch.Reset();
        _navigationReady.Reset();
        _webViewLifecycleBinding.Detach();
        DetachAdaptiveNavigationCore();
        DetachThemeBootstrapCore();
        DetachStartupProbe();
        _updateReady.ClearActiveCore();
        _lastMemoryUsageTargetLevel = null;
        var retiredBridge = _bridge;
        _bridge = null;
        try { retiredBridge?.Dispose(); }
        finally
        {
            lifetime?.Cancel();
            lifetime?.Dispose();
        }
    }

    private void ReleaseDashboardControl()
    {
        WebView2? retired = WebView;
        WebView = null; // No event/continuation may claim this control from now on.
        _webViewEnvironment = null;
        _webViewInitialization = new(); // A retired native Ensure need never complete.
        try { RetireDashboardCore(); }
        finally
        {
            if (retired != null)
            {
                try
                {
                    retired.CoreWebView2InitializationCompleted -= OnThemeBootstrapCoreInitialized;
                    RootGrid.Children.Remove(retired);
                }
                finally
                {
                    try
                    {
                        retired.Dispose();
                    }
                    catch (Exception ex) { Logger.Warn("Dashboard controller disposal failed: " + ex.Message); }
                }
            }
        }
    }

    private async Task RecoverWebViewBrowserAsync(CancellationToken epoch)
    {
        // Leave the ProcessFailed COM callback before closing its controller. If the
        // user parks the dashboard first, no replacement or environment is requested.
        await System.Windows.Threading.Dispatcher.Yield();
        epoch.ThrowIfCancellationRequested();
        ReleaseDashboardControl();
        await EnsureWebViewAsync(epoch);
        epoch.ThrowIfCancellationRequested();
        if (!_webViewReady)
            throw new InvalidOperationException("Replacement dashboard browser exited before navigation.");
        if (WebView is { } replacement)
            replacement.Visibility = _webViewVisible && IsDashboardRouterMounted && !_dashboardLoadFailed ? Visibility.Visible : Visibility.Hidden;
    }
}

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
using VoltManager.Host;
using VoltManager.WebView;
using Media = System.Windows.Media;

namespace VoltManager.Shell;

public partial class MainWindow
{
    private readonly WebViewTrayCoordinator _webViewTray;

    private sealed class DashboardSurface : IDashboardSurface
    {
        private readonly MainWindow _owner;

        public DashboardSurface(MainWindow owner) => _owner = owner;

        public bool OwnerVisible => _owner.HasVisibleResourceSurface;
        public object? CurrentDashboard => _owner._webViewLifecycleBinding.Current;
        public bool DashboardReady => _owner._webViewReady && _owner._webViewLifecycleBinding.Current != null;
        public object? MountedDashboard => DashboardReady && !_owner._exiting && _owner._runtimeStopped == 0 &&
            _owner._controllerLifetime is { IsCancellationRequested: false } && !_owner._dashboardLoadFailed &&
            _owner._trayOpen == null && _owner._trayRetryTarget == null && _owner.IsDashboardRouterMounted &&
            _owner._dashboardMount.CanReceiveCheckpoints && !_owner._dashboardNavigationGuard.IsAppNavigationPending
                ? _owner._webViewLifecycleBinding.Current : null;
        public void ReleaseDashboard() => Run(_owner.ReleaseDashboardControl);

        public void HideWindow() => Run(() =>
        {
            _owner._lastVisibleWindowState = MainWindowStatePolicy.RememberVisibleState(
                _owner.WindowState,
                _owner._lastVisibleWindowState);
            long closeIntent = _owner._explicitOpenRevision;
            _owner.Hide();
            if (closeIntent == _owner._explicitOpenRevision && !_owner.IsVisible) _owner.ShowInTaskbar = false;
        });

        public void ShowAndActivateWindow() => Run(_owner.ShowWindowShell);

        public Task EnsureWebViewAsync(CancellationToken cancellationToken)
            => RunAsync(() => _owner.EnsureWebViewAsync(cancellationToken));

        public void SetWebViewVisible(bool visible) => Run(() =>
        {
            // The bridge does not publish to a hidden surface. Record a gap once at that
            // boundary; focus changes and initial navigation do not count as restores.
            if (_owner._webViewVisible && !visible)
            {
                ++_owner._adaptiveSurfaceEpoch;
                // Deliver the existing no-polling/no-metrics budget before closing the bridge.
                // This stops elective dashboard work even if Chromium declines suspension.
                if (_owner._webViewTray.IsParked)
                    _owner.PushAdaptiveResourceProfile(_owner._app.ResourcePressure.Current, visibleOverride: false);
            }
            _owner._webViewVisible = visible;
            if (!visible) _owner._dashboardRoute.ResetSchedulerDelivery();
            _owner._bridge?.SetSurfaceVisible(visible);
            if (_owner.WebView is { } control)
                control.Visibility = visible && _owner.IsDashboardRouterMounted && !_owner._dashboardLoadFailed
                    ? Visibility.Visible : Visibility.Hidden;
            if (visible && _owner.IsDashboardRouterMounted && !_owner._dashboardLoadFailed)
            {
                if (_owner._trayOpen == null) _owner.HideDashboardStatusState();
                else if (_owner._webViewLifecycleBinding.Current is { } core)
                {
                    _owner.DashboardTrayWait.Visibility = Visibility.Collapsed;
                    _owner.RequestTrayReveal(core);
                }
            }
        });

        public Task<bool> SuspendAsync(CancellationToken cancellationToken)
            => RunAsync(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                CoreWebView2? core = _owner._webViewLifecycleBinding.Current;
                if (core == null || _owner._webViewVisible) return false;
                _owner.ApplyWebViewMemoryUsageTarget(lowMemory: true);
                return await core.TrySuspendAsync().WaitAsync(cancellationToken);
            });

        public Task<bool> ProbeRendererAsync(object dashboard, CancellationToken cancellationToken)
            => RunAsync(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (dashboard is not CoreWebView2 core || !ReferenceEquals(core, MountedDashboard) ||
                    _owner._dashboardMount.CurrentNavigation is not { } navigation ||
                    !DashboardRouteSession.IsDashboardDocument(core.Source)) return false;

                // Only ask the local renderer whether its router booted. No DOM data, writes, or messages.
                string reply = await core.ExecuteScriptAsync("globalThis.__voltUiReorganizationLoaded === true")
                    .WaitAsync(cancellationToken);
                return reply == "true" && ReferenceEquals(core, MountedDashboard) &&
                    _owner._dashboardMount.IsCurrentNavigation(navigation);
            });

        public void Resume() => Run(() =>
        {
            if (_owner._exiting) return;
            _owner._webViewLifecycleBinding.Current?.Resume();
            _owner.SyncAdaptiveMemoryUsageTarget();
        });

        public void NavigateApp() => Run(() =>
        {
            if (!_owner._webViewVisible || _owner._exiting) return;
            CoreWebView2? core = _owner._webViewLifecycleBinding.Current;
            if (core != null && _owner._navigationReady.CanNavigate(core) &&
                _owner._dashboardNavigationGuard.CanStartAppNavigation(_owner._webViewReady, core.Source))
                _owner.NavigateToAppDocument(core);
        });

        public void ReplayPendingScheduler() => Run(() =>
        {
            if (_owner._webViewLifecycleBinding.Current is { } core) _owner.SendSchedulerIntent(core);
        });

        public void Reload() => Run(() =>
        {
            try
            {
                if (_owner._webViewLifecycleBinding.Current is { } core && _owner._navigationReady.CanNavigate(core))
                {
                    if (_owner._trayOpen != null) _owner.NavigateToAppDocument(core);
                    else
                    {
                        _owner._dashboardMount.Reset();
                        core.Reload();
                    }
                }
            }
            catch (Exception ex) { Logger.Error("WebView reload after crash failed", ex); }
        });

        public void ShowLoading()
            => Run(_owner.ShowDashboardLoadingState);

        public void ShowLoadError()
            => Run(_owner.ShowDashboardErrorState);

        public void ShowLoadError(Exception initializationFailure)
            => Run(() => _owner.ShowDashboardErrorState(ClassifyDashboardOpenFailure(initializationFailure)));

        public void ShowRendererRetry() => ShowRendererRetry(DashboardOpenFailure.Generic);

        public void ShowRendererRetry(Exception initializationFailure)
            => ShowRendererRetry(ClassifyDashboardOpenFailure(initializationFailure));

        private void ShowRendererRetry(DashboardOpenFailure failure) => Run(() =>
        {
            _owner._trayRetryTarget = _owner._dashboardRoute.RequestedRoute;
            _owner.ShowDashboardErrorState(failure);
        });

        public Task RecoverBrowserAsync(CancellationToken cancellationToken)
            => RunAsync(() => _owner.RecoverWebViewBrowserAsync(cancellationToken));

        public void PublishFreshState(bool newDocument = false) => Run(() =>
        {
            if (newDocument && _owner._adaptiveNavigationStart is { Id: > 0 } navigation)
            {
                _owner._publishedTrayNavigation = (_owner._dashboardRevision, navigation.Id);
                _owner.PublishFreshAdaptiveState(navigation.Epoch);
            }
            else _owner.PublishFreshAdaptiveStateAfterResume();
            _owner._app.RefreshHardwareSamplingDemand(requestFresh: true);
            if (ValidationEnvironment.IsActive && _owner.WebView?.Visibility == Visibility.Visible &&
                _owner._webViewLifecycleBinding.Current?.Source?.StartsWith(
                    "https://app.local/index.html", StringComparison.OrdinalIgnoreCase) == true)
                Logger.Info("Validation marker: dashboard restored and visible.");
        });

        private void Run(Action action)
        {
            if (_owner.Dispatcher.CheckAccess()) action();
            else _owner.Dispatcher.Invoke(action);
        }

        private Task RunAsync(Func<Task> action)
            => _owner.Dispatcher.CheckAccess()
                ? action()
                : _owner.Dispatcher.InvokeAsync(action).Task.Unwrap();

        private Task<T> RunAsync<T>(Func<Task<T>> action)
            => _owner.Dispatcher.CheckAccess()
                ? action()
                : _owner.Dispatcher.InvokeAsync(action).Task.Unwrap();
    }
}

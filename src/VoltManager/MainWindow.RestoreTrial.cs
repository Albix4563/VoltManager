#if VOLTMANAGER_VALIDATION_HOOKS
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Services;

namespace VoltManager;

public partial class MainWindow
{
    // Instance-local, installed only around the fixture's warm close and single mapped click.
    private Action<string, WebView2?, CoreWebView2?>? _restoreTrial;
    private bool _restoreLegacy, _restoreMapped;
    internal void ValidationRestoreTrial(bool legacy, Action<string, WebView2?, CoreWebView2?>? trace)
    {
        if (trace != null && (!ValidationEnvironment.IsActive || !ValidationEnvironment.SuppressPowerChanges ||
            ValidationEnvironment.RendererVariant != WebViewRendererVariant.HardwareDefault)) return;
        _restoreTrial = trace;
        _restoreLegacy = legacy && trace != null;
        _restoreMapped = false;
        _webViewTray.ValidationRestoreRequest = trace == null ? null :
            hasRequest => trace(hasRequest ? "hard-request" : "no-request", null, null);
    }

    private bool ValidationSelectLegacyRestore(bool mapped)
    {
        if (!mapped || _restoreTrial == null || _startMinimized || !_hostEventsWired || !_hasShownWindow ||
            _hardCloseRevision == 0 || WindowState == System.Windows.WindowState.Minimized ||
            _dashboardRoute.RequestedRoute != "overview" || _dashboardRoute.SchedulerPending || WebView != null ||
            _controllerLifetime != null || _trayRetryTarget != null || _trayOpen != null) return false;
        _restoreTrial(_restoreLegacy ? "legacy" : "modern", null, null);
        return _restoreLegacy;
    }

    internal CancellationToken? ValidationRestoreLifetime(CoreWebView2 core) =>
        _webViewLifecycleBinding.IsCurrent(core) ? _controllerLifetime?.Token : null;

    internal bool ValidationRestoreWrongRoute(CoreWebView2 core) => _webViewLifecycleBinding.IsCurrent(core) &&
        _dashboardMount.CanReceiveCheckpoints && IsDashboardRouterMounted && _dashboardRoute.CommittedRoute != "overview";

    internal ulong? ValidationRestoreDocument(CoreWebView2 core) => !_exiting && _runtimeStopped == 0 && !_dashboardLoadFailed &&
        _controllerLifetime is { IsCancellationRequested: false } && _webViewLifecycleBinding.IsCurrent(core) &&
        _dashboardMount.CanReceiveCheckpoints && IsDashboardRouterMounted ? _dashboardMount.CurrentNavigation : null;
}
#endif

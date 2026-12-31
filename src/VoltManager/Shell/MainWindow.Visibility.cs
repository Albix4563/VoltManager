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

internal enum DashboardOpenFailure
{
    Generic,
    MissingWebView2Runtime,
}

public partial class MainWindow
{
    private const string WebView2DownloadPage = "https://developer.microsoft.com/en-us/microsoft-edge/webview2/";
    private DashboardOpenFailure _dashboardOpenFailure;

    private void OnClosingToTray(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        if (_app.Settings.ReadSnapshot.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
        }
        else
        {
            _exiting = true;
            _app.ExitApp();
        }
    }

    private void HideToTray()
    {
        ++_explicitOpenRevision;
        ++_hardCloseRevision;
        _initialLaunchAllowed = false;
        _webViewTray.HideToTray(beforeHardHide: () =>
        {
            // Only interrupted/failed opens release the document and roll back their route.
            _dashboardRoute.Park(_routeBeforeTrayOpen);
            _trayRetryTarget = null;
            EndTrayPresentation();
            _dashboardLoadFailed = false;
            HideDashboardStatusState();
        });
    }

    public void ShowFromTray()
        => _ = ShowFromTrayWithFeedbackAsync();

    private async Task ShowFromTrayWithFeedbackAsync(bool activateWindow = true)
    {
        if (_exiting || _runtimeStopped != 0) return;
        if (activateWindow)
        {
            ++_explicitOpenRevision;
            if (_webViewTray.IsParked)
            {
                if (_webViewTray.TryShowParkedDashboard())
                    return; // The resident check owns visibility, state publication, and Scheduler replay.
                await OpenDashboardFromHardTrayAsync(_dashboardRoute.RequestedRoute);
                return;
            }
            if (_webViewTray.PresentingResident) return; // A reentrant click joins the in-progress show.
            if (_trayOpen != null)
            {
                // Duplicate tray/shortcut requests join the same request; a deliberate click
                // can restore an intentionally minimized owner, never an unsolicited ready/timeout.
                if (IsVisible && WindowState == WindowState.Minimized && !_dashboardLoadFailed)
                    await _webViewTray.ShowFromTrayAsync();
                return;
            }
            if (_trayRetryTarget != null)
            {
                if (!IsVisible || WindowState == WindowState.Minimized) ShowWindowShell();
                else if (!IsActive) Activate();
                return; // Retry, not repeated opens, authorizes the next controller.
            }
            if (!IsVisible && !_webViewTray.TryGetActiveEpoch(out _))
            {
                await OpenDashboardFromHardTrayAsync(_dashboardRoute.RequestedRoute);
                return;
            }
            if (IsVisible && WindowState != WindowState.Minimized && _webViewTray.TryGetActiveEpoch(out _))
            {
                if (!IsActive) Activate();
                return;
            }
        }
        Task restore = _webViewTray.ShowFromTrayAsync(activateWindow);
        if (!_webViewTray.TryGetActiveEpoch(out var epoch)) return;
        long revision = _dashboardRevision;
        long visibility = _webViewTray.VisibilityRevision, intent = _explicitOpenRevision;
        bool Current() => revision == _dashboardRevision && visibility == _webViewTray.VisibilityRevision &&
                          intent == _explicitOpenRevision && _webViewTray.CanPresent(epoch);
        try
        {
            if (!Current()) return;
            if (!_dashboardLoadFailed && (!_webViewReady || !IsDashboardRouterMounted))
                ShowDashboardLoadingState();
            await restore;
            if (Current() && IsDashboardRouterMounted && !_dashboardNavigationGuard.IsAppNavigationPending && !_dashboardLoadFailed)
                HideDashboardStatusState();
        }
        catch (Exception) when (!Current()) { }
        catch (Exception ex)
        {
            Logger.Error("Dashboard restore failed", ex);
            ShowDashboardErrorState(ClassifyDashboardOpenFailure(ex));
        }
    }

    private void ShowWindowShell()
    {
        if (_exiting || _runtimeStopped != 0) return;
        long beforeShow = _hardCloseRevision;
        var open = _trayOpen;
        bool Current() => !_exiting && _runtimeStopped == 0 && beforeShow == _hardCloseRevision &&
            (open == null || OwnsTrayOpen(open) && !_dashboardLoadFailed);
        WindowState targetState = MainWindowStatePolicy.GetRestoreFromTrayState(
            _hasShownWindow,
            !_hasShownWindow && _app.Settings.ReadSnapshot.StartMaximized,
            _lastVisibleWindowState);
        _hasShownWindow = true;
        _lastVisibleWindowState = targetState;
        WindowState = targetState;
        if (!Current()) return;
        ShowInTaskbar = true;
        if (!Current()) return;
        Show();
        if (Current() && IsVisible && WindowState != WindowState.Minimized && !IsActive) Activate();
    }

    private void ShowDashboardLoadingState()
    {
        if (_trayOpen != null) return; // The owner-first open already has bounded slow/error feedback.
        _dashboardLoadFailed = false;
        HideWebView2InstallAction();
        DashboardStatusMessage.Text = _app.Loc.T("Dashboard_Loading");
        DashboardLoadingIndicator.Visibility = Visibility.Visible;
        DashboardRetryButton.Visibility = Visibility.Collapsed;
        DashboardStatusPanel.Visibility = Visibility.Visible;
    }

    internal static DashboardOpenFailure ClassifyDashboardOpenFailure(Exception? failure)
        => failure is WebView2RuntimeNotFoundException
            ? DashboardOpenFailure.MissingWebView2Runtime
            : DashboardOpenFailure.Generic;

    private void ShowDashboardErrorState() => ShowDashboardErrorState(DashboardOpenFailure.Generic);

    private void ShowDashboardErrorState(DashboardOpenFailure failure)
    {
        if (_trayOpen is { } open)
        {
            // NavigationCompleted and ProcessFailed are COM callbacks. Reject messages immediately;
            // abort/dispose the controller on the dispatcher only if this request still owns it.
            _dashboardMount.Reset();
            _dashboardLoadFailed = true;
            Dispatcher.BeginInvoke(() => FailTrayOpen(open, failure: failure));
            return;
        }
        _dashboardMount.Reset();
        _dashboardLoadFailed = true;
        if (WebView is { } control) control.Visibility = Visibility.Hidden;
        _dashboardOpenFailure = failure;
        bool missing = failure == DashboardOpenFailure.MissingWebView2Runtime;
        DashboardStatusMessage.Text = _app.Loc.T(missing ? "Dashboard_WebView2Missing" : "Dashboard_OpenFailed");
        DashboardInstallWebView2Button.Content = _app.Loc.T("Dashboard_WebView2Download");
        DashboardInstallWebView2Button.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        DashboardRetryButton.Content = _app.Loc.T("Dashboard_Retry");
        DashboardLoadingIndicator.Visibility = Visibility.Collapsed;
        DashboardRetryButton.Visibility = Visibility.Visible;
        DashboardStatusPanel.Visibility = Visibility.Visible;
    }

    private void HideWebView2InstallAction()
    {
        _dashboardOpenFailure = DashboardOpenFailure.Generic;
        DashboardInstallWebView2Button.Visibility = Visibility.Collapsed;
    }

    private void HideDashboardStatusState()
    {
        HideWebView2InstallAction();
        DashboardStatusPanel.Visibility = Visibility.Collapsed;
        DashboardRetryButton.Visibility = Visibility.Collapsed;
    }

    private void DashboardInstallWebView2_Click(object sender, RoutedEventArgs e)
    {
        if (_dashboardOpenFailure != DashboardOpenFailure.MissingWebView2Runtime ||
            _exiting || _runtimeStopped != 0 || !IsVisible || WindowState == WindowState.Minimized ||
            _trayOpen != null || DashboardStatusPanel.Visibility != Visibility.Visible ||
            DashboardInstallWebView2Button.Visibility != Visibility.Visible) return;

        WebViewNavigationPolicy.OpenExternal(WebView2DownloadPage);
    }

    private async void DashboardRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_trayRetryTarget is { } target)
        {
            await OpenDashboardFromHardTrayAsync(target, fromRetry: true);
            return;
        }
        if (!_webViewTray.TryGetActiveEpoch(out var epoch) || !_webViewTray.CanPresent(epoch)) return;
        ShowDashboardLoadingState();
        try
        {
            if (_webViewReady && _webViewLifecycleBinding.Current is { } core)
            {
                _webViewTray.ArmManualReloadDeadline(epoch);
                NavigateToAppDocument(core);
                return;
            }

            await ShowFromTrayWithFeedbackAsync(activateWindow: false);
        }
        catch (Exception ex)
        {
            if (!_webViewTray.CanPresent(epoch)) return;
            Logger.Error("Dashboard retry failed", ex);
            ShowDashboardErrorState(ClassifyDashboardOpenFailure(ex));
        }
    }
}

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
using VoltManager.Bridge;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;
using Media = System.Windows.Media;

namespace VoltManager;

public partial class MainWindow
{
    private static readonly TimeSpan SlowRestoreFeedbackDelay = TimeSpan.FromMilliseconds(150);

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
                {
                    if (_webViewLifecycleBinding.Current is { } core) SendSchedulerIntent(core);
                    return; // No cold request, route change or loading panel for a resident document.
                }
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
        // A slow warm resume may need feedback too, but a delayed continuation
        // must never present or hide anything belonging to a later generation.
        try
        {
            if (!Current()) return;
            if (!_dashboardLoadFailed && (!_webViewReady || !IsDashboardRouterMounted))
                ShowDashboardLoadingState();
            else if (!restore.IsCompleted)
            {
                Task first = await Task.WhenAny(restore, Task.Delay(SlowRestoreFeedbackDelay, epoch));
                if (first != restore && !restore.IsCompleted && Current() && !_dashboardLoadFailed)
                    ShowDashboardLoadingState();
            }
            await restore;
            if (Current() && IsDashboardRouterMounted && !_dashboardNavigationGuard.IsAppNavigationPending && !_dashboardLoadFailed)
                HideDashboardStatusState();
        }
        catch (Exception) when (!Current()) { }
        catch (Exception ex)
        {
            Logger.Error("Dashboard restore failed", ex);
            ShowDashboardErrorState();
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
        DashboardStatusMessage.Text = _app.Loc.T("Dashboard_Loading");
        DashboardLoadingIndicator.Visibility = Visibility.Visible;
        DashboardRetryButton.Visibility = Visibility.Collapsed;
        DashboardStatusPanel.Visibility = Visibility.Visible;
    }

    private void ShowDashboardErrorState()
    {
        if (_trayOpen is { } open)
        {
            // NavigationCompleted and ProcessFailed are COM callbacks. Reject messages immediately;
            // abort/dispose the controller on the dispatcher only if this request still owns it.
            _dashboardMount.Reset();
            _dashboardLoadFailed = true;
            Dispatcher.BeginInvoke(() => FailTrayOpen(open));
            return;
        }
        _dashboardMount.Reset();
        _dashboardLoadFailed = true;
        if (WebView is { } control) control.Visibility = Visibility.Hidden;
        DashboardStatusMessage.Text = _app.Loc.T("Dashboard_OpenFailed");
        DashboardRetryButton.Content = _app.Loc.T("Dashboard_Retry");
        DashboardLoadingIndicator.Visibility = Visibility.Collapsed;
        DashboardRetryButton.Visibility = Visibility.Visible;
        DashboardStatusPanel.Visibility = Visibility.Visible;
    }

    private void HideDashboardStatusState()
    {
        DashboardStatusPanel.Visibility = Visibility.Collapsed;
        DashboardRetryButton.Visibility = Visibility.Collapsed;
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
                NavigateToAppDocument(core);
                return;
            }

            await ShowFromTrayWithFeedbackAsync(activateWindow: false);
        }
        catch (Exception ex)
        {
            if (!_webViewTray.CanPresent(epoch)) return;
            Logger.Error("Dashboard retry failed", ex);
            ShowDashboardErrorState();
        }
    }
}

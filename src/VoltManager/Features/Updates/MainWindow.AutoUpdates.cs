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
    private readonly UpdateLifecycleCoordinator _updateLifecycle;
    private bool _updatePromptOpen;
    private bool _startupToastDone;

    private async Task PushUpdatedToastAsync(CoreWebView2 core)
    {
        if (!_webViewTray.TryGetActiveEpoch(out var epoch)) return;
        try { await Task.Delay(TimeSpan.FromSeconds(2), epoch); }
        catch (OperationCanceledException) { return; }
        if (!_webViewLifecycleBinding.IsCurrent(core)) return;
        string ver = _app.Updates.CurrentVersion;
        _bridge?.PushEvent(BridgeEventNames.AppUpdated, new { version = ver });
    }

    private void InitializeAutoUpdateLifecycle() => _updateLifecycle.Start();

    private void OnCoordinatorUpdateAvailable(UpdateInfo info)
        => _ = Dispatcher.InvokeAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(info.DownloadUrl)) return;
            if (_app.Settings.ReadSnapshot.AutoUpdates is { Enabled: true, SilentInstallEnabled: true })
                await PrepareUpdateInstallAsync(info.DownloadUrl);
            else if (IsAppInForeground() && _bridge != null)
                _bridge.PushEvent(BridgeEventNames.UpdateAvailable, info);
            else
                await ShowBackgroundUpdatePromptAsync(info);
        });

    private void OnCoordinatorInstallRequested(VerifiedUpdateDownload download)
        => _ = Dispatcher.InvokeAsync(async () => await LaunchDownloadedInstallerAsync(download));

    private void OnHeavyAppActivityChangedForUpdates(HeavyAppDetectionState state)
    {
        _ = Dispatcher.InvokeAsync(async () =>
            await ResumeDeferredUpdateWorkAsync(state.Active));
    }

    private void ResumeDeferredUpdateWorkAfterProtectedSession(VoltManager.Performance.ResourcePressureState state)
    {
        _ = Dispatcher.InvokeAsync(async () =>
            await ResumeDeferredUpdateWorkAsync(state.ProtectedWorkloadActive));
    }

    private async Task ResumeDeferredUpdateWorkAsync(bool active)
    {
        try
        {
            await _app.UpdateCoordinator.NotifyProtectedWorkloadChangedAsync(active);
        }
        catch (Exception ex)
        {
            ShowUpdateDownloadError(ex);
        }
    }

    private bool IsAppInForeground()
        => IsVisible && WindowState != WindowState.Minimized && IsActive;

    private async Task ShowBackgroundUpdatePromptAsync(UpdateInfo info)
    {
        if (_updatePromptOpen) return;
        _updatePromptOpen = true;
        try
        {
            var prompt = new UpdatePromptWindow(info, _app.Loc);
            if (IsVisible) prompt.Owner = this;
            prompt.Icon = Icon;
            prompt.ShowDialog();

            switch (prompt.Action)
            {
                case UpdatePromptAction.Install:
                    await PrepareUpdateInstallAsync(info.DownloadUrl!);
                    break;
                case UpdatePromptAction.Snooze:
                    SnoozeUpdate(prompt.SnoozeMinutes);
                    break;
                case UpdatePromptAction.Skip:
                    SkipUpdateVersion(info.LatestVersion);
                    break;
            }
        }
        finally
        {
            _updatePromptOpen = false;
        }
    }

    private async Task PrepareUpdateInstallAsync(string url)
    {
        try
        {
            await _app.UpdateCoordinator.PrepareInstallAsync(
                url,
                (downloadUrl, cancellationToken) => _app.Updates.DownloadUpdateAsync(downloadUrl, cancellationToken));
        }
        catch (Exception ex)
        {
            ShowUpdateDownloadError(ex);
        }
    }

    private async Task LaunchDownloadedInstallerAsync(VerifiedUpdateDownload download)
    {
        try
        {
            await _app.UpdateInstallerLauncher.LaunchOrLegacyAsync(
                download,
                $"/update --pid {Environment.ProcessId} --lang {_app.Loc.CurrentLanguage}",
                BridgeHandlerFactory.GetUpdatePalette(_app));
            _exiting = true;
            _app.ExitApp();
        }
        catch (Exception ex)
        {
            ShowUpdateDownloadError(ex);
        }
    }

    private void ShowUpdateDownloadError(Exception ex)
    {
        Logger.Error("Update download/install failed", ex);
        MessageBox.Show(_app.Loc.T("Dialog_UpdateDownloadFailed", ex.Message),
            _app.Loc.T("Dialog_VoltManagerTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void SnoozeUpdate(int minutes)
        => _app.UpdateCoordinator.Snooze(minutes);

    private void SkipUpdateVersion(string? version)
        => _app.UpdateCoordinator.SkipVersion(version);
}

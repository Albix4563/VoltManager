using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Features.Gaming;
using VoltManager.Features.Settings;
using VoltManager.Host;

namespace VoltManager.Features.Updates;

internal sealed record AutoUpdateWindowOps
{
    internal required Func<bool> IsInForeground { get; init; }
    internal required Func<UpdateInfo, bool> TryPushUpdateAvailable { get; init; }
    internal required Func<UpdateInfo, (UpdatePromptAction Action, int SnoozeMinutes)> ShowPrompt { get; init; }
    internal required Action<Exception> ShowError { get; init; }
    internal required Action ExitForUpdate { get; init; }
    internal required Action<Func<Task>> Dispatch { get; init; }
    internal required Func<string?> GetPalette { get; init; }
}

internal sealed class AutoUpdateHost(
    SettingsService settings,
    LocalizationService loc,
    UpdateService updates,
    UpdateCoordinator updateCoordinator,
    UpdateInstallerLauncher installerLauncher,
    AutoUpdateWindowOps window,
    TimeSpan? updatedToastDelay = null)
{
    private readonly TimeSpan _updatedToastDelay = updatedToastDelay ?? TimeSpan.FromSeconds(2);
    private bool _updatePromptOpen;
    private bool _startupToastDone;

    internal async Task PushUpdatedToastAsync(
        Func<CancellationToken?> getEpoch,
        Func<bool> isCurrent,
        Action<object> pushAppUpdated)
    {
        if (_startupToastDone) return;
        _startupToastDone = true;
        if (getEpoch() is not { } epoch) return;
        try { await Task.Delay(_updatedToastDelay, epoch); }
        catch (OperationCanceledException) { return; }
        if (!isCurrent()) return;
        pushAppUpdated(new { version = updates.CurrentVersion });
    }

    internal void OnCoordinatorUpdateAvailable(UpdateInfo info)
        => window.Dispatch(() => HandleUpdateAvailableAsync(info));

    internal void OnCoordinatorInstallRequested(VerifiedUpdateDownload download)
        => window.Dispatch(() => LaunchDownloadedInstallerAsync(download));

    internal void OnHeavyAppActivityChanged(HeavyAppDetectionState state)
        => window.Dispatch(() => ResumeDeferredUpdateWorkAsync(state.Active));

    internal void ResumeDeferredUpdateWorkAfterProtectedSession(ResourcePressureState state)
        => window.Dispatch(() => ResumeDeferredUpdateWorkAsync(state.ProtectedWorkloadActive));

    internal async Task HandleUpdateAvailableAsync(UpdateInfo info)
    {
        if (string.IsNullOrWhiteSpace(info.DownloadUrl)) return;
        if (settings.ReadSnapshot.AutoUpdates is { Enabled: true, SilentInstallEnabled: true })
            await PrepareUpdateInstallAsync(info.DownloadUrl);
        else if (window.IsInForeground() && window.TryPushUpdateAvailable(info))
            return;
        else
            await ShowBackgroundUpdatePromptAsync(info);
    }

    internal async Task ResumeDeferredUpdateWorkAsync(bool active)
    {
        try
        {
            await updateCoordinator.NotifyProtectedWorkloadChangedAsync(active);
        }
        catch (Exception ex)
        {
            ShowUpdateDownloadError(ex);
        }
    }

    internal async Task ShowBackgroundUpdatePromptAsync(UpdateInfo info)
    {
        if (_updatePromptOpen) return;
        _updatePromptOpen = true;
        try
        {
            var (action, snoozeMinutes) = window.ShowPrompt(info);
            switch (action)
            {
                case UpdatePromptAction.Install:
                    await PrepareUpdateInstallAsync(info.DownloadUrl!);
                    break;
                case UpdatePromptAction.Snooze:
                    updateCoordinator.Snooze(snoozeMinutes);
                    break;
                case UpdatePromptAction.Skip:
                    updateCoordinator.SkipVersion(info.LatestVersion);
                    break;
            }
        }
        finally
        {
            _updatePromptOpen = false;
        }
    }

    internal async Task PrepareUpdateInstallAsync(string url)
    {
        try
        {
            await updateCoordinator.PrepareInstallAsync(
                url,
                (downloadUrl, cancellationToken) => updates.DownloadUpdateAsync(downloadUrl, cancellationToken));
        }
        catch (Exception ex)
        {
            ShowUpdateDownloadError(ex);
        }
    }

    internal async Task LaunchDownloadedInstallerAsync(VerifiedUpdateDownload download)
    {
        try
        {
            await installerLauncher.LaunchOrLegacyAsync(
                download,
                $"/update --pid {Environment.ProcessId} --lang {loc.CurrentLanguage}",
                window.GetPalette());
            window.ExitForUpdate();
        }
        catch (Exception ex)
        {
            ShowUpdateDownloadError(ex);
        }
    }

    private void ShowUpdateDownloadError(Exception ex)
    {
        Logger.Error("Update download/install failed", ex);
        window.ShowError(ex);
    }
}

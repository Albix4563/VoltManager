using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Features.Gaming;
using VoltManager.Features.Settings;
using VoltManager.Host;
using VoltManager.WebView;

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
    internal Action<string> OpenManualDownload { get; init; } = WebViewNavigationPolicy.OpenExternal;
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
        if (info.DownloadKind == "inApp" && settings.ReadSnapshot.AutoUpdates is { Enabled: true, SilentInstallEnabled: true })
        {
            if (await PrepareUpdateInstallAsync(info.DownloadUrl) is { } manual) await OfferAsync(manual);
        }
        else await OfferAsync(info);
    }

    private async Task OfferAsync(UpdateInfo info)
    {
        if (window.IsInForeground() && window.TryPushUpdateAvailable(info)) return;
        await ShowBackgroundUpdatePromptAsync(info);
    }

    internal async Task ResumeDeferredUpdateWorkAsync(bool active)
    {
        try
        {
            await updateCoordinator.NotifyProtectedWorkloadChangedAsync(active);
        }
        catch (UpdateRequiresManualDownloadException ex) when (ManualOffer(ex) is { } manual)
        {
            await OfferAsync(manual);
        }
        catch (Exception ex) { ShowUpdateDownloadError(ex); }
    }

    internal async Task ShowBackgroundUpdatePromptAsync(UpdateInfo info)
    {
        if (_updatePromptOpen) return;
        _updatePromptOpen = true;
        UpdateInfo? fallback = null;
        try
        {
            var (action, snoozeMinutes) = window.ShowPrompt(info);
            switch (action)
            {
                case UpdatePromptAction.Install:
                    if (info.DownloadUrl is { } url && UpdatePackagePolicy.IsManual(info.DownloadKind) &&
                        updates.GetKnownUpdate(url) is { } known && UpdatePackagePolicy.IsManual(known.DownloadKind))
                        window.OpenManualDownload(url);
                    else if (info.DownloadUrl is { } installUrl && info.DownloadKind == "inApp")
                        fallback = await PrepareUpdateInstallAsync(installUrl);
                    break;
                case UpdatePromptAction.Snooze:
                    updateCoordinator.Snooze(snoozeMinutes);
                    break;
                case UpdatePromptAction.Skip:
                    updateCoordinator.SkipVersion(info.LatestVersion);
                    break;
            }
        }
        finally { _updatePromptOpen = false; }
        if (fallback != null) await OfferAsync(fallback);
    }

    internal async Task<UpdateInfo?> PrepareUpdateInstallAsync(string url)
    {
        try
        {
            await updateCoordinator.PrepareInstallAsync(
                url,
                (downloadUrl, cancellationToken) => updates.DownloadUpdateAsync(downloadUrl, cancellationToken));
        }
        catch (UpdateRequiresManualDownloadException ex) when (ManualOffer(ex) is { } manual) { return manual; }
        catch (Exception ex) { ShowUpdateDownloadError(ex); }
        return null;
    }

    private UpdateInfo? ManualOffer(UpdateRequiresManualDownloadException error)
        => error.Url is { } url && updates.GetKnownUpdate(url) is { } info && UpdatePackagePolicy.IsManual(info.DownloadKind)
            ? info : null;

    internal async Task LaunchDownloadedInstallerAsync(VerifiedUpdateDownload download)
    {
        try
        {
            await installerLauncher.LaunchVerifiedAsync(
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

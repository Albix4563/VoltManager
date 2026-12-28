using VoltManager.Models;
using VoltManager.Features.Gaming;
using VoltManager.Features.Settings;

namespace VoltManager.Features.Updates;

internal sealed class UpdateLifecycleCoordinator(
    SettingsService settings,
    HeavyAppDetectionService heavyApps,
    UpdateCoordinator updateCoordinator,
    Action<UpdateInfo> onAvailable,
    Action<VerifiedUpdateDownload> onInstall,
    Action<HeavyAppDetectionState> onWorkloadChanged) : IDisposable
{
    private bool _started;

    internal void Start()
    {
        if (_started) return;
        if (settings.ReadSnapshot.AutoUpdates.IntervalMinutes != UpdateSchedulePolicy.AutomaticCheckIntervalMinutes)
            settings.Update(state => state.AutoUpdates.IntervalMinutes = UpdateSchedulePolicy.AutomaticCheckIntervalMinutes);

        heavyApps.ActivityChanged += onWorkloadChanged;
        updateCoordinator.UpdateAvailable += onAvailable;
        updateCoordinator.InstallRequested += onInstall;
        _started = true;
        updateCoordinator.Start();
    }

    public void Dispose()
    {
        if (!_started) return;
        _started = false;
        heavyApps.ActivityChanged -= onWorkloadChanged;
        updateCoordinator.UpdateAvailable -= onAvailable;
        updateCoordinator.InstallRequested -= onInstall;
        updateCoordinator.Stop();
    }
}

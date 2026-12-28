using VoltManager.Models;

namespace VoltManager.Services;

internal sealed class UpdateLifecycleCoordinator(
    App app,
    Action<UpdateInfo> onAvailable,
    Action<VerifiedUpdateDownload> onInstall,
    Action<HeavyAppDetectionState> onWorkloadChanged) : IDisposable
{
    private bool _started;

    internal void Start()
    {
        if (_started) return;
        if (app.Settings.ReadSnapshot.AutoUpdates.IntervalMinutes != UpdateSchedulePolicy.AutomaticCheckIntervalMinutes)
            app.Settings.Update(state => state.AutoUpdates.IntervalMinutes = UpdateSchedulePolicy.AutomaticCheckIntervalMinutes);

        app.HeavyApps.ActivityChanged += onWorkloadChanged;
        app.UpdateCoordinator.UpdateAvailable += onAvailable;
        app.UpdateCoordinator.InstallRequested += onInstall;
        _started = true;
        app.UpdateCoordinator.Start();
    }

    public void Dispose()
    {
        if (!_started) return;
        _started = false;
        app.HeavyApps.ActivityChanged -= onWorkloadChanged;
        app.UpdateCoordinator.UpdateAvailable -= onAvailable;
        app.UpdateCoordinator.InstallRequested -= onInstall;
        app.UpdateCoordinator.Stop();
    }
}

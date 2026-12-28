using VoltManager.Models;

namespace VoltManager.Services;

internal static class RemoteCommandDispatcher
{
    internal static void Dispatch(App app, string key, Action openScheduler)
    {
        try
        {
            switch (key)
            {
                case RemoteCommandProtocol.PowerSaverKey: app.PowerRequests.SetManualOverride(PlanId.PowerSaver, null); break;
                case RemoteCommandProtocol.BalancedKey: app.PowerRequests.SetManualOverride(PlanId.Balanced, null); break;
                case RemoteCommandProtocol.PerformanceKey: app.PowerRequests.SetManualOverride(PlanId.Performance, null); break;
                case RemoteCommandProtocol.AutoKey: app.PowerRequests.SetAutomaticMode(); break;
                case RemoteCommandProtocol.KeepAwakeOnKey: app.Awake.SetEnabled(true); break;
                case RemoteCommandProtocol.KeepAwakeOffKey: app.Awake.SetEnabled(false); break;
                case RemoteCommandProtocol.KeepAwakeToggleKey:
                    app.Awake.SetEnabled(!(app.Settings.ReadSnapshot.KeepAwake?.Enabled == true));
                    break;
                case RemoteCommandProtocol.Shutdown30Key:
                    app.ScheduledPowerActions.ScheduleAfter(TimeSpan.FromMinutes(30), ScheduledPowerActionType.Shutdown);
                    break;
                case RemoteCommandProtocol.Shutdown60Key:
                    app.ScheduledPowerActions.ScheduleAfter(TimeSpan.FromMinutes(60), ScheduledPowerActionType.Shutdown);
                    break;
                case RemoteCommandProtocol.Sleep30Key:
                    app.ScheduledPowerActions.ScheduleAfter(TimeSpan.FromMinutes(30), ScheduledPowerActionType.Sleep);
                    break;
                case RemoteCommandProtocol.Sleep60Key:
                    app.ScheduledPowerActions.ScheduleAfter(TimeSpan.FromMinutes(60), ScheduledPowerActionType.Sleep);
                    break;
                case RemoteCommandProtocol.OpenSchedulerKey:
                    openScheduler();
                    break;
            }
        }
        catch (Exception ex)
        {
            // Remote commands must never crash the app.
            Logger.Error("Remote command failed: " + key, ex);
        }
    }
}

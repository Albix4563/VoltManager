using VoltManager.Bridge;
using VoltManager.Bridge.Handlers;

namespace VoltManager;

public partial class MainWindow
{
    private readonly CancellationTokenSource _dashboardUpdateShutdown = new();
    private UpdateRpcHandler? _dashboardManualUpdates;

    // Created on first dashboard use and reused by every replacement HostBridge.
    // Only the real window shutdown cancels a validated manual install.
    private UpdateRpcHandler DashboardManualUpdates => _dashboardManualUpdates ??=
        BridgeHandlerFactory.CreateUpdateHandler(_app, _app.Updates, _app.Loc,
            RequestExitFromBridge, _dashboardUpdateShutdown.Token);

    private void RequestExitFromBridge()
        => Dispatcher.BeginInvoke(() => { _exiting = true; _app.ExitApp(); });

    private void StopDashboardManualUpdates()
    {
        _dashboardUpdateShutdown.Cancel();
        _dashboardUpdateShutdown.Dispose();
    }
}

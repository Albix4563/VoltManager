using System.Windows;
using VoltManager.Bridge;
using VoltManager.Services;

namespace VoltManager;

public partial class MainWindow
{
    private readonly GamingModeController _gamingMode;
    private int _gamingReminderPromptRunning;

    private void ShowGamingModeReminder(double currentCpu)
    {
        if (!_gamingMode.IsActive)
        {
            _gamingMode.StopReminder();
            return;
        }

        var result = MessageBox.Show(
            _app.Loc.T("Dialog_GamingReminder", currentCpu),
            _app.Loc.T("Dialog_GamingTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;
        _gamingMode.StopReminder();
        _ = Task.Run(_app.SetAutomaticMode);
    }

    private bool IsGamingModeActive() => _gamingMode.IsActive;

    internal object GetGamingModeState() => _gamingMode.GetState();

    private void PushGamingModeState() => PublishGamingModeState(GetGamingModeState());

    private void PublishGamingModeState(object state)
    {
        _bridge?.PushEvent(BridgeEventNames.GamingModeChanged, state);
        _app.NotifyGamingModeStateChanged(state);
    }

    internal async Task<object?> SetGamingModeFromBridgeAsync(bool enabled)
    {
        bool success = await _gamingMode.SetEnabledAsync(enabled);
        return new { success, state = GetGamingModeState() };
    }
}

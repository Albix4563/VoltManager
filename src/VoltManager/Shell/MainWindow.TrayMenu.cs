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
using VoltManager.Windows;
using Media = System.Windows.Media;

namespace VoltManager.Shell;

public partial class MainWindow
{
    /// <summary>Applies localized strings to tray menu items with x:Name in XAML.</summary>
    private void LocalizeTrayMenu()
    {
        var loc = _app.Loc;
        RefreshTrayTooltip();
        TrayOpenItem.Header = loc.T("Tray_Open");
        TrayPowerPlanCategoryItem.Header = loc.T("Tray_PowerPlanCategory");
        TrayGamingPlanItem.Header = loc.T("Tray_GamingPlan");
        TrayChangePlanItem.Header = loc.T("Tray_ChangePlan");
        TrayPlanSaverItem.Header = loc.T("Tray_PlanSaver");
        TrayPlanBalancedItem.Header = loc.T("Tray_PlanBalanced");
        TrayPlanPerfItem.Header = loc.T("Tray_PlanPerformance");
        TrayPlanSaver1h.Header = loc.T("Tray_Duration1h");
        TrayPlanSaver10h.Header = loc.T("Tray_Duration10h");
        TrayPlanSaver12h.Header = loc.T("Tray_Duration12h");
        TrayPlanSaverForever.Header = loc.T("Tray_DurationForever");
        TrayBalanced1h.Header = loc.T("Tray_Duration1h");
        TrayBalanced10h.Header = loc.T("Tray_Duration10h");
        TrayBalanced12h.Header = loc.T("Tray_Duration12h");
        TrayBalancedForever.Header = loc.T("Tray_DurationForever");
        TrayPerf1h.Header = loc.T("Tray_Duration1h");
        TrayPerf10h.Header = loc.T("Tray_Duration10h");
        TrayPerf12h.Header = loc.T("Tray_Duration12h");
        TrayPerfForever.Header = loc.T("Tray_DurationForever");
        TrayAutomationItem.Header = loc.T("Tray_Automation");
        TrayClearOverrideItem.Header = loc.T("Tray_ClearOverride");
        TrayPcControlsCategoryItem.Header = loc.T("Tray_PcControlsCategory");
        TrayKeepAwakeItem.Header = loc.T("Tray_KeepAwake");
        TraySchedulePowerItem.Header = loc.T("Tray_Schedule");
        TraySchedule30mItem.Header = loc.T("Tray_30min");
        TraySchedule45mItem.Header = loc.T("Tray_45min");
        TraySchedule1hItem.Header = loc.T("Tray_1hour");
        TraySchedule2hItem.Header = loc.T("Tray_2hours");
        TraySchedule4hItem.Header = loc.T("Tray_4hours");
        TraySchedule30mShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule45mShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule1hShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule2hShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule4hShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule30mSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TraySchedule45mSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TraySchedule1hSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TraySchedule2hSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TraySchedule4hSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TrayScheduleCustomItem.Header = loc.T("Tray_ScheduleCustom");
        TrayCancelScheduledItem.Header = loc.T("Tray_CancelScheduled");
        TrayExitItem.Header = loc.T("Tray_Exit");
        RefreshScheduledPowerTrayState(_app.ScheduledPowerActions.GetState());
    }

    private void TrayIcon_LeftClick(object sender, RoutedEventArgs e) => ShowFromTray();
    private void TrayOpen_Click(object sender, RoutedEventArgs e) => ShowFromTray();

    private string PlanDisplayName(Models.PowerPlan? plan) => plan?.PlanId switch
    {
        PlanId.PowerSaver => _app.Loc.T("Plan_Saver"),
        PlanId.Balanced => _app.Loc.T("Plan_Balanced"),
        PlanId.Performance => _app.Loc.T("Plan_Performance"),
        _ => string.IsNullOrEmpty(plan?.Name) ? _app.Loc.T("Plan_Unknown") : plan.Name,
    };

    private void TrayMenu_Opened(object sender, RoutedEventArgs e)
    {
        TrayActivePlanItem.Header = _app.Loc.T("Tray_ActivePlan", PlanDisplayName(_app.PowerRequests.ActivePlan));
        TrayGamingPlanItem.IsChecked = _gamingMode.IsActive;
        TrayKeepAwakeItem.IsChecked = _app.Awake.GetState().Enabled;
        TrayAutomationItem.IsChecked = _app.Settings.ReadSnapshot.MasterAutomationEnabled;
        TrayClearOverrideItem.Visibility = _app.Settings.ReadSnapshot.Override != null
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshScheduledPowerTrayState(_app.ScheduledPowerActions.GetState());
    }

    private async void TrayGamingPlan_Click(object sender, RoutedEventArgs e)
    {
        bool enable = TrayGamingPlanItem.IsChecked;
        await RunTrayActionAsync("set gaming mode", () => _gamingMode.SetEnabledAsync(enable),
            restore: () => TrayGamingPlanItem.IsChecked = _gamingMode.IsActive,
            showFailure: enable ? () => MessageBox.Show(
                _app.Loc.T("Dialog_GamingActivationFailed"), _app.Loc.T("Dialog_GamingModeTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning) : null);
        TrayGamingPlanItem.IsChecked = _gamingMode.IsActive;
    }

    private void TrayPlanDuration_Click(object sender, RoutedEventArgs e)
    {
        _gamingMode.StopReminder();
        if (sender is not System.Windows.Controls.MenuItem { Tag: string tag }) return;
        var parts = tag.Split('|');
        if (parts.Length != 2 || !int.TryParse(parts[1], out int hours)) return;

        PlanId plan = parts[0] switch
        {
            "powerSaver" => PlanId.PowerSaver,
            "performance" => PlanId.Performance,
            _ => PlanId.Balanced,
        };
        TimeSpan? duration = hours == 0 ? null : TimeSpan.FromHours(hours);
        // SetManualOverride shells out to powercfg; keep it off the UI thread.
        _ = RunTrayActionAsync("set manual power-plan override",
            () => Task.Run(() => _app.PowerRequests.SetManualOverride(plan, duration)));
    }

    private void TrayKeepAwake_Click(object sender, RoutedEventArgs e)
    {
        bool enable = TrayKeepAwakeItem.IsChecked;
        _ = RunTrayActionAsync(
            "set keep-awake state",
            () => Task.Run(() => _app.Awake.SetEnabled(enable)),
            () => TrayKeepAwakeItem.IsChecked = _app.Awake.GetState().Enabled);
    }

    private void TrayClearOverride_Click(object sender, RoutedEventArgs e)
    {
        _gamingMode.StopReminder();
        _ = RunTrayActionAsync("clear manual power-plan override", () => Task.Run(_app.PowerRequests.ClearManualOverride));
    }

    private Task<bool> RunTrayActionAsync(string operation, Func<Task> action, Action? restore = null) =>
        RunTrayActionAsync(operation, async () => { await action(); return true; }, restore);

    private Task<bool> RunTrayActionAsync(string operation, Func<Task<bool>> action,
        Action? restore = null, Action? showFailure = null) =>
        TrayActionBoundary.TryAsync(action, async error =>
        {
            if (error is null) Logger.Warn("Tray action was not applied: " + operation);
            else Logger.Error("Tray action failed: " + operation, error);
            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    restore?.Invoke();
                    if (showFailure is not null) showFailure();
                    else
                        TrayIcon.ShowNotification("VoltManager", _app.Loc.T("Tray_ActionFailed"),
                            H.NotifyIcon.Core.NotificationIcon.Error, null, false, true, false, realtime: false, null);
                });
            }
            catch (Exception ex) { Logger.Warn("Tray action warning could not be shown: " + ex.Message); }
        });

    internal void NotifyRelativeScheduleDiscarded()
    {
        if (_runtimeStopped != 0 || _exiting) return;
        try
        {
            // Keep this notice eligible for delivery if another balloon is open.
            TrayIcon.ShowNotification("VoltManager", _app.Loc.T("Tray_RelativeScheduleDiscarded"),
                H.NotifyIcon.Core.NotificationIcon.Warning, null, false, true, false, realtime: false, null);
        }
        catch (Exception ex) { Logger.Warn("Scheduled power warning could not be shown: " + ex.Message); }
    }

    internal void NotifyDailyScheduleSaveFailed()
    {
        if (_runtimeStopped != 0 || _exiting) return;
        try
        {
            TrayIcon.ShowNotification("VoltManager", _app.Loc.T("Tray_DailyScheduleSaveFailed"),
                H.NotifyIcon.Core.NotificationIcon.Warning, null, false, true, false, realtime: false, null);
        }
        catch (Exception ex) { Logger.Warn("Daily schedule warning could not be shown: " + ex.Message); }
    }

    private void TrayAutomation_Click(object sender, RoutedEventArgs e)
    {
        bool requested = TrayAutomationItem.IsChecked;
        _ = RunTrayActionAsync("set master automation", () =>
        {
            _app.Settings.Update(state => state.MasterAutomationEnabled = requested);
            return Task.CompletedTask;
        }, () => TrayAutomationItem.IsChecked = _app.Settings.ReadSnapshot.MasterAutomationEnabled);
    }

    private async void TrayExit_Click(object sender, RoutedEventArgs e)
    {
        // Warn if a relative schedule is active; closing exits the process so the timer dies.
        if (_app.ScheduledPowerActions.HasRelativeScheduleToCancelOnExit)
        {
            var result = MessageBox.Show(
                _app.Loc.T("Dialog_ScheduleExitWarning"),
                _app.Loc.T("Dialog_VoltManagerTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes)
                return;
            if (!await RunTrayActionAsync("cancel scheduled power action before exit", () =>
            {
                _app.ScheduledPowerActions.Cancel();
                return Task.CompletedTask;
            })) return;
        }
        _exiting = true;
        _app.ExitApp();
    }

    // -- Tray schedule menu (dynamic, built in XAML generation or code) --

    private void TraySchedulePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem { Tag: string tag })
            return;

        string[] parts = tag.Split('|');
        if (parts.Length != 2 || !int.TryParse(parts[1], out int minutes))
            return;

        if (!Enum.TryParse<ScheduledPowerActionType>(parts[0], ignoreCase: true, out var action))
            return;

        if (!ConfirmScheduleReplacement())
            return;

        _ = RunTrayActionAsync(
            "schedule power action",
            () => Task.Run(() => _app.ScheduledPowerActions.ScheduleAfter(TimeSpan.FromMinutes(minutes), action)));
    }

    private void TrayScheduleCustom_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmScheduleReplacement())
            return;

        var dialog = new SchedulePowerActionWindow(_app.Loc);
        dialog.Owner = this;
        dialog.Icon = Icon;
        if (dialog.ShowDialog() != true)
            return;

        _ = RunTrayActionAsync(
            "schedule custom power action",
            () => Task.Run(() => _app.ScheduledPowerActions.ScheduleAfter(dialog.SelectedDelay, dialog.SelectedAction)));
    }

    private void TrayCancelScheduled_Click(object sender, RoutedEventArgs e)
    {
        _ = RunTrayActionAsync("cancel scheduled power action", () => Task.Run(() => _app.ScheduledPowerActions.Cancel()));
    }

    private bool ConfirmScheduleReplacement()
    {
        var current = _app.ScheduledPowerActions.GetState();
        if (!current.Enabled)
            return true;

        return MessageBox.Show(
            _app.Loc.T("Dialog_ReplaceScheduledAction"),
            _app.Loc.T("Dialog_VoltManagerTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private void RefreshScheduledPowerTrayState(ScheduledPowerActionState state)
    {
        TrayCancelScheduledItem.Visibility = state.Enabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!state.Enabled)
        {
            TrayScheduledStateItem.Header = _app.Loc.T("Tray_NoScheduledAction");
            return;
        }

        TrayScheduledStateItem.Header = BuildScheduledActionTrayText(state);
    }

    private string BuildScheduledActionTrayText(ScheduledPowerActionState state)
    {
        string actionName = state.Action switch
        {
            ScheduledPowerActionType.Shutdown => _app.Loc.T("Schedule_Shutdown"),
            ScheduledPowerActionType.Sleep => _app.Loc.T("Schedule_Sleep"),
            ScheduledPowerActionType.Restart => _app.Loc.T("Schedule_Restart"),
            _ => state.Action.ToString(),
        };

        if (state.Mode == ScheduledPowerMode.Relative && state.RemainingSeconds > 0)
        {
            var remaining = TimeSpan.FromSeconds(state.RemainingSeconds);
            string timeText = remaining.TotalHours >= 1
                ? $"{(int)remaining.TotalHours}h {remaining.Minutes}min"
                : $"{remaining.Minutes}min";
            return $"{actionName} {_app.Loc.T("Tray_ScheduledIn")} {timeText}";
        }

        if (state.Mode == ScheduledPowerMode.Daily && state.DailyTime != null)
            return $"{actionName} {_app.Loc.T("Tray_ScheduledAt")} {state.DailyTime}";

        return actionName;
    }
}


// Shared by shell callbacks returning a plain Task or a checked bool result.
internal static class TrayActionBoundary
{
    internal static async Task<bool> TryAsync(Func<Task<bool>> action, Func<Exception?, Task> reportFailure)
    {
        Exception? failure = null;
        try { if (await action()) return true; }
        catch (Exception ex) { failure = ex; }
        await reportFailure(failure);
        return false;
    }
}

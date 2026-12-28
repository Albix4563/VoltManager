using VoltManager.Models;
using VoltManager.Features.Settings;

namespace VoltManager.Features.Gaming;

internal sealed class GamingModeController(
    SettingsService settings,
    Func<bool> applyPerformanceOverride,
    Action setAutomaticMode,
    Action<object> publish,
    Func<double, bool> confirmReminder)
{
    private readonly GamingModeReminderService _reminder = new();

    internal bool IsActive => _reminder.Active && IsPerformanceOverride(settings.ReadSnapshot.Override, DateTime.UtcNow);

    internal static bool IsPerformanceOverride(ManualOverride? manualOverride, DateTime nowUtc)
        => manualOverride?.IsActive(nowUtc) == true &&
           string.Equals(manualOverride.Plan, "performance", StringComparison.OrdinalIgnoreCase);

    internal object GetState()
    {
        var current = settings.ReadSnapshot.Override;
        bool active = _reminder.Active && IsPerformanceOverride(current, DateTime.UtcNow);
        return new { active, plan = active ? "performance" : null, @override = current?.DeepClone() };
    }

    internal void PushState() => publish(GetState());

    internal GamingModeReminderDecision ObserveCpu(double cpu, DateTime now) => _reminder.ObserveCpu(cpu, now);

    internal void StopReminder() => _reminder.Stop();

    internal void ShowReminder(double currentCpu)
    {
        if (!IsActive)
        {
            StopReminder();
            return;
        }

        if (!confirmReminder(currentCpu)) return;
        StopReminder();
        _ = Task.Run(setAutomaticMode);
    }

    internal Task<bool> SetEnabledAsync(bool enabled) => enabled ? EnableAsync() : DisableAsync();

    internal async Task<object?> SetFromBridgeAsync(bool enabled)
    {
        bool success = await SetEnabledAsync(enabled);
        return new { success, state = GetState() };
    }

    private async Task<bool> EnableAsync()
    {
        _reminder.Start(DateTime.UtcNow);
        bool applied;
        try { applied = await Task.Run(applyPerformanceOverride); }
        catch { applied = false; }

        if (!applied) _reminder.Stop();
        publish(GetState());
        return applied;
    }

    private async Task<bool> DisableAsync()
    {
        _reminder.Stop();
        try
        {
            await Task.Run(setAutomaticMode);
            return true;
        }
        catch { return false; }
        finally { publish(GetState()); }
    }
}

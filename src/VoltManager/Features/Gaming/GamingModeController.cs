using VoltManager.Models;

namespace VoltManager.Services;

internal sealed class GamingModeController(App app, Action<object> publish)
{
    private readonly GamingModeReminderService _reminder = new();

    internal bool IsActive => _reminder.Active && IsPerformanceOverride(app.Settings.ReadSnapshot.Override, DateTime.UtcNow);

    internal static bool IsPerformanceOverride(ManualOverride? manualOverride, DateTime nowUtc)
        => manualOverride?.IsActive(nowUtc) == true &&
           string.Equals(manualOverride.Plan, "performance", StringComparison.OrdinalIgnoreCase);

    internal object GetState()
    {
        var current = app.Settings.ReadSnapshot.Override;
        bool active = _reminder.Active && IsPerformanceOverride(current, DateTime.UtcNow);
        return new { active, plan = active ? "performance" : null, @override = current?.DeepClone() };
    }

    internal GamingModeReminderDecision ObserveCpu(double cpu, DateTime now) => _reminder.ObserveCpu(cpu, now);

    internal void StopReminder() => _reminder.Stop();

    internal Task<bool> SetEnabledAsync(bool enabled) => enabled ? EnableAsync() : DisableAsync();

    private async Task<bool> EnableAsync()
    {
        _reminder.Start(DateTime.UtcNow);
        bool applied;
        try { applied = await Task.Run(() => app.SetManualOverride(PlanId.Performance, null, "gamingManual", "gaming_manual")); }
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
            await Task.Run(app.SetAutomaticMode);
            return true;
        }
        catch { return false; }
        finally { publish(GetState()); }
    }
}

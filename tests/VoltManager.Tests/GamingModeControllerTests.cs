using VoltManager.Models;
using VoltManager.Features.Gaming;
using VoltManager.Features.Settings;

namespace VoltManager.Tests;

public sealed class GamingModeControllerTests
{
    private static void SetActivePerformanceOverride(SettingsService settings)
        => settings.Update(s => s.Override = new ManualOverride
        {
            Plan = "performance",
            ExpiresAtUtc = null,
        });

    [Fact]
    public async Task Reminder_inactive_skips_prompt_and_does_not_reset_mode()
    {
        var settings = TestSettings.Create();
        int prompts = 0;
        int resets = 0;
        var controller = new GamingModeController(
            settings,
            () => true,
            () => resets++,
            _ => { },
            _ => { prompts++; return true; });

        controller.ShowReminder(5);
        await Task.Delay(50);

        Assert.Equal(0, prompts);
        Assert.Equal(0, resets);
        Assert.False(controller.IsActive);
    }

    [Fact]
    public async Task Reminder_refused_keeps_gaming_mode_active()
    {
        var settings = TestSettings.Create();
        int prompts = 0;
        int resets = 0;
        var controller = new GamingModeController(
            settings,
            () => { SetActivePerformanceOverride(settings); return true; },
            () => resets++,
            _ => { },
            _ => { prompts++; return false; });

        Assert.True(await controller.SetEnabledAsync(true));
        controller.ShowReminder(8);
        await Task.Delay(50);

        Assert.Equal(1, prompts);
        Assert.Equal(0, resets);
        Assert.True(controller.IsActive);
    }

    [Fact]
    public async Task Reminder_accepted_stops_reminder_and_runs_automatic_mode()
    {
        var settings = TestSettings.Create();
        var resetDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int prompts = 0;
        var controller = new GamingModeController(
            settings,
            () => { SetActivePerformanceOverride(settings); return true; },
            () => resetDone.TrySetResult(),
            _ => { },
            _ => { prompts++; return true; });

        Assert.True(await controller.SetEnabledAsync(true));
        controller.ShowReminder(4);

        await resetDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, prompts);
        Assert.False(controller.IsActive);
    }

    [Fact]
    public async Task SetFromBridgeAsync_publishes_state_and_reports_outcome()
    {
        var settings = TestSettings.Create();
        var published = new List<object>();
        var controller = new GamingModeController(
            settings,
            () => { SetActivePerformanceOverride(settings); return true; },
            () => settings.Update(s => s.Override = null),
            published.Add,
            _ => false);

        object? enabledResult = await controller.SetFromBridgeAsync(true);
        Assert.NotNull(enabledResult);
        Assert.True(controller.IsActive);
        Assert.Single(published);

        object? disabledResult = await controller.SetFromBridgeAsync(false);
        Assert.NotNull(disabledResult);
        Assert.False(controller.IsActive);
        Assert.Equal(2, published.Count);
    }
}

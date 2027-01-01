using System.Text.Json;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Tests;

public class EnergyRpcHandlerTests
{
    private sealed class FakeDialogs : IBridgeFileDialogService
    {
        public Task<string?> SaveFileAsync(BridgeSaveFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);
        public Task<string?> OpenFileAsync(BridgeOpenFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);
    }

    private const string RequestId = "energy-test";

    private static string Request(string method, object? payload = null) =>
        payload == null
            ? JsonSerializer.Serialize(new { id = RequestId, method }, BridgeRpc.JsonOpts)
            : JsonSerializer.Serialize(new { id = RequestId, method, payload }, BridgeRpc.JsonOpts);

    private static async Task<JsonElement> Reply(BridgeRpcDispatcher dispatcher, string method, object? payload = null,
        string? expectedError = null)
    {
        var response = await dispatcher.DispatchAsync(Request(method, payload), CancellationToken.None);
        Assert.Equal(RequestId, response.Id);
        Assert.True(response.ShouldReply);
        using var doc = JsonDocument.Parse(response.ReplyJson!);
        var reply = doc.RootElement;
        Assert.Equal(RequestId, reply.GetProperty("id").GetString());
        Assert.Equal(expectedError == null, reply.GetProperty("ok").GetBoolean());
        if (expectedError == null) return reply.GetProperty("result").Clone();

        Assert.Equal(expectedError, reply.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(reply.GetProperty("error").GetString()));
        Assert.False(reply.TryGetProperty("result", out _));
        Assert.Contains(nameof(ArgumentException), response.LogMessage);
        return reply.Clone();
    }

    [Fact]
    public void Methods_match_energy_contract()
    {
        var handler = Create();
        string[] expected =
        [
            "getBatteryHealth", "getBatteryPower", "getBatteryHistory", "exportBatteryHistory",
            "getDisplayBrightness", "setDisplayBrightness",
            "checkDefaultPlans", "associateDefaultPlans", "restoreDefaultPlans", "findExtraPlans", "deleteExtraPlans", "dismissExtraPlans",
            "getActivePlan", "getActivePlanReason",
            "getPlanHistory", "clearPlanHistory", "listPowerPlans", "getKeepAwakeState",
            "setKeepAwake", "setKeepAwakeSafety", "getCpuAutomationState", "setManualOverride",
            "clearManualOverride", "getPowerSourcePlanState", "setPowerSourcePlanSwitch",
            "getScheduledPowerAction", "executePowerAction", "schedulePowerAction",
            "cancelScheduledPowerAction", "getPlanTimeouts", "getPlanParameters", "setPlanParameter",
        ];
        Assert.Equal(expected.OrderBy(x => x), handler.Methods.OrderBy(x => x));
    }

    [Fact]
    public async Task GetBatteryHistory_defaults_to_48_hour_window()
    {
        DateTime now = new(2026, 9, 20, 12, 0, 0, DateTimeKind.Utc);
        long inside = new DateTimeOffset(now.AddHours(-47), TimeSpan.Zero).ToUnixTimeSeconds();
        long outside = new DateTimeOffset(now.AddHours(-49), TimeSpan.Zero).ToUnixTimeSeconds();
        var handler = Create(actions => actions with
        {
            UtcNow = () => now,
            GetBatteryHistory = () =>
            [
                new BatteryHistorySample { T = outside, Pct = 20 },
                new BatteryHistorySample { T = inside, Pct = 30, Temp = 41.5, W = -12.0, Ac = false },
            ],
        });

        JsonElement result = await Reply(handler, "getBatteryHistory");
        JsonElement samples = result.GetProperty("samples");
        Assert.Single(samples.EnumerateArray());
        Assert.Equal(30, samples[0].GetProperty("pct").GetInt32());
        Assert.Equal(-12.0, samples[0].GetProperty("w").GetDouble());
        Assert.False(samples[0].GetProperty("ac").GetBoolean());
        Assert.False(samples[0].TryGetProperty("temp", out _));
    }

    [Fact]
    public async Task SetKeepAwakeSafety_preserves_omitted_battery_option()
    {
        SettingsService settings = TestSettings.Create();
        settings.Update(s =>
        {
            s.KeepAwake.AutoDisableOnBattery = true;
            s.KeepAwake.MaxMinutes = 90;
        });
        (bool battery, int minutes)? received = null;
        var handler = Create(actions => actions with
        {
            SetKeepAwakeSafety = (battery, minutes) =>
            {
                received = (battery, minutes);
                return new KeepAwakeState { AutoDisableOnBattery = battery, MaxMinutes = minutes };
            },
        }, settings);

        await Reply(handler, "setKeepAwakeSafety", new { maxMinutes = 30 });

        Assert.Equal((true, 30), received);
    }

    [Fact]
    public async Task SchedulePowerAction_relative_passes_delay_and_action()
    {
        (TimeSpan delay, ScheduledPowerActionType action)? received = null;
        var handler = Create(actions => actions with
        {
            ScheduleAfter = (delay, action) =>
            {
                received = (delay, action);
                return new ScheduledPowerActionState { Enabled = true, Action = action };
            },
        });

        await Reply(handler, "schedulePowerAction", new { mode = "relative", action = "shutdown", delayMinutes = 45 });

        Assert.Equal(TimeSpan.FromMinutes(45), received?.delay);
        Assert.Equal(ScheduledPowerActionType.Shutdown, received?.action);
    }

    [Fact]
    public async Task SetManualOverride_rejects_unknown_plan_before_callback()
    {
        int calls = 0;
        var handler = Create(actions => actions with
        {
            SetManualOverride = (_, _) =>
            {
                calls++;
                return true;
            },
        });

        await Reply(handler, "setManualOverride", new { plan = "not-a-plan" }, expectedError: "operationFailed");
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task GetDisplayBrightness_delegates_to_action()
    {
        int calls = 0;
        var expected = new { supported = true, percent = 42 };
        var handler = Create(actions => actions with
        {
            GetDisplayBrightness = () =>
            {
                calls++;
                return expected;
            },
        });

        var result = await Reply(handler, "getDisplayBrightness");
        Assert.True(result.GetProperty("supported").GetBoolean());
        Assert.Equal(42, result.GetProperty("percent").GetInt32());
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(150, 100)]
    [InlineData(-5, 0)]
    public async Task SetDisplayBrightness_clamps_percent_before_action(int input, int expected)
    {
        int? received = null;
        var handler = Create(actions => actions with
        {
            SetDisplayBrightness = percent =>
            {
                received = percent;
                return new { supported = true, percent };
            },
        });

        await Reply(handler, "setDisplayBrightness", new { percent = input });

        Assert.Equal(expected, received);
    }

    [Fact]
    public async Task SetDisplayBrightness_rejects_missing_or_invalid_percent()
    {
        int calls = 0;
        var handler = Create(actions => actions with
        {
            SetDisplayBrightness = percent =>
            {
                calls++;
                return new { supported = true, percent };
            },
        });

        await Reply(handler, "setDisplayBrightness", expectedError: "operationFailed");
        await Reply(handler, "setDisplayBrightness", new { percent = "50" }, expectedError: "operationFailed");
        Assert.Equal(0, calls);
    }

    private static readonly string[] DeletedExtraPlanGuids = ["guid-a", "guid-b"];
    private static readonly string[] DismissedExtraPlanGuids = ["guid-c"];

    [Fact]
    public async Task ExtraPlanRpcMethods_delegate_guid_payloads()
    {
        string[]? deleted = null;
        string[]? dismissed = null;
        var report = new ExtraPlansReport { HasExtras = true, ShouldPrompt = true };
        var handler = Create(actions => actions with
        {
            FindExtraPlans = () => report,
            DeleteExtraPlans = guids =>
            {
                deleted = guids.ToArray();
                return new DeleteExtraPlansResult { Success = true, Deleted = guids.ToList() };
            },
            DismissExtraPlans = guids => dismissed = guids.ToArray(),
        });

        var found = await Reply(handler, "findExtraPlans");
        var deleteResult = await Reply(handler, "deleteExtraPlans", new { guids = DeletedExtraPlanGuids });
        var dismissResult = await Reply(handler, "dismissExtraPlans", new { guids = DismissedExtraPlanGuids });

        Assert.True(found.GetProperty("hasExtras").GetBoolean());
        Assert.True(found.GetProperty("shouldPrompt").GetBoolean());
        Assert.True(deleteResult.GetProperty("success").GetBoolean());
        Assert.Equal(DeletedExtraPlanGuids, deleteResult.GetProperty("deleted").Deserialize<string[]>());
        Assert.Equal(DeletedExtraPlanGuids, deleted);
        Assert.Equal(DismissedExtraPlanGuids, dismissed);
        Assert.True(dismissResult.GetProperty("success").GetBoolean());
    }

    [Theory]
    [InlineData("getPlanTimeouts", "timeouts")]
    [InlineData("getPlanParameters", "parameters")]
    public async Task Same_signature_readers_dispatch_to_the_named_plan_operation(string method, string expected)
    {
        var dispatcher = Create(actions => actions with
        {
            GetPlanTimeouts = guid => new { kind = "timeouts", guid },
            GetPlanParameters = guid => new { kind = "parameters", guid },
        });
        var result = await Reply(dispatcher, method, new { planGuid = "synthetic-plan" });
        Assert.Equal(expected, result.GetProperty("kind").GetString());
        Assert.Equal("synthetic-plan", result.GetProperty("guid").GetString());
    }

    [Fact]
    public async Task Unknown_method_reports_the_wire_error()
    {
        await Reply(Create(), "unregisteredEnergyOperation", expectedError: "unknownRequest");
    }

    [Fact]
    public async Task Cancelled_brightness_read_returns_no_reply_and_does_not_run_the_action()
    {
        int calls = 0;
        var dispatcher = Create(actions => actions with { GetDisplayBrightness = () => ++calls });
        var response = await dispatcher.DispatchAsync(Request("getDisplayBrightness"), new CancellationToken(true));
        Assert.Equal(RequestId, response.Id);
        Assert.False(response.ShouldReply);
        Assert.Null(response.LogMessage);
        Assert.Equal(0, calls);
    }

    private static BridgeRpcDispatcher Create(
        Func<EnergyRpcActions, EnergyRpcActions>? configure = null, SettingsService? settings = null)
    {
        settings ??= TestSettings.Create();
        var actions = CreateActions(settings);
        var loc = new LocalizationService();
        var handlers = EnergyRpcHandler.CreateHandlers(settings, loc, configure?.Invoke(actions) ?? actions, new FakeDialogs());
        return new BridgeRpcDispatcher(handlers, key => loc.T(key));
    }

    private static EnergyRpcActions CreateActions(SettingsService settings)
        => new()
        {
            GetBatteryHealth = () => new BatteryHealthState { Available = true },
            GetBatteryPower = () => new BatteryPowerState { Available = true },
            GetBatteryHistory = () => Array.Empty<BatteryHistorySample>(),
            GetDisplayBrightness = () => new { supported = false, percent = (int?)null },
            SetDisplayBrightness = percent => new { supported = true, percent },
            CheckDefaultPlans = () => new DefaultPlansState { AllPresent = true },
            AssociateDefaultPlans = _ => true,
            RestoreDefaultPlans = () => true,
            FindExtraPlans = () => new ExtraPlansReport(),
            DeleteExtraPlans = _ => new DeleteExtraPlansResult { Success = true },
            DismissExtraPlans = _ => { },
            GetActivePlan = () => new { name = "Balanced" },
            GetActivePlanReason = () => new { reason = "manual" },
            GetPlanHistory = () => new { revision = 1L },
            ClearPlanHistory = () => 2L,
            ListPowerPlans = () => Array.Empty<object>(),
            GetKeepAwakeState = () => new KeepAwakeState(),
            SetKeepAwake = enabled => new KeepAwakeState { Enabled = enabled },
            SetKeepAwakeSafety = (battery, minutes) =>
                new KeepAwakeState { AutoDisableOnBattery = battery, MaxMinutes = minutes },
            GetCpuAutomationState = () => new { enabled = true },
            SetManualOverride = (_, _) => true,
            ClearManualOverride = () => { },
            GetManualOverride = () => settings.Current.Override,
            GetPowerSourcePlanState = () => new { enabled = true },
            SetPowerSourcePlanSwitch = enabled => new { enabled },
            GetScheduledPowerAction = () => new ScheduledPowerActionState(),
            ExecutePowerAction = _ => { },
            ScheduleAfter = (delay, action) =>
                new ScheduledPowerActionState { Enabled = true, Action = action, DelayMinutes = (int)delay.TotalMinutes },
            ScheduleDaily = (time, action) =>
                new ScheduledPowerActionState { Enabled = true, Action = action, DailyTime = time.ToString("HH:mm") },
            CancelScheduledPowerAction = () => new ScheduledPowerActionState(),
            GetPlanTimeouts = _ => new { },
            GetPlanParameters = _ => new { },
            SetPlanParameter = (_, _, _, _) => true,
            UtcNow = () => new DateTime(2026, 9, 20, 12, 0, 0, DateTimeKind.Utc),
        };
}

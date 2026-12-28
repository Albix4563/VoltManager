using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using VoltManager.Bridge.Rpc;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;

namespace VoltManager.Bridge.Handlers;

internal sealed class PowerAutomationRpcHandler(EnergyRpcActions _actions, SettingsService _settings, LocalizationService _loc) : IBridgeRpcHandler
{
    internal static readonly string[] RegisteredMethods =
    [
        "getKeepAwakeState",
        "setKeepAwake",
        "setKeepAwakeSafety",
        "getCpuAutomationState",
        "setManualOverride",
        "clearManualOverride",
        "getPowerSourcePlanState",
        "setPowerSourcePlanSwitch",
        "getIdlePowerGuardState",
        "setIdlePowerGuardEnabled",
        "setIdlePowerGuardSettings",
    ];

    public IReadOnlyCollection<string> Methods => RegisteredMethods;

    public async Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "getKeepAwakeState":
                return _actions.GetKeepAwakeState();
            case "setKeepAwake":
                return _actions.SetKeepAwake(
                    BridgePayload.RequiredBoolean(payload, "enabled", "Missing enabled"));
            case "setKeepAwakeSafety":
                return await SetKeepAwakeSafetyAsync(payload, cancellationToken);
            case "getCpuAutomationState":
                return _actions.GetCpuAutomationState();
            case "setManualOverride":
                return await SetManualOverrideAsync(payload, cancellationToken);
            case "clearManualOverride":
                await Task.Run(_actions.ClearManualOverride, cancellationToken);
                return new { success = true, @override = _actions.GetManualOverride() };
            case "getPowerSourcePlanState":
                return await Task.Run(_actions.GetPowerSourcePlanState, cancellationToken);
            case "setPowerSourcePlanSwitch":
            {
                bool enabled = BridgePayload.RequiredBoolean(payload, "enabled", "Missing enabled");
                return await Task.Run(() => _actions.SetPowerSourcePlanSwitch(enabled), cancellationToken);
            }
            case "getIdlePowerGuardState":
                return await Task.Run(_actions.GetIdlePowerGuardState, cancellationToken);
            case "setIdlePowerGuardEnabled":
            {
                bool enabled = BridgePayload.RequiredBoolean(payload, "enabled", "Missing enabled");
                return await Task.Run(() => _actions.SetIdlePowerGuardEnabled(enabled), cancellationToken);
            }
            case "setIdlePowerGuardSettings":
            {
                IdlePowerGuardSettings raw = BridgePayload.Deserialize<IdlePowerGuardSettings>(
                    payload, "Invalid idle power guard settings");
                return await Task.Run(() => _actions.SetIdlePowerGuardSettings(raw), cancellationToken);
            }
            default:
                throw new ArgumentException($"Handler cannot process RPC method '{method}'.");
        }
    }

    private async Task<object> SetKeepAwakeSafetyAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        KeepAwakeSettings current = _settings.ReadSnapshot.KeepAwake ?? new KeepAwakeSettings();
        bool autoOffBattery = current.AutoDisableOnBattery;
        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("autoDisableOnBattery", out JsonElement battery)
            && battery.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            autoOffBattery = battery.GetBoolean();
        }

        int maxMinutes = current.MaxMinutes;
        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("maxMinutes", out JsonElement max)
            && max.TryGetInt32(out int parsed))
        {
            maxMinutes = parsed;
        }

        return await Task.Run(() => _actions.SetKeepAwakeSafety(autoOffBattery, maxMinutes), cancellationToken);
    }

    private async Task<object> SetManualOverrideAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        string planText = BridgePayload.RequiredString(
            payload, "plan", _loc.T("Error_UnknownPlan", ""));
        if (!Enum.TryParse(planText, true, out PlanId plan))
            throw new ArgumentException(_loc.T("Error_UnknownPlan", planText));

        TimeSpan? duration = null;
        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("hours", out JsonElement hours)
            && hours.ValueKind == JsonValueKind.Number
            && hours.TryGetDouble(out double parsed))
        {
            duration = TimeSpan.FromHours(parsed);
        }

        bool success = await Task.Run(
            () => _actions.SetManualOverride(plan, duration), cancellationToken);
        return new { success, @override = _actions.GetManualOverride() };
    }
}

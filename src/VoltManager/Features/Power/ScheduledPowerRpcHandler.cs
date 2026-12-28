using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using VoltManager.Bridge.Rpc;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;

namespace VoltManager.Bridge.Handlers;

internal sealed class ScheduledPowerRpcHandler(EnergyRpcActions _actions, LocalizationService _loc) : IBridgeRpcHandler
{
    internal static readonly string[] RegisteredMethods =
    [
        "getScheduledPowerAction",
        "executePowerAction",
        "schedulePowerAction",
        "cancelScheduledPowerAction",
    ];

    public IReadOnlyCollection<string> Methods => RegisteredMethods;

    public Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "getScheduledPowerAction":
                return Task.FromResult<object?>(_actions.GetScheduledPowerAction());
            case "executePowerAction":
                return Task.FromResult<object?>(ExecutePowerAction(payload));
            case "schedulePowerAction":
                return Task.FromResult<object?>(SchedulePowerAction(payload));
            case "cancelScheduledPowerAction":
                return Task.FromResult<object?>(_actions.CancelScheduledPowerAction());
            default:
                throw new ArgumentException($"Handler cannot process RPC method '{method}'.");
        }
    }

    private object ExecutePowerAction(JsonElement payload)
    {
        string actionText = BridgePayload.RequiredString(
            payload, "action", _loc.T("Error_InvalidPowerAction"));
        if (!Enum.TryParse(actionText, true, out ScheduledPowerActionType action)
            || action is not (ScheduledPowerActionType.Shutdown or ScheduledPowerActionType.Restart))
        {
            throw new ArgumentException(_loc.T("Error_InvalidPowerAction"));
        }

        _actions.ExecutePowerAction(action);
        return new { success = true };
    }

    private object SchedulePowerAction(JsonElement payload)
    {
        string modeText = BridgePayload.RequiredString(
            payload, "mode", _loc.T("Error_InvalidScheduleMode"));
        string actionText = BridgePayload.RequiredString(
            payload, "action", _loc.T("Error_InvalidPowerAction"));
        if (!Enum.TryParse(actionText, true, out ScheduledPowerActionType action)
            || action is not (ScheduledPowerActionType.Shutdown or ScheduledPowerActionType.Restart or ScheduledPowerActionType.Sleep))
            throw new ArgumentException(_loc.T("Error_InvalidPowerAction"));

        if (string.Equals(modeText, "relative", StringComparison.OrdinalIgnoreCase))
        {
            int delayMinutes = BridgePayload.RequiredInt32(
                payload, "delayMinutes", _loc.T("Error_InvalidScheduleMode"));
            return _actions.ScheduleAfter(TimeSpan.FromMinutes(delayMinutes), action);
        }

        if (string.Equals(modeText, "daily", StringComparison.OrdinalIgnoreCase))
        {
            string timeText = BridgePayload.RequiredString(
                payload, "time", _loc.T("Error_InvalidPowerTime"));
            if (!TimeOnly.TryParseExact(
                    timeText, "HH:mm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out TimeOnly time))
            {
                throw new ArgumentException(_loc.T("Error_InvalidPowerTime"));
            }

            return _actions.ScheduleDaily(time, action);
        }

        throw new ArgumentException(_loc.T("Error_InvalidScheduleMode"));
    }
}

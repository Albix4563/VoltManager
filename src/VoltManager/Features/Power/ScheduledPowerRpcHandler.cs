using System.Globalization;
using System.Text.Json;
using VoltManager.Models;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Features.Power;

internal sealed class ScheduledPowerRpcHandler(EnergyRpcActions _actions) : IBridgeRpcHandler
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
            payload, "action", BridgeRpc.ErrorCode.InvalidPowerAction);
        if (!Enum.TryParse(actionText, true, out ScheduledPowerActionType action)
            || action is not (ScheduledPowerActionType.Shutdown or ScheduledPowerActionType.Restart))
        {
            throw BridgeRpc.WithPublicError(new ArgumentException("InvalidPowerAction"), BridgeRpc.ErrorCode.InvalidPowerAction);
        }

        _actions.ExecutePowerAction(action);
        return new { success = true };
    }

    private object SchedulePowerAction(JsonElement payload)
    {
        string modeText = BridgePayload.RequiredString(
            payload, "mode", BridgeRpc.ErrorCode.InvalidScheduleMode);
        string actionText = BridgePayload.RequiredString(
            payload, "action", BridgeRpc.ErrorCode.InvalidPowerAction);
        if (!Enum.TryParse(actionText, true, out ScheduledPowerActionType action)
            || action is not (ScheduledPowerActionType.Shutdown or ScheduledPowerActionType.Restart or ScheduledPowerActionType.Sleep))
            throw BridgeRpc.WithPublicError(new ArgumentException("InvalidPowerAction"), BridgeRpc.ErrorCode.InvalidPowerAction);

        if (string.Equals(modeText, "relative", StringComparison.OrdinalIgnoreCase))
        {
            int delayMinutes = BridgePayload.RequiredInt32(
                payload, "delayMinutes", BridgeRpc.ErrorCode.InvalidScheduleMode);
            return _actions.ScheduleAfter(TimeSpan.FromMinutes(delayMinutes), action);
        }

        if (string.Equals(modeText, "daily", StringComparison.OrdinalIgnoreCase))
        {
            string timeText = BridgePayload.RequiredString(
                payload, "time", BridgeRpc.ErrorCode.InvalidPowerTime);
            if (!TimeOnly.TryParseExact(
                    timeText, "HH:mm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out TimeOnly time))
            {
                throw BridgeRpc.WithPublicError(new ArgumentException("InvalidPowerTime"), BridgeRpc.ErrorCode.InvalidPowerTime);
            }

            return _actions.ScheduleDaily(time, action);
        }

        throw BridgeRpc.WithPublicError(new ArgumentException("InvalidScheduleMode"), BridgeRpc.ErrorCode.InvalidScheduleMode);
    }
}

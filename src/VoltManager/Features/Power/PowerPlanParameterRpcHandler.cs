using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using VoltManager.Bridge.Rpc;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;

namespace VoltManager.Bridge.Handlers;

internal sealed class PowerPlanParameterRpcHandler(EnergyRpcActions _actions, LocalizationService _loc) : IBridgeRpcHandler
{
    internal static readonly string[] RegisteredMethods =
    [
        "getPlanTimeouts",
        "getPlanParameters",
        "setPlanParameter",
    ];

    public IReadOnlyCollection<string> Methods => RegisteredMethods;

    public async Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "getPlanTimeouts":
                return await Task.Run(() => _actions.GetPlanTimeouts(OptionalString(payload, "planGuid")), cancellationToken);
            case "getPlanParameters":
                return await Task.Run(() => _actions.GetPlanParameters(OptionalString(payload, "planGuid")), cancellationToken);
            case "setPlanParameter":
                return await SetPlanParameterAsync(payload, cancellationToken);
            default:
                throw new ArgumentException($"Handler cannot process RPC method '{method}'.");
        }
    }

    private static string? OptionalString(JsonElement payload, string propertyName)
    {
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }

    private async Task<object> SetPlanParameterAsync(
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        string planGuid = BridgePayload.RequiredString(
            payload, "planGuid", _loc.T("Error_MissingPlanGuid"));
        string settingKey = BridgePayload.RequiredString(
            payload, "settingKey", _loc.T("Error_MissingSettingKey"));
        int acValue = BridgePayload.RequiredInt32(payload, "acValue", "Missing acValue");
        int dcValue = BridgePayload.RequiredInt32(payload, "dcValue", "Missing dcValue");
        bool success = await Task.Run(
            () => _actions.SetPlanParameter(planGuid, settingKey, acValue, dcValue),
            cancellationToken);
        return new { success };
    }
}

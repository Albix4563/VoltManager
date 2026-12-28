using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using VoltManager.Bridge.Rpc;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;

namespace VoltManager.Bridge.Handlers;

internal sealed class PowerPlanRpcHandler(EnergyRpcActions _actions) : IBridgeRpcHandler
{
    internal static readonly string[] RegisteredMethods =
    [
        "checkDefaultPlans",
        "associateDefaultPlans",
        "restoreDefaultPlans",
        "findExtraPlans",
        "deleteExtraPlans",
        "dismissExtraPlans",
        "getActivePlan",
        "getActivePlanReason",
        "getPlanHistory",
        "clearPlanHistory",
        "listPowerPlans",
    ];

    public IReadOnlyCollection<string> Methods => RegisteredMethods;

    public async Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "checkDefaultPlans":
                return await Task.Run(_actions.CheckDefaultPlans, cancellationToken);
            case "associateDefaultPlans":
            {
                PlanAssociationRequest[] associations = RequiredAssociations(payload);
                bool success = await Task.Run(() => _actions.AssociateDefaultPlans(associations), cancellationToken);
                return new { success };
            }
            case "restoreDefaultPlans":
                return new { success = await Task.Run(_actions.RestoreDefaultPlans, cancellationToken) };
            case "findExtraPlans":
                return await Task.Run(_actions.FindExtraPlans, cancellationToken);
            case "deleteExtraPlans":
            {
                string[] guids = RequiredStringArray(payload, "guids");
                return await Task.Run(() => _actions.DeleteExtraPlans(guids), cancellationToken);
            }
            case "dismissExtraPlans":
            {
                string[] guids = RequiredStringArray(payload, "guids");
                await Task.Run(() => _actions.DismissExtraPlans(guids), cancellationToken);
                return new { success = true };
            }
            case "getActivePlan":
                return await Task.Run(_actions.GetActivePlan, cancellationToken);
            case "getActivePlanReason":
                return _actions.GetActivePlanReason();
            case "getPlanHistory":
                return _actions.GetPlanHistory();
            case "clearPlanHistory":
                return new { revision = _actions.ClearPlanHistory() };
            case "listPowerPlans":
                return await Task.Run(_actions.ListPowerPlans, cancellationToken);
            default:
                throw new ArgumentException($"Handler cannot process RPC method '{method}'.");
        }
    }

    private static PlanAssociationRequest[] RequiredAssociations(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("associations", out JsonElement value) ||
            value.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("Missing or invalid associations");

        var result = new List<PlanAssociationRequest>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("planId", out JsonElement planId) || planId.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("guid", out JsonElement guid) || guid.ValueKind != JsonValueKind.String)
                throw new ArgumentException("Missing or invalid association");
            result.Add(new PlanAssociationRequest { PlanId = planId.GetString() ?? "", Guid = guid.GetString() ?? "" });
        }
        return result.ToArray();
    }

    private static string[] RequiredStringArray(JsonElement payload, string propertyName)
    {
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException($"Missing or invalid {propertyName}");
        }

        var result = new List<string>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new ArgumentException($"Missing or invalid {propertyName}");
            result.Add(item.GetString() ?? "");
        }
        return result.ToArray();
    }
}

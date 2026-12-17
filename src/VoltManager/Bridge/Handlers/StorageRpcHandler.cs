using System.Text.Json;
using VoltManager.Bridge.Rpc;
using VoltManager.Services;

namespace VoltManager.Bridge.Handlers;

public sealed class StorageRpcHandler(StorageService storage) : IBridgeRpcHandler
{
    private static readonly string[] RegisteredMethods = ["getStorageDrives", "getStorageAnalysis", "openStorageTool"];
    public static IReadOnlyCollection<string> MethodNames => RegisteredMethods;
    public IReadOnlyCollection<string> Methods => MethodNames;

    public async Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "getStorageDrives":
                return await Task.Run(storage.GetStorageDrives, cancellationToken);
            case "getStorageAnalysis":
                return await storage.GetStorageAnalysisAsync(
                    BridgePayload.RequiredString(payload, "root", "Il parametro 'root' è obbligatorio."), cancellationToken);
            case "openStorageTool":
                StorageService.OpenTool(BridgePayload.RequiredString(payload, "tool", "Il parametro 'tool' è obbligatorio."));
                return new { launched = true };
            default:
                throw new ArgumentException($"Metodo RPC non supportato: {method}.");
        }
    }
}

using System.IO;
using System.Text.Json;
using VoltManager.WebView.Rpc;

namespace VoltManager.Features.Monitoring;

public sealed class MonitoringRpcHandler : IBridgeRpcHandler
{
    private static readonly string[] RegisteredMethods =
    [
        "getSystemInfo", "getHeavyAppStatus", "refreshHeavyAppDetection",
        "getAppPowerProfileStatus", "pickAppPowerProfileExecutable",
        "getTopProcesses",
        "openLogFolder", "exportDiagnostics",
    ];

    private readonly MonitoringRpcActions _actions;
    private readonly IBridgeFileDialogService _dialogs;

    public MonitoringRpcHandler(MonitoringRpcActions actions, IBridgeFileDialogService dialogs)
    {
        _actions = actions;
        _dialogs = dialogs;
    }

    public static IReadOnlyCollection<string> MethodNames => RegisteredMethods;
    public IReadOnlyCollection<string> Methods => MethodNames;

    public async Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "getSystemInfo":
                return await Task.Run(_actions.GetSystemInfo, cancellationToken);
            case "getHeavyAppStatus":
                return await Task.Run(_actions.GetHeavyAppStatus, cancellationToken);
            case "refreshHeavyAppDetection":
                return await Task.Run(_actions.RefreshHeavyAppDetection, cancellationToken);
            case "getAppPowerProfileStatus":
                return await Task.Run(_actions.GetAppPowerProfileStatus, cancellationToken);
            case "pickAppPowerProfileExecutable":
                return new { path = await _actions.PickAppPowerProfileExecutable(cancellationToken) };
            case "getTopProcesses":
            {
                int count = BridgePayload.OptionalInt32(payload, "count", 8);
                return await Task.Run(() => _actions.GetTopProcesses(count), cancellationToken);
            }
            case "openLogFolder":
            {
                var state = _actions.OpenLogFolder();
                return new
                {
                    success = state.success,
                    path = state.success ? state.path : null,
                    error = state.success ? null : "open_log_folder_failed",
                };
            }
            case "exportDiagnostics":
                return await ExportDiagnosticsAsync(cancellationToken);
            default:
                throw new ArgumentException($"Handler cannot process RPC method '{method}'.");
        }
    }

    private async Task<object> ExportDiagnosticsAsync(CancellationToken cancellationToken)
    {
        string? path = await _dialogs.SaveFileAsync(
            new BridgeSaveFileRequest(
                "Export diagnostics",
                "Text files (*.txt)|*.txt|All files (*.*)|*.*",
                $"voltmanager-diagnostics-{_actions.LocalNow():yyyyMMdd-HHmm}.txt"),
            cancellationToken);
        if (path == null)
            return new { success = false, cancelled = true };

        string report = await Task.Run(_actions.BuildDiagnosticsReport, cancellationToken);
        await File.WriteAllTextAsync(path, report, cancellationToken);
        return new { success = true, path, bytes = report.Length };
    }
}

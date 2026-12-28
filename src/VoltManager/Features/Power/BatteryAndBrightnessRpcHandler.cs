using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using VoltManager.Bridge.Rpc;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;

namespace VoltManager.Bridge.Handlers;

internal sealed class BatteryAndBrightnessRpcHandler(EnergyRpcActions _actions, LocalizationService _loc, IBridgeFileDialogService _dialogs) : IBridgeRpcHandler
{
    internal static readonly string[] RegisteredMethods =
    [
        "getBatteryHealth",
        "getBatteryPower",
        "getBatteryHistory",
        "exportBatteryHistory",
        "getDisplayBrightness",
        "setDisplayBrightness",
    ];

    public IReadOnlyCollection<string> Methods => RegisteredMethods;

    public async Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "getBatteryHealth":
                return await Task.Run(_actions.GetBatteryHealth, cancellationToken);
            case "getBatteryPower":
                return await Task.Run(_actions.GetBatteryPower, cancellationToken);
            case "getBatteryHistory":
                return await GetBatteryHistoryAsync(payload, cancellationToken);
            case "exportBatteryHistory":
                return await ExportBatteryHistoryAsync(cancellationToken);
            case "getDisplayBrightness":
                return await Task.Run(_actions.GetDisplayBrightness, cancellationToken);
            case "setDisplayBrightness":
            {
                int percent = BridgePayload.RequiredInt32(payload, "percent", "Missing or invalid percent");
                percent = Math.Clamp(percent, 0, 100);
                return await Task.Run(() => _actions.SetDisplayBrightness(percent), cancellationToken);
            }
            default:
                throw new ArgumentException($"Handler cannot process RPC method '{method}'.");
        }
    }

    private async Task<object> GetBatteryHistoryAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        int hours = BridgePayload.OptionalInt32(payload, "hours", 48);
        IReadOnlyList<BatteryHistorySample> all =
            await Task.Run(_actions.GetBatteryHistory, cancellationToken);
        return new { samples = BatteryHistoryService.SelectWindow(all, _actions.UtcNow(), hours)
            .Select(s => new { s.T, s.Pct, s.W, s.Ac }) };
    }

    private async Task<object> ExportBatteryHistoryAsync(CancellationToken cancellationToken)
    {
        DateTime localNow = _actions.UtcNow().ToLocalTime();
        string? path = await _dialogs.SaveFileAsync(
            new BridgeSaveFileRequest(
                _loc.T("FilePicker_BatteryHistoryTitle"),
                _loc.T("FilePicker_CsvFilter"),
                $"voltmanager-battery-history-{localNow:yyyyMMdd-HHmm}.csv"),
            cancellationToken);
        if (path == null)
            return new { success = false, cancelled = true };

        IReadOnlyList<BatteryHistorySample> history =
            await Task.Run(_actions.GetBatteryHistory, cancellationToken);
        string csv = BatteryHistoryService.ToCsv(history);
        await File.WriteAllTextAsync(path, csv, Encoding.UTF8, cancellationToken);
        return new { success = true, path };
    }
}

using System.Text.Json;
using VoltManager.Features.Monitoring;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Tests;

public class MonitoringRpcHandlerTests
{
    private sealed class FakeDialogs : IBridgeFileDialogService
    {
        public string? SavePath { get; set; }
        public Task<string?> SaveFileAsync(BridgeSaveFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult(SavePath);
        public Task<string?> OpenFileAsync(BridgeOpenFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);
    }

    private static JsonElement Payload(object value)
        => JsonSerializer.SerializeToElement(value, BridgeRpc.JsonOpts);

    [Fact]
    public void Methods_match_monitoring_contract()
    {
        var handler = Create();
        string[] expected =
        [
            "getSystemInfo", "getHeavyAppStatus", "refreshHeavyAppDetection",
            "getAppPowerProfileStatus", "pickAppPowerProfileExecutable",
            "getTopProcesses",
            "openLogFolder", "exportDiagnostics",
        ];
        Assert.Equal(expected.OrderBy(x => x), handler.Methods.OrderBy(x => x));
    }

    [Fact]
    public async Task GetTopProcesses_defaults_to_eight()
    {
        int received = 0;
        var handler = Create(getTopProcesses: count =>
        {
            received = count;
            return new[] { count };
        });

        await handler.HandleAsync("getTopProcesses", default, CancellationToken.None);
        Assert.Equal(8, received);
    }

    [Fact]
    public async Task ExportDiagnostics_cancelled_does_not_build_report()
    {
        int builds = 0;
        var handler = Create(buildDiagnostics: () =>
        {
            builds++;
            return "report";
        }, dialogs: new FakeDialogs { SavePath = null });

        object? result = await handler.HandleAsync("exportDiagnostics", default, CancellationToken.None);

        Assert.Equal(0, builds);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.True(doc.RootElement.GetProperty("cancelled").GetBoolean());
    }

    [Fact]
    public async Task Failed_log_folder_result_does_not_send_details_or_path_to_the_webview()
    {
        const string fixture = "FAKE-PRIVATE-PATH";
        var handler = Create(openLogs: () => (false, fixture, fixture));
        var dispatcher = new BridgeRpcDispatcher([handler], key => key);
        var reply = await dispatcher.DispatchAsync("""{"id":"logs","method":"openLogFolder"}""", CancellationToken.None);
        Assert.NotNull(reply.ReplyJson);
        Assert.DoesNotContain(fixture, reply.ReplyJson);
        using var doc = JsonDocument.Parse(reply.ReplyJson);
        var result = doc.RootElement.GetProperty("result");
        Assert.False(result.GetProperty("success").GetBoolean());
        Assert.Equal("open_log_folder_failed", result.GetProperty("error").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("path").ValueKind);
    }

    private static MonitoringRpcHandler Create(
        Func<int, object>? getTopProcesses = null,
        Func<string>? buildDiagnostics = null,
        FakeDialogs? dialogs = null,
        Func<(bool success, string? path, string? error)>? openLogs = null)
        => new(
            new MonitoringRpcActions(
                GetSystemInfo: () => new { os = "Windows" },
                GetHeavyAppStatus: () => new { active = false },
                RefreshHeavyAppDetection: () => new { active = false },
                GetAppPowerProfileStatus: () => new { active = false },
                PickAppPowerProfileExecutable: _ => Task.FromResult<string?>(null),
                GetTopProcesses: getTopProcesses ?? (count => new[] { count }),
                OpenLogFolder: openLogs ?? (() => (true, "C:\\logs", null)),
                BuildDiagnosticsReport: buildDiagnostics ?? (() => "report"),
                LocalNow: () => new DateTime(2026, 9, 20, 12, 0, 0)),
            dialogs ?? new FakeDialogs());
}

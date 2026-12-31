using System.Text.Json;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Tests;

public class BridgeRpcDispatcherTests
{
    private sealed class FakeHandler : IBridgeRpcHandler
    {
        private readonly Func<string, JsonElement, CancellationToken, Task<object?>> _handle;
        public IReadOnlyCollection<string> Methods { get; }

        public FakeHandler(IEnumerable<string> methods,
            Func<string, JsonElement, CancellationToken, Task<object?>> handle)
        {
            Methods = methods.ToArray();
            _handle = handle;
        }

        public Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
            => _handle(method, payload, cancellationToken);
    }

    [Fact]
    public async Task DispatchAsync_success_preserves_id_and_result()
    {
        var dispatcher = new BridgeRpcDispatcher(
            [new FakeHandler(["echo"], (_, payload, _) =>
                Task.FromResult<object?>(new { value = payload.GetProperty("value").GetInt32() }))],
            key => key);

        var result = await dispatcher.DispatchAsync(
            """{"id":"r1","method":"echo","payload":{"value":7}}""", CancellationToken.None);

        Assert.Equal("r1", result.Id);
        Assert.NotNull(result.ReplyJson);
        using var doc = JsonDocument.Parse(result.ReplyJson!);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(7, doc.RootElement.GetProperty("result").GetProperty("value").GetInt32());
    }

    [Fact]
    public async Task DispatchAsync_handler_exception_returns_one_failure_for_same_id()
    {
        var dispatcher = new BridgeRpcDispatcher(
            [new FakeHandler(["boom"], (_, _, _) => throw new InvalidOperationException("failure"))],
            key => key);

        var result = await dispatcher.DispatchAsync(
            """{"id":"r1","method":"boom","payload":{}}""", CancellationToken.None);

        Assert.Equal("r1", result.Id);
        Assert.NotNull(result.ReplyJson);
        using var doc = JsonDocument.Parse(result.ReplyJson!);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("operationFailed", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal(BridgeRpc.DefaultFailureMessage, doc.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task DispatchAsync_safe_error_does_not_expose_exception_details()
    {
        const string privateFixture = "FAKE-PRIVATE-CONTEXT";
        var dispatcher = new BridgeRpcDispatcher(
            [new FakeHandler(["read"], (_, _, _) => throw new System.IO.IOException(
                privateFixture + "\r\n" + new string('x', 4000)))],
            _ => "Unknown request");

        var result = await dispatcher.DispatchAsync(
            """{"id":"r-private","method":"read"}""", CancellationToken.None);

        Assert.NotNull(result.ReplyJson);
        Assert.DoesNotContain(privateFixture, result.ReplyJson);
        using var doc = JsonDocument.Parse(result.ReplyJson);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.NotNull(result.LogMessage);
        Assert.DoesNotContain(privateFixture, result.LogMessage);
        Assert.Contains(nameof(System.IO.IOException), result.LogMessage);
    }

    [Fact]
    public async Task DispatchAsync_unknown_method_returns_failure_for_valid_id()
    {
        var dispatcher = new BridgeRpcDispatcher([], key => key == "Error_UnknownRequest" ? "Solicitud no disponible." : key);
        var result = await dispatcher.DispatchAsync(
            """{"id":"r2","method":"FAKE-PRIVATE-METHOD","payload":{}}""", CancellationToken.None);

        using var doc = JsonDocument.Parse(result.ReplyJson!);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("unknownRequest", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal("Solicitud no disponible.", doc.RootElement.GetProperty("error").GetString());
        Assert.DoesNotContain("FAKE-PRIVATE-METHOD", result.ReplyJson!);
        Assert.DoesNotContain("FAKE-PRIVATE-METHOD", result.LogMessage!);
    }

    [Fact]
    public async Task DispatchAsync_missing_method_returns_one_failure_for_valid_id()
    {
        var dispatcher = new BridgeRpcDispatcher([], key => key);
        var result = await dispatcher.DispatchAsync("""{"id":"r3","payload":{}}""", CancellationToken.None);

        Assert.Equal("r3", result.Id);
        Assert.NotNull(result.ReplyJson);
        using var doc = JsonDocument.Parse(result.ReplyJson!);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task DispatchAsync_malformed_json_has_no_reply()
    {
        var dispatcher = new BridgeRpcDispatcher([], key => key);
        var result = await dispatcher.DispatchAsync("{", CancellationToken.None);
        Assert.Null(result.Id);
        Assert.Null(result.ReplyJson);
        Assert.NotNull(result.LogMessage);
        Assert.Contains("Json", result.LogMessage);
    }

    [Fact]
    public void Constructor_rejects_duplicate_method_registration()
    {
        var first = new FakeHandler(["same"], (_, _, _) => Task.FromResult<object?>(null));
        var second = new FakeHandler(["same"], (_, _, _) => Task.FromResult<object?>(null));
        Assert.Throws<ArgumentException>(() => new BridgeRpcDispatcher([first, second], m => m));
    }

    [Fact]
    public async Task DispatchAsync_concurrent_requests_keep_their_own_ids()
    {
        var releaseSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHandler(["slow", "fast"], async (method, _, ct) =>
        {
            if (method == "slow")
                await releaseSlow.Task.WaitAsync(ct);
            return new { method };
        });
        var dispatcher = new BridgeRpcDispatcher([handler], m => m);

        Task<BridgeRpcDispatchResult> slow = dispatcher.DispatchAsync(
            """{"id":"slow-id","method":"slow","payload":{}}""", CancellationToken.None);
        BridgeRpcDispatchResult fast = await dispatcher.DispatchAsync(
            """{"id":"fast-id","method":"fast","payload":{}}""", CancellationToken.None);
        releaseSlow.SetResult();
        BridgeRpcDispatchResult slowResult = await slow;

        using var fastDoc = JsonDocument.Parse(fast.ReplyJson!);
        using var slowDoc = JsonDocument.Parse(slowResult.ReplyJson!);
        Assert.Equal("fast-id", fastDoc.RootElement.GetProperty("id").GetString());
        Assert.Equal("slow-id", slowDoc.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public async Task DispatchAsync_cancelled_request_has_no_late_reply()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHandler(["wait"], async (_, _, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return new { success = true };
        });
        var dispatcher = new BridgeRpcDispatcher([handler], m => m);
        using var cts = new CancellationTokenSource();

        Task<BridgeRpcDispatchResult> task = dispatcher.DispatchAsync(
            """{"id":"cancel-id","method":"wait","payload":{}}""", cts.Token);
        cts.Cancel();
        BridgeRpcDispatchResult result = await task;

        Assert.Equal("cancel-id", result.Id);
        Assert.Null(result.ReplyJson);
        Assert.Null(result.LogMessage);
    }
}


using VoltManager.WebView.Rpc;

namespace VoltManager.Tests;

public sealed class BridgeLifetimeTests
{
    [Fact]
    public void TryBeginAttach_IsIdempotent()
    {
        using var lifetime = new BridgeLifetime();

        Assert.True(lifetime.TryBeginAttach());
        Assert.False(lifetime.TryBeginAttach());
    }

    [Fact]
    public void Dispose_DetachesExactlyOnce_AndCancelsToken()
    {
        var lifetime = new BridgeLifetime();
        int detachCalls = 0;
        lifetime.RegisterDetach(() => detachCalls++);

        lifetime.Dispose();
        lifetime.Dispose();

        Assert.Equal(1, detachCalls);
        Assert.True(lifetime.Token.IsCancellationRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Dispose_SuppressesReplyFromInflightDispatch(bool handlerHonorsCancellation)
    {
        var handler = new WaitingHandler(handlerHonorsCancellation);
        var dispatcher = new BridgeRpcDispatcher([handler], method => $"Unknown method: {method}");
        using var lifetime = new BridgeLifetime();

        Task<BridgeRpcDispatchResult> dispatch = dispatcher.DispatchAsync(
            "{\"id\":\"req-1\",\"method\":\"wait\",\"payload\":{}}",
            lifetime.Token);

        CancellationToken token = await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(dispatch.IsCompleted);
        lifetime.Dispose();
        Assert.True(token.IsCancellationRequested);
        handler.Completion.SetResult(new { success = true });

        BridgeRpcDispatchResult result = await dispatch.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("req-1", result.Id);
        Assert.Null(result.ReplyJson);
    }

    private sealed class WaitingHandler(bool honorsCancellation) : IBridgeRpcHandler
    {
        public TaskCompletionSource<CancellationToken> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<object?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyCollection<string> Methods { get; } = ["wait"];

        public Task<object?> HandleAsync(string method, System.Text.Json.JsonElement payload, CancellationToken cancellationToken)
        {
            Task<object?> reply = honorsCancellation ? Completion.Task.WaitAsync(cancellationToken) : Completion.Task;
            Entered.SetResult(cancellationToken);
            return reply;
        }
    }
}

namespace VoltManager.WebView.Rpc;

public sealed record BridgeRpcDispatchResult(string? Id, string? ReplyJson, string? LogMessage)
{
    public bool ShouldReply => ReplyJson != null;

    public static BridgeRpcDispatchResult Success(string id, string replyJson)
        => new(id, replyJson, null);

    public static BridgeRpcDispatchResult Cancelled(string? id)
        => new(id, null, null);
}

using VoltManager.Bridge.Handlers;

namespace VoltManager;

internal sealed class ManualUpdatesHost(Func<CancellationToken, UpdateRpcHandler> createHandler) : IDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private UpdateRpcHandler? _handler;
    private bool _disposed;

    // Created on first dashboard use and reused by every replacement HostBridge.
    // Only the real window shutdown cancels a validated manual install.
    internal UpdateRpcHandler Handler => _handler ??= createHandler(_shutdown.Token);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
        _shutdown.Dispose();
    }
}

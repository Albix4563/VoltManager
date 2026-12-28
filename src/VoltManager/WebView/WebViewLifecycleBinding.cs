using VoltManager.Host;

namespace VoltManager.WebView;

internal sealed class WebViewLifecycleBinding<TSource> : IDisposable
    where TSource : class
{
    private readonly Action<TSource> _attach;
    private readonly Action<TSource> _detach;
    private TSource? _source;
    private bool _disposed;

    public WebViewLifecycleBinding(Action<TSource> attach, Action<TSource> detach)
    {
        _attach = attach;
        _detach = detach;
    }

    // The WPF getter may throw after BrowserProcessExited. This identity is purely managed.
    public TSource? Current => _source;
    public bool IsCurrent(object? sender) => sender != null && ReferenceEquals(sender, _source);

    public void Attach(TSource source)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ReferenceEquals(_source, source)) return;
        Detach();
        _source = source;
        _attach(source);
    }

    public void Detach()
    {
        TSource? retired = _source;
        _source = null; // Reject callbacks even if native unsubscribe reenters or fails.
        if (retired == null) return;
        try { _detach(retired); }
        catch (Exception ex) { Logger.Warn("Old WebView event cleanup failed: " + ex.Message); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Detach();
    }
}

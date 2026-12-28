namespace VoltManager.Services;

/// <summary>Dispatcher-owned deadline for one dashboard document; it holds no controller or timer while dormant.</summary>
internal sealed class DashboardMountWatchdog(Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private CancellationTokenSource? _pending;
    private ulong? _navigation;
    private bool _expectsDashboard, _mounted;
    internal bool CanReceiveCheckpoints { get; private set; }

    internal ulong? CurrentNavigation => _navigation;
    internal bool IsCurrentNavigation(ulong navigation) => _navigation == navigation;

    internal void Reset(ulong? navigation = null, bool dashboard = true)
    {
        _navigation = navigation;
        _expectsDashboard = navigation.HasValue && dashboard;
        _mounted = CanReceiveCheckpoints = false;
        StopDeadline();
    }

    internal void ContentLoading(ulong navigation)
    {
        if (_expectsDashboard && IsCurrentNavigation(navigation)) CanReceiveCheckpoints = true;
    }

    internal void Mounted()
    {
        if (!CanReceiveCheckpoints) return;
        _mounted = true;
        StopDeadline();
    }

    internal async Task OnNavigationSucceededAsync(ulong navigation, CancellationToken lifetime, Action expired)
    {
        if (!_expectsDashboard || !IsCurrentNavigation(navigation) || _mounted || _pending != null || lifetime.IsCancellationRequested) return;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _pending = pending;
        try
        {
            await _delay(TimeSpan.FromSeconds(7), pending.Token);
            // A timer tick may already be queued on the dispatcher when the user retries or parks.
            if (pending.IsCancellationRequested || !ReferenceEquals(_pending, pending)) return;
            Reset();
            expired();
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_pending, pending)) _pending = null; }
    }

    private void StopDeadline()
    {
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
    }
}

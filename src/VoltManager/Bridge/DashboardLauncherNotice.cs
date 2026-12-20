namespace VoltManager.Bridge;

// One latch per dashboard document, not a queue of events or launcher entries.
// A service thread racing the UI's Present either leaves it a notice or delivers its own, never both.
internal sealed class DashboardLauncherNotice
{
    private const int Hidden = 0, Pending = 1, Visible = 2;
    private int _state;

    internal bool DeferIfHidden() => Interlocked.CompareExchange(ref _state, Pending, Hidden) != Visible;
    internal void Hide() => Interlocked.CompareExchange(ref _state, Hidden, Visible);
    internal bool Present() => Interlocked.Exchange(ref _state, Visible) == Pending;
}

namespace VoltManager.Shell;

// Both methods run on the UI dispatcher. A tray-only MainWindow can pump the
// dispatcher from its constructor, before the notification icon is ready.
internal sealed class DeferredTrayNotice
{
    private Action? _show;
    private int _pending;

    internal void Request()
    {
        if (_show is null) _pending++;
        else _show();
    }

    internal void Attach(Action show)
    {
        _show = show;
        while (_pending > 0)
        {
            _pending--;
            show();
        }
    }
}

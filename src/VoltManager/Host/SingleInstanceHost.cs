namespace VoltManager.Services;

internal sealed class SingleInstanceHost
{
    private static string MutexName => ValidationEnvironment.NamedObject("VoltManager_SingleInstance_Mutex");
    private static string ShowEventName => ValidationEnvironment.NamedObject("VoltManager_ShowWindow_Event");

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;

    internal bool TryStart(string? startupCommand, Action show)
    {
        _mutex = new Mutex(true, MutexName, out bool ownMutex);
        if (!ownMutex)
        {
            try
            {
                using var forward = EventWaitHandle.OpenExisting(startupCommand == null
                    ? ShowEventName
                    : RemoteCommandProtocol.EventName(startupCommand));
                forward.Set();
            }
            catch (Exception ex) { Logger.Warn("Could not signal existing instance: " + ex.Message); }
            Interlocked.Exchange(ref _mutex, null)?.Dispose();
            return false;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => show(), null, -1, false);
        return true;
    }

    internal void UnregisterShowWait() => Interlocked.Exchange(ref _showWait, null)?.Unregister(null);

    internal void DisposeShowEvent() => Interlocked.Exchange(ref _showEvent, null)?.Dispose();

    // Called on the dispatcher thread that acquired the mutex.
    internal void ReleaseMutex()
    {
        using var mutex = Interlocked.Exchange(ref _mutex, null);
        if (mutex == null) return;
        try { mutex.ReleaseMutex(); }
        catch (ApplicationException) { /* best-effort: process state can race during crash cleanup. */ }
    }
}

using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace VoltManager.Host;

/// <summary>
/// Listens for plan commands signalled by the non-elevated jump-list helper
/// (VoltManagerPlanSwitch.exe). One named auto-reset event per command key.
/// </summary>
public sealed class RemoteCommandService : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<string, ICommandSignal> _openSignal;
    private List<Registration> _waits = new();
    private bool _disposed;

    internal interface ICommandSignal : IDisposable
    {
        Action Register(Action callback);
    }

    private sealed class NativeCommandSignal(EventWaitHandle signal) : ICommandSignal
    {
        public Action Register(Action callback)
        {
            var wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => callback(), null, -1, false);
            return () => wait.Unregister(null);
        }

        public void Dispose() => signal.Dispose();
    }

    private sealed class Registration(ICommandSignal signal)
    {
        public ICommandSignal Signal { get; } = signal;
        public Action? Unregister { get; set; }
    }

    public RemoteCommandService() : this(OpenSignal) { }

    internal RemoteCommandService(Func<string, ICommandSignal> openSignal) => _openSignal = openSignal;

    /// <summary>Fired on a thread-pool thread with the received command key.</summary>
    public event Action<string>? CommandReceived;

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_waits.Count != 0) return;

            // The batch is both the set of owned handles and the identity checked by callbacks.
            var pending = new List<Registration>(RemoteCommandProtocol.AllKeys.Length);
            try
            {
                foreach (string key in RemoteCommandProtocol.AllKeys)
                {
                    var registration = new Registration(_openSignal(key));
                    pending.Add(registration); // Own the event even if wait registration fails.
                    registration.Unregister = registration.Signal.Register(() => Dispatch(pending, key));
                }
                _waits = pending;
            }
            catch
            {
                Release(pending);
                throw;
            }
        }
    }

    private void Dispatch(List<Registration> batch, string key)
    {
        Action<string>? received;
        lock (_gate)
        {
            // A native callback can arrive during Start. Observe its outcome before
            // accepting the signal; rolled-back or retired waits cannot deliver it.
            if (!ReferenceEquals(batch, _waits)) return;
            received = CommandReceived;
        }
        // Subscribers can enter the UI dispatcher or stop the service themselves.
        received?.Invoke(key);
    }

    private static ICommandSignal OpenSignal(string key)
    {
        EventWaitHandleSecurity security = CreateEventSecurity();
        var evt = EventWaitHandleAcl.Create(
            false, EventResetMode.AutoReset,
            ValidationEnvironment.NamedObject(RemoteCommandProtocol.EventName(key)), out _, security);
        return new NativeCommandSignal(evt);
    }

    internal static EventWaitHandleSecurity CreateEventSecurity()
    {
        SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Current Windows user SID is unavailable.");
        var security = new EventWaitHandleSecurity();
        security.AddAccessRule(new EventWaitHandleAccessRule(
            currentUser,
            EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize,
            AccessControlType.Allow));
        security.AddAccessRule(new EventWaitHandleAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            EventWaitHandleRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new EventWaitHandleAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            EventWaitHandleRights.FullControl,
            AccessControlType.Allow));
        return security;
    }

    public void Stop() => StopCore(dispose: false);

    public void Dispose() => StopCore(dispose: true);

    private void StopCore(bool dispose)
    {
        lock (_gate)
        {
            if (dispose) _disposed = true;
            if (_waits.Count == 0) return;

            var registrations = _waits;
            _waits = new();
            // Serialize teardown with Start so a new batch cannot open the same names
            // while old waits can still consume signals. Unregister(null) does not drain callbacks.
            Release(registrations);
        }
    }

    private static void Release(List<Registration> registrations)
    {
        foreach (var registration in registrations)
        {
            try { registration.Unregister?.Invoke(); }
            catch { /* Continue releasing the other registrations. */ }
        }
        foreach (var registration in registrations)
        {
            try { registration.Signal.Dispose(); }
            catch { /* Continue cleanup and preserve the original Start failure. */ }
        }
    }
}

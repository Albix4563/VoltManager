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
    private readonly List<Registration> _pendingRelease = new();
    private bool _disposed;

    internal interface ICommandSignal : IDisposable
    {
        Func<bool> Register(Action callback);
    }

    private sealed class NativeCommandSignal(EventWaitHandle signal) : ICommandSignal
    {
        public Func<bool> Register(Action callback)
        {
            var wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => callback(), null, -1, false);
            return () => wait.Unregister(null);
        }

        public void Dispose() => signal.Dispose();
    }

    private sealed class Registration(ICommandSignal signal)
    {
        public ICommandSignal Signal { get; } = signal;
        public Func<bool>? Unregister { get; set; }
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
            if (!ReleasePending())
                throw new InvalidOperationException("Previous remote command listeners could not be released; no new listeners were started.");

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
                _pendingRelease.AddRange(pending);
                ReleasePending();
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
            if (_waits.Count != 0)
            {
                _pendingRelease.AddRange(_waits);
                _waits = new();
            }

            // Serialize teardown with Start so a new batch cannot open the same names
            // while old waits can still consume signals. Unregister(null) does not drain callbacks.
            ReleasePending();
        }
    }

    private bool ReleasePending()
    {
        foreach (var registration in _pendingRelease)
        {
            if (registration.Unregister is not { } unregister) continue;
            try
            {
                if (unregister()) registration.Unregister = null;
            }
            catch { /* Keep an unconfirmed wait pending and continue with the other registrations. */ }
        }

        _pendingRelease.RemoveAll(static registration =>
        {
            // Closing the wrapper does not certify that the wait was disarmed.
            if (registration.Unregister != null) return false;
            try
            {
                registration.Signal.Dispose();
                return true;
            }
            catch { return false; }
        });
        return _pendingRelease.Count == 0;
    }
}

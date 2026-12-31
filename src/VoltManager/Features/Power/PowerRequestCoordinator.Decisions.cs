using VoltManager.Features.Monitoring;
using VoltManager.Host;
using VoltManager.Models;

namespace VoltManager.Features.Power;

public sealed partial class PowerRequestCoordinator
{
    // One writer from decision inputs through the observed plan, settings, and reason.
    // Order: decision gate -> epoch or lower service locks. Settings observers may run
    // under PowerPlanService's lock, so their sampling callback never takes this gate.
    private readonly object _decisionGate = new();
    private readonly Queue<PlanEvent> _planEvents = new();
    private bool _deliveringPlanEvents;
    private long _stopRevision;
    private bool _disposed;
    private int _pendingStoppedAwake;
    private readonly Action<Action> _queueMaintenance;
    private SamplingUpdate? _pendingSamplingUpdate;
    private int _maintenanceQueued;

    private sealed record SamplingUpdate(Action<TimeSpan> SetMonitorInterval, CancellationToken Epoch);
    private sealed record PlanEvent(CancellationToken Epoch, Action Deliver, Action? Complete);

    private T RunPlanDecision<T>(Func<T> decision, Func<T> onReentry)
    {
        // A dependency can notify synchronously, including after applying a plan.
        // Do not admit a nested decision or throw into an in-progress transaction.
        if (System.Threading.Monitor.IsEntered(_decisionGate))
        {
            Logger.Warn("Ignored a reentrant power-plan decision.");
            return onReentry();
        }

        try
        {
            lock (_decisionGate)
                return decision();
        }
        finally
        {
            DeliverPlanEvents();
        }
    }

    private void RunPlanDecision(Action decision) => RunPlanDecision(() =>
    {
        decision();
        return true;
    }, static () => false);

    private T RunCurrentPlanDecision<T>(Func<CancellationToken, T> decision, Func<T> noDecision)
    {
        if (!TryGetEpoch(out var epoch)) return noDecision();
        return RunPlanDecision(() => _lifecycle.IsCurrent(epoch) ? decision(epoch) : noDecision(), noDecision);
    }

    private void RunCurrentPlanDecision(Action<CancellationToken> decision) => RunCurrentPlanDecision(epoch =>
    {
        decision(epoch);
        return true;
    }, static () => false);

    private bool RevokePlanEpoch(bool dispose)
    {
        bool stopped = false;
        lock (_epochGate)
        {
            if (!_disposed)
            {
                _stopRevision++;
                _epochToken = null;
                Interlocked.Exchange(ref _pendingSamplingUpdate, null);
                stopped = _lifecycle.Stop();
                if (stopped) Volatile.Write(ref _pendingStoppedAwake, 1);
                if (dispose)
                {
                    _disposed = true;
                    _lifecycle.Dispose();
                }
            }
        }

        // Shutdown must not wait behind native I/O that was already admitted.
        if (Volatile.Read(ref _pendingStoppedAwake) != 0)
        {
            if (System.Threading.Monitor.IsEntered(_decisionGate) ||
                !System.Threading.Monitor.TryEnter(_decisionGate))
                QueueMaintenance();
            else
            {
                try { ReleaseStoppedAwake(); }
                catch (Exception ex) { Logger.Error("Power-plan stop cleanup failed", ex); }
                finally { System.Threading.Monitor.Exit(_decisionGate); }
            }
        }
        return stopped;
    }

    private void ReleaseStoppedAwake()
    {
        if (Interlocked.Exchange(ref _pendingStoppedAwake, 0) == 0) return;
        try { SetAppProfileKeepAwakeRequest(false); }
        catch
        {
            Volatile.Write(ref _pendingStoppedAwake, 1);
            throw;
        }
    }

    private void EnqueuePlanEvent<T>(Action<T>? handlers, T payload)
    {
        if (handlers == null || !TryGetEpoch(out CancellationToken epoch)) return;
        QueuePlanEvent(epoch, handlers, payload);
    }

    private void QueuePlanEvent<T>(CancellationToken epoch, Action<T> handlers, T payload, Action? complete = null)
    {
        _planEvents.Enqueue(new PlanEvent(epoch, () =>
        {
            foreach (Action<T> subscriber in handlers.GetInvocationList())
            {
                try { subscriber(payload); }
                catch (Exception ex) { Logger.Error("Power-plan event subscriber failed", ex); }
            }
        }, complete));
    }

    private bool DeferForExpiryObservers(CancellationToken epoch, DateTime now, Action resume)
    {
        if (ManualOverrideChanged is not { } subscribers) return false;

        // Expiry observers can replace the override before dependent votes. Preserve
        // FIFO order and the tick owner, but do not hold the decision gate for observers.
        QueuePlanEvent(epoch, subscribers, (ManualOverride?)null, () =>
        {
            try
            {
                if (!_lifecycle.IsCurrent(epoch)) return;
                RunPlanDecision(() =>
                {
                    if (!_lifecycle.IsCurrent(epoch)) return;
                    PublishCpuAutomationState(now);
                    resume();
                });
            }
            finally
            {
                EndAutomationTick(epoch);
            }
        });
        return true;
    }

    private void DeliverPlanEvents()
    {
        lock (_decisionGate)
        {
            if (_deliveringPlanEvents || _planEvents.Count == 0) return;
            _deliveringPlanEvents = true;
        }

        // Exactly one reader preserves commit order, without invoking subscribers
        // under the gate or requiring a later request to wait for an older subscriber.
        while (true)
        {
            PlanEvent next;
            lock (_decisionGate)
            {
                if (_planEvents.Count == 0)
                {
                    _deliveringPlanEvents = false;
                    return;
                }
                next = _planEvents.Dequeue();
            }
            try
            {
                if (_lifecycle.IsCurrent(next.Epoch)) next.Deliver();
            }
            finally
            {
                // A skipped expiry still owns a retired tick until its completion.
                try { next.Complete?.Invoke(); }
                catch (Exception ex) { Logger.Error("Power-plan event continuation failed", ex); }
            }
        }
    }

    public void UpdateSamplingPeriod(MonitorService monitor) => RequestSamplingPeriodUpdate(monitor.SetInterval);

    internal void RequestSamplingPeriodUpdate(Action<TimeSpan> setMonitorInterval)
    {
        lock (_epochGate)
        {
            if (_epochToken is not { } epoch || !_lifecycle.IsCurrent(epoch)) return;
            Interlocked.Exchange(ref _pendingSamplingUpdate, new SamplingUpdate(setMonitorInterval, epoch));
        }

        QueueMaintenance();
    }

    private bool HasPendingMaintenance => Volatile.Read(ref _pendingStoppedAwake) != 0 ||
        Volatile.Read(ref _pendingSamplingUpdate) != null;

    private void QueueMaintenance()
    {
        if (Interlocked.CompareExchange(ref _maintenanceQueued, 1, 0) != 0) return;
        _queueMaintenance(ApplyPendingMaintenance);
    }

    private void ApplyPendingMaintenance()
    {
        bool releaseFailed = false;
        try
        {
            while (HasPendingMaintenance)
            {
                RunPlanDecision(() =>
                {
                    try { ReleaseStoppedAwake(); }
                    catch
                    {
                        releaseFailed = true;
                        throw;
                    }

                    var update = Interlocked.Exchange(ref _pendingSamplingUpdate, null);
                    if (update != null && _lifecycle.IsCurrent(update.Epoch))
                        UpdateSamplingPeriodCore(update.SetMonitorInterval); // Reads the latest settings under the gate.
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Power-plan maintenance failed", ex);
        }
        finally
        {
            Volatile.Write(ref _maintenanceQueued, 0);
            // Do not spin on release failures. Stop, Dispose or the next Start can retry.
            if (!releaseFailed && HasPendingMaintenance) QueueMaintenance();
        }
    }
}

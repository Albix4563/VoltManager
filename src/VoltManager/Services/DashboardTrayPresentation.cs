using System.Globalization;

namespace VoltManager.Services;

/// <summary>One explicit tray-open request. Its deadlines belong to the click, not a document or navigation.</summary>
internal sealed class DashboardTrayPresentation : IDisposable
{
    private readonly CancellationTokenSource _lifetime;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeProvider _clock;
    private long _activeSince;
    private TimeSpan _previouslyVisible;
    private CancellationTokenSource? _deadlines;
    private bool _paused, _slowFired, _redirectScheduler;
    private object? _core;
    private ulong _navigation;
    private long _sequence;
    private string? _token;

    internal DashboardTrayPresentation(string target, CancellationToken epoch,
        Func<TimeSpan, CancellationToken, Task>? delay = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _activeSince = _clock.GetTimestamp();
        Target = target;
        Epoch = epoch;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(epoch);
        _delay = delay ?? Task.Delay;
    }

#if VOLTMANAGER_VALIDATION_HOOKS
    internal bool IsOrdinaryWarmLayoutTrial { get; set; }
#endif
    internal string Target { get; private set; }
    internal CancellationToken Epoch { get; }
    private TimeSpan VisibleElapsed => _previouslyVisible + (_paused ? TimeSpan.Zero : _clock.GetElapsedTime(_activeSince));
    internal bool Expired => VisibleElapsed >= TimeSpan.FromSeconds(15);

    internal void RequestScheduler(bool mounted = false)
    {
        if (Target == DashboardRouteSession.Scheduler && !mounted) return;
        Target = DashboardRouteSession.Scheduler;
        // A visible document may already have a sidebar click in flight even when
        // its last checkpoint is Scheduler. Deliver this newer redirect with its new token.
        _redirectScheduler = mounted;
        Disarm();
    }

    internal bool TakeSchedulerRedirect()
    {
        bool redirect = _redirectScheduler;
        _redirectScheduler = false;
        return redirect;
    }

    private void Disarm() { _core = null; _token = null; }
    internal void ResetDocument() { Disarm(); _redirectScheduler = false; }

    internal bool TryArm(object core, ulong navigation, out string token)
    {
        token = "";
        if (_paused || _lifetime.IsCancellationRequested || Expired || (ReferenceEquals(_core, core) && _navigation == navigation)) return false;
        _core = core;
        _navigation = navigation;
        token = _token = (++_sequence).ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private bool ReadSignal(object core, ulong navigation, string kind, string wire, out string actual)
    {
        actual = "";
        if (_paused || _lifetime.IsCancellationRequested || Expired || !ReferenceEquals(_core, core) || navigation != _navigation ||
            _token is null || wire.Length > 96 || !wire.EndsWith('"')) return false;
        string prefix = DashboardRouteSession.JsonPrefix + kind + ":" + _token + ":";
        if (!wire.StartsWith(prefix, StringComparison.Ordinal)) return false;
        actual = wire[prefix.Length..^1];
        return true;
    }

    internal bool TrySelect(object core, ulong navigation, DashboardRouteSession route, string wire)
    {
        // A mount, capability fallback or ordinary checkpoint is not a newer user intent.
        // The separate, canonical checkpoint must precede the token-bound choice.
        if (!route.Mounted || route.SchedulerPending || !ReadSignal(core, navigation, "select", wire, out var selected) ||
            selected == Target || selected != route.CommittedRoute) return false;
        Target = selected;
        Disarm();
        return true;
    }

    internal bool Accept(object core, ulong navigation, string committed, string wire, out string actual)
    {
        if (!ReadSignal(core, navigation, "ready", wire, out actual)) return false;
        // The document confirms a usable blocker directly. Otherwise require its independent
        // router checkpoint as well. These are the only two confirmed-no-battery destinations.
        return actual is "setup" or "welcome" or "extra-plans" || actual == committed && (
            actual == Target || (Target, actual) is ("monitoring/battery", "monitoring/hardware") or
            ("power-plans/source/battery", "power-plans/source"));
    }

    internal Task StartDeadlines(Action slow, Action timeout)
    {
        if (_lifetime.IsCancellationRequested || _deadlines != null) return Task.CompletedTask;
        if (_paused) { _activeSince = _clock.GetTimestamp(); _paused = false; }
        _deadlines = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _deadlines.Token;
        var elapsed = VisibleElapsed;
        return Task.WhenAll(
            _slowFired ? Task.CompletedTask : Wait(TimeSpan.FromSeconds(4) - elapsed, token, () => { _slowFired = true; slow(); }),
            Wait(TimeSpan.FromSeconds(15) - elapsed, token, timeout));
    }

    // Minimize/coverage keeps this controller and target. Time spent with no usable
    // foreground surface is not a load failure; no deadline runs in the background.
    internal void PauseDeadlines()
    {
        if (_paused) return;
        _previouslyVisible = VisibleElapsed;
        _paused = true;
        Disarm(); // A ready message queued before suspension cannot complete after return.
        StopDeadlines();
    }

    private async Task Wait(TimeSpan remaining, CancellationToken token, Action action)
    {
        try
        {
            await _delay(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, token);
            if (!token.IsCancellationRequested) action();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void StopDeadlines()
    {
        var pending = _deadlines;
        _deadlines = null;
        pending?.Cancel();
        pending?.Dispose();
    }

    public void Dispose()
    {
        ResetDocument();
        StopDeadlines();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}

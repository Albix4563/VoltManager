using System.Globalization;

namespace VoltManager.Services;

/// <summary>One explicit tray-open request. Its deadlines belong to the click, not a document or navigation.</summary>
internal sealed class DashboardTrayPresentation : IDisposable
{
    private readonly CancellationTokenSource _lifetime;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeProvider _clock;
    private readonly long _started;
    private object? _core;
    private ulong _navigation;
    private long _sequence;
    private string? _token;

    internal DashboardTrayPresentation(string target, CancellationToken epoch,
        Func<TimeSpan, CancellationToken, Task>? delay = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _started = _clock.GetTimestamp();
        Target = target;
        Epoch = epoch;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(epoch);
        _delay = delay ?? Task.Delay;
    }

    internal string Target { get; private set; }
    internal CancellationToken Epoch { get; }
    internal bool Expired => _clock.GetElapsedTime(_started) >= TimeSpan.FromSeconds(15);
    internal bool ShellPresented { get; set; }
    internal void RequestScheduler()
    {
        if (Target == DashboardRouteSession.Scheduler) return;
        Target = DashboardRouteSession.Scheduler;
        ResetDocument();
    }

    internal void ResetDocument() { _core = null; _token = null; }

    internal bool TryArm(object core, ulong navigation, out string token)
    {
        token = "";
        if (_lifetime.IsCancellationRequested || Expired || (ReferenceEquals(_core, core) && _navigation == navigation)) return false;
        _core = core;
        _navigation = navigation;
        token = _token = (++_sequence).ToString(CultureInfo.InvariantCulture);
        return true;
    }

    internal bool Accept(object core, ulong navigation, string committed, string wire, out string actual)
    {
        actual = "";
        if (_lifetime.IsCancellationRequested || Expired || !ReferenceEquals(_core, core) || navigation != _navigation ||
            _token is null || wire.Length > 96 || !wire.EndsWith('"')) return false;
        string prefix = DashboardRouteSession.JsonPrefix + "ready:" + _token + ":";
        if (!wire.StartsWith(prefix, StringComparison.Ordinal)) return false;
        actual = wire[prefix.Length..^1];
        // The document confirms a usable blocker directly. Otherwise require its independent
        // router checkpoint as well. These are the only two confirmed-no-battery destinations.
        return actual is "setup" or "welcome" or "extra-plans" || actual == committed && (
            actual == Target || (Target, actual) is ("monitoring/battery", "monitoring/hardware") or
            ("power-plans/source/battery", "power-plans/source"));
    }

    internal Task StartDeadlines(Action slow, Action timeout) =>
        Task.WhenAll(Wait(4, slow), Wait(15, timeout));

    private async Task Wait(int seconds, Action action)
    {
        var token = _lifetime.Token;
        try
        {
            await _delay(TimeSpan.FromSeconds(seconds), token);
            if (!token.IsCancellationRequested) action();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        ResetDocument();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}

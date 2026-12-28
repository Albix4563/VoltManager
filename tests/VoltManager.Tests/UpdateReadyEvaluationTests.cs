
using VoltManager.Features.Updates;

namespace VoltManager.Tests;

public sealed class UpdateReadyEvaluationTests
{
    [Theory]
    [InlineData("""{"result":{"type":"boolean","value":true}}""", true)]
    [InlineData("""{"result":{"type":"boolean","value":false}}""", false)]
    // ExecuteScriptAsync's serialization of a pending promise must never count as ready.
    [InlineData("""{"result":{"type":"object","value":{}}}""", false)]
    [InlineData("""{"result":{"type":"object","subtype":"error"},"exceptionDetails":{"text":"Uncaught"}}""", false)]
    [InlineData("""{}""", false)]
    public void Readiness_requires_a_resolved_true_evaluation(string response, bool expected)
        => Assert.Equal(expected, UpdateReadyNotifier.IsConfirmedEvaluation(response));

    [Fact]
    public async Task Ready_signal_is_sent_once_and_ignores_subsequent_navigations()
    {
        string sessionId = UpdateSessionProtocol.NewId();
        var signaled = new List<string>();
        var core = new object();
        int evals = 0;

        var notifier = new UpdateReadyNotifier(
            justUpdated: true,
            startMinimized: false,
            isDashboardLoadFailed: () => false,
            isVisible: () => true,
            isCurrentCore: c => ReferenceEquals(c, core),
            isCurrentNavigation: nav => nav == 1,
            getEpoch: () => CancellationToken.None,
            getCommandLineArgs: () => ["VoltManager.exe", UpdateSessionProtocol.SessionArgument, sessionId],
            signalReady: id => { signaled.Add(id); return true; });

        await notifier.NotifyNavigationCompletedAsync(
            core, 1, true, () => "https://app.local/index.html",
            (_, _) => { evals++; return Task.FromResult("""{"result":{"type":"boolean","value":true}}"""); });

        await notifier.NotifyNavigationCompletedAsync(
            core, 2, true, () => "https://app.local/index.html",
            (_, _) => { evals++; return Task.FromResult("""{"result":{"type":"boolean","value":true}}"""); });

        Assert.Equal([sessionId], signaled);
        Assert.Equal(1, evals);
    }

    [Fact]
    public async Task Ready_signal_is_suppressed_when_core_changes_during_evaluation()
    {
        string sessionId = UpdateSessionProtocol.NewId();
        object currentCore = new();
        object initialCore = currentCore;
        var gate = new TaskCompletionSource<string>();
        int signals = 0;

        var notifier = new UpdateReadyNotifier(
            justUpdated: true,
            startMinimized: false,
            isDashboardLoadFailed: () => false,
            isVisible: () => true,
            isCurrentCore: c => ReferenceEquals(c, currentCore),
            isCurrentNavigation: _ => true,
            getEpoch: () => CancellationToken.None,
            getCommandLineArgs: () => ["VoltManager.exe", UpdateSessionProtocol.SessionArgument, sessionId],
            signalReady: _ => { signals++; return true; });

        Task run = notifier.NotifyNavigationCompletedAsync(
            initialCore, 1, true, () => "https://app.local/index.html", (_, _) => gate.Task);

        currentCore = new object();
        gate.SetResult("""{"result":{"type":"boolean","value":true}}""");
        await run;

        Assert.Equal(0, signals);
    }

    [Fact]
    public async Task Ready_signal_is_suppressed_when_navigation_changes_during_evaluation()
    {
        string sessionId = UpdateSessionProtocol.NewId();
        var core = new object();
        ulong currentNavigation = 1;
        var gate = new TaskCompletionSource<string>();
        int signals = 0;

        var notifier = new UpdateReadyNotifier(
            justUpdated: true,
            startMinimized: false,
            isDashboardLoadFailed: () => false,
            isVisible: () => true,
            isCurrentCore: c => ReferenceEquals(c, core),
            isCurrentNavigation: nav => nav == currentNavigation,
            getEpoch: () => CancellationToken.None,
            getCommandLineArgs: () => ["VoltManager.exe", UpdateSessionProtocol.SessionArgument, sessionId],
            signalReady: _ => { signals++; return true; });

        Task run = notifier.NotifyNavigationCompletedAsync(
            core, 1, true, () => "https://app.local/index.html", (_, _) => gate.Task);

        currentNavigation = 2;
        gate.SetResult("""{"result":{"type":"boolean","value":true}}""");
        await run;

        Assert.Equal(0, signals);
    }

    [Fact]
    public async Task Failed_signal_leaves_notifier_eligible_for_retry_on_next_navigation()
    {
        string sessionId = UpdateSessionProtocol.NewId();
        var core = new object();
        int attempts = 0;

        var notifier = new UpdateReadyNotifier(
            justUpdated: true,
            startMinimized: false,
            isDashboardLoadFailed: () => false,
            isVisible: () => true,
            isCurrentCore: c => ReferenceEquals(c, core),
            isCurrentNavigation: _ => true,
            getEpoch: () => CancellationToken.None,
            getCommandLineArgs: () => ["VoltManager.exe", UpdateSessionProtocol.SessionArgument, sessionId],
            signalReady: _ => ++attempts >= 2);

        await notifier.NotifyNavigationCompletedAsync(
            core, 1, true, () => "https://app.local/index.html",
            (_, _) => Task.FromResult("""{"result":{"type":"boolean","value":true}}"""));
        await notifier.NotifyNavigationCompletedAsync(
            core, 2, true, () => "https://app.local/index.html",
            (_, _) => Task.FromResult("""{"result":{"type":"boolean","value":true}}"""));
        await notifier.NotifyNavigationCompletedAsync(
            core, 3, true, () => "https://app.local/index.html",
            (_, _) => Task.FromResult("""{"result":{"type":"boolean","value":true}}"""));

        Assert.Equal(2, attempts);
    }
}

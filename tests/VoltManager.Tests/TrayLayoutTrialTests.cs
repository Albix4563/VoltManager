using System.IO;
using System.Text.Json;
using VoltManager.WindowsHarness;

namespace VoltManager.Tests;

public sealed class TrayLayoutTrialTests
{
    private static readonly LayoutSnapshot Good = new(true, true, true, true, true, true, 864, 620);

    private static readonly string FreshFolder = Path.Combine(Path.GetTempPath(), "VoltProfileScope", "WebView2");

    private sealed class Surface
    {
        internal LayoutSnapshot Layout = Good;
        internal Action? Listener;
        internal Action? DuringSubscribe;
        internal bool Expired;
        internal Task Native = Task.CompletedTask;
        internal int Calls;
        internal int Subscriptions;
        internal bool InEvent, CalledInEvent;
        internal readonly CancellationTokenSource Life = new();
        internal Task Probe(TrayLayoutTrial trial, bool startup = false) =>
            trial.EnsureAsync(startup, () => Layout, () => Expired, notify =>
            {
                Assert.Null(Listener);
                Listener = notify;
                Subscriptions++;
                DuringSubscribe?.Invoke();
                return () => Listener = null;
            }, Life.Token, () => { Calls++; CalledInEvent |= InEvent; return Native; });
        internal void Pulse()
        {
            InEvent = true;
            try { Listener?.Invoke(); }
            finally { InEvent = false; }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ControlAndFirstLaunchNeverWaitOrSchedule(bool gated, bool startup)
    {
        var row = new TrayLayoutTrial(gated);
        row.RecordFreshFolder(FreshFolder);
        var s = new Surface { Layout = Good with { Loaded = false, WidthDip = 0 } };
        Assert.True(s.Probe(row, startup).IsCompletedSuccessfully);
        Assert.Equal(1, s.Calls);
        Assert.Equal(0, s.Subscriptions);
        Assert.False(row.WaitedForLayout);
        Assert.False((startup ? row.StartupPreEnsure : row.ReopenPreEnsure)!.Ready);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARequestedFreshFolderAndTwoValidEnsuresDoNotProveRuntimeProfileOwnership(bool gated)
    {
        var row = new TrayLayoutTrial(gated);
        row.RecordFreshFolder(FreshFolder);
        var s = new Surface();
        Assert.True(s.Probe(row, true).IsCompletedSuccessfully);
        Assert.True(s.Probe(row).IsCompletedSuccessfully);
        Assert.StartsWith("ineligible:", row.Scope);
    }

    [Fact]
    public void AlreadyReadyGatedArmMakesTheSdkCallInline()
    {
        var row = new TrayLayoutTrial(true);
        row.RecordFreshFolder(FreshFolder);
        var s = new Surface();
        Assert.True(s.Probe(row, true).IsCompletedSuccessfully);
        Assert.True(row.VerifyRuntimeProfile(true, () => FreshFolder + Path.DirectorySeparatorChar));
        Assert.True(s.Probe(row).IsCompletedSuccessfully);
        Assert.True(row.VerifyRuntimeProfile(false, () => FreshFolder.ToUpperInvariant()
            .Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        Assert.Equal(0, s.Subscriptions);
        Assert.Equal(2, s.Calls);
        Assert.Equal("already-ready", row.GateOutcome);
        Assert.Equal("eligible", row.Scope);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EitherForeignOrUnreadableRuntimeFolderDisqualifiesTheRowWithoutReportingPaths(bool startup, bool unreadable)
    {
        var row = new TrayLayoutTrial(false);
        row.RecordFreshFolder(FreshFolder);
        var s = new Surface();
        Assert.True(s.Probe(row, true).IsCompletedSuccessfully);
        Assert.True(s.Probe(row).IsCompletedSuccessfully);
        Assert.True(row.VerifyRuntimeProfile(!startup, () => FreshFolder));
        Assert.StartsWith("ineligible:", row.Scope); // A match on only one live core is not enough.
        string other = FreshFolder + "-private";
        Assert.False(row.VerifyRuntimeProfile(startup, () => unreadable ? throw new IOException(other) : other));
        Assert.True(row.Blocked);
        Assert.StartsWith("ineligible:", row.Scope);
        Assert.DoesNotContain("VoltProfileScope", JsonSerializer.Serialize(row));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SynchronousRecheckDoesNotClaimADeferredLayoutEvenIfTheSdkIsPending(bool signal, bool pendingSdk)
    {
        var row = new TrayLayoutTrial(true);
        var sdk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var s = new Surface { Layout = Good with { SourceIsOwner = false }, Native = pendingSdk ? sdk.Task : Task.CompletedTask };
        s.DuringSubscribe = () => { s.Layout = Good; if (signal) s.Pulse(); };
        var task = s.Probe(row);
        Assert.Equal(!pendingSdk, task.IsCompletedSuccessfully);
        Assert.False(row.ReopenAtGate!.Ready);
        Assert.True(row.ReopenPreEnsure!.Ready);
        Assert.False(row.WaitedForLayout);
        Assert.Equal("already-ready", row.GateOutcome);
        Assert.Equal(1, s.Subscriptions);
        Assert.Null(s.Listener);
        sdk.SetResult();
        await task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    // A real dispatcher serializes events and queued continuations. Control those turns explicitly:
    // Thread.Sleep/Task.Yield on xUnit's thread pool cannot establish the race we want to exercise.
    private sealed class UiQueue : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Resume, object? State)> _entries = new();
        public override void Post(SendOrPostCallback d, object? state) => _entries.Enqueue((d, state));
        internal void Run(Action action)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { action(); }
            finally { SetSynchronizationContext(previous); }
        }
        internal void Drain() { while (_entries.TryDequeue(out var item)) item.Resume(item.State); }
        internal int Count => _entries.Count;
    }

    [Fact]
    public void UnrelatedLayoutAndPausedVisibilityNeverAuthorizeEnsure()
    {
        var row = new TrayLayoutTrial(true);
        var s = new Surface { Layout = Good with { ArrangeValid = false } };
        var ui = new UiQueue();
        ui.Run(() =>
        {
            var pending = s.Probe(row);
            s.Pulse(); s.Pulse();
            Assert.Equal(1, ui.Count);
            ui.Drain();
            Assert.Equal(0, s.Calls);
            s.Layout = Good with { OwnerVisible = false };
            s.Expired = true; // Explicitly do not treat a hidden surface as a timeout.
            s.Pulse(); ui.Drain();
            Assert.False(pending.IsCompleted);
            Assert.NotEqual("timeout", row.GateOutcome);
            s.Expired = false; s.Layout = Good;
            s.Pulse(); s.Pulse();
            Assert.Equal(0, s.Calls);
            ui.Drain();
            Assert.True(pending.IsCompletedSuccessfully);
            Assert.False(s.CalledInEvent);
            Assert.Equal(1, s.Calls);
            Assert.Null(s.Listener);
            Assert.Equal("waited-then-ready", row.GateOutcome);
            Assert.True(row.GateWaitMs >= 0);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuedNaturalLayoutCannotBeatRetirementOrTheExistingVisibleDeadline(bool timeout)
    {
        var row = new TrayLayoutTrial(true);
        var s = new Surface { Layout = Good with { Loaded = false } };
        var ui = new UiQueue();
        ui.Run(() =>
        {
            var pending = s.Probe(row);
            s.Layout = Good;
            s.Pulse(); // Eligible in event, no SDK call until the queued dispatcher turn.
            if (timeout) s.Expired = true;
            else s.Layout = Good with { Current = false };
            ui.Drain();
            Assert.Equal(timeout ? "timeout" : "retired", row.GateOutcome);
            Assert.Equal(0, s.Calls);
            Assert.Null(row.ReopenPreEnsure);
            if (timeout) s.Life.Cancel(); // Simulate retirement by the ordinary visible deadline.
            ui.Drain();
            Assert.True(pending.IsCanceled);
            Assert.Null(s.Listener);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HardRetirementOrVisibleTimeoutUnsubscribesWithoutCallingTheSdk(bool timeout)
    {
        var row = new TrayLayoutTrial(true);
        var s = new Surface { Layout = Good with { MeasureValid = false } };
        var pending = s.Probe(row);
        Assert.NotNull(s.Listener);
        s.Expired = timeout;
        if (timeout) row.SawVisibleTimeout(); // existing request's timeout, not a new wall timer
        s.Life.Cancel();
        Assert.Null(s.Listener);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(timeout ? "timeout" : "retired", row.GateOutcome);
        Assert.StartsWith("ineligible:", row.Scope);
        Assert.Equal(0, s.Calls);
        Assert.Null(row.ReopenPreEnsure);
    }

    [Fact]
    public void ShutdownLatchesRetirementEvenWhenTheDispatcherNeverRunsAnotherTurn()
    {
        var row = new TrayLayoutTrial(true);
        var s = new Surface { Layout = Good with { ArrangeValid = false } };
        var ui = new UiQueue();
        ui.Run(() =>
        {
            _ = s.Probe(row);
            s.Life.Cancel();
            // The dispatcher may stop right here, without draining its continuation queue.
            Assert.Null(s.Listener);
            Assert.Equal("retired", row.GateOutcome);
            Assert.True(row.GateWaitMs >= 0);
            Assert.Equal(0, s.Calls);
        });
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0)]
    [InlineData(-1)]
    public void ZeroNonfiniteOrNegativeDimensionsAreNotUsable(double n)
    {
        Assert.False((Good with { WidthDip = n }).Ready);
        Assert.False((Good with { HeightDip = n }).Ready);
    }

    [Fact]
    public void EveryOwnershipAndLayoutFactIsRequired()
    {
        foreach (var invalid in new[] { Good with { Current = false }, Good with { SourceIsOwner = false },
                 Good with { OwnerVisible = false }, Good with { MeasureValid = false },
                 Good with { Loaded = false }, Good with { ArrangeValid = false } })
            Assert.False(invalid.Ready);
        Assert.True((Good with { WidthDip = 0.1 }).Ready);
    }
}

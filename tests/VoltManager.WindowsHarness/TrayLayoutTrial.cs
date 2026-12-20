using System.Diagnostics;
using System.IO;

namespace VoltManager.WindowsHarness;

// RenderSize is in DIPs; null means that WPF returned a non-finite value. A hidden child can be arranged.
internal sealed record LayoutSnapshot(bool Current, bool OwnerVisible, bool SourceIsOwner, bool Loaded,
    bool MeasureValid, bool ArrangeValid, double? WidthDip, double? HeightDip)
{
    public bool Ready => Current && OwnerVisible && SourceIsOwner && Loaded && MeasureValid && ArrangeValid &&
        WidthDip is > 0 and < double.PositiveInfinity && HeightDip is > 0 and < double.PositiveInfinity;
}

internal sealed class TrayLayoutTrial(bool gated)
{
    private string? _ineligible;
    private long? _started;
    private string? _freshFolder;
    public string Arm => gated ? "gated" : "control";
    public bool FreshProfile => _freshFolder != null;
    public bool StartupProfileVerified { get; private set; }
    public bool ReplacementProfileVerified { get; private set; }
    public LayoutSnapshot? StartupPreEnsure { get; private set; }
    public LayoutSnapshot? ReopenAtGate { get; private set; }
    public LayoutSnapshot? ReopenPreEnsure { get; private set; }
    public int StartupEnsureCount { get; private set; }
    public int ReopenEnsureCount { get; private set; }
    public bool WaitedForLayout { get; private set; }
    public string GateOutcome { get; private set; } = "not-reached";
    public double? GateWaitMs { get; private set; }
    public string Scope => _ineligible is { } why ? "ineligible: " + why :
        FreshProfile && StartupProfileVerified && ReplacementProfileVerified &&
        StartupEnsureCount == 1 && StartupPreEnsure?.Current == true &&
        ReopenEnsureCount == 1 && ReopenPreEnsure?.Current == true && (!gated || ReopenPreEnsure.Ready)
            ? "eligible" : "ineligible: missing fresh folder, runtime profile or unique pre-Ensure evidence";
    internal bool Blocked => _ineligible != null;
    internal void Disqualify(string why) => _ineligible ??= why;

    // Pin the exact requested UDF from fresh-profile preflight; never serialize a runtime or runner path.
    internal void RecordFreshFolder(string expected) => _freshFolder = expected;

    internal bool VerifyRuntimeProfile(bool startup, Func<string> readFolder)
    {
        bool verified = false;
        try
        {
            // The pinned folder was built from the full validation root plus two fixed components.
            // Compare local spellings only: do not normalize away traversal or resolve links on disk.
            string actual = Path.TrimEndingDirectorySeparator(readFolder().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));
            verified = _freshFolder is { } expected && Path.IsPathFullyQualified(expected) &&
                !expected.StartsWith(@"\\", StringComparison.Ordinal) && !expected.StartsWith("//", StringComparison.Ordinal) &&
                string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { /* An unavailable SDK property cannot certify isolation or disclose a path. */ }
        if (startup) StartupProfileVerified = verified;
        else ReplacementProfileVerified = verified;
        if (!verified) Disqualify(startup ? "startup runtime profile unverified" : "replacement runtime profile unverified");
        return verified;
    }

    private void EndWait(string outcome)
    {
        GateOutcome = outcome;
        GateWaitMs = _started.HasValue ? Stopwatch.GetElapsedTime(_started.Value).TotalMilliseconds : null;
    }

    internal void SawVisibleTimeout()
    {
        if (ReopenEnsureCount != 0 || Blocked) return;
        EndWait("timeout");
        Disqualify("visible tray deadline reached before Ensure");
    }

    internal Task EnsureAsync(bool startup, Func<LayoutSnapshot> read, Func<bool> expired,
        Func<Action, Action> listen, CancellationToken lifetime, Func<Task> ensure)
    {
        // This is the single immediate pre-SDK observation for both arms. No dispatch in control or at startup.
        Task Invoke(LayoutSnapshot snapshot)
        {
            if (startup)
            {
                if (++StartupEnsureCount != 1) Disqualify("duplicate startup Ensure");
                StartupPreEnsure = snapshot;
            }
            else
            {
                if (++ReopenEnsureCount != 1) Disqualify("duplicate replacement Ensure");
                ReopenPreEnsure = snapshot;
                EndWait(WaitedForLayout ? "waited-then-ready" : snapshot.Ready ? "already-ready" : "control-not-ready");
            }
            return ensure();
        }
        if (startup) return Invoke(read());
        _started = Stopwatch.GetTimestamp();
        ReopenAtGate = read();
        if (!gated) return Invoke(read());

        void Retired()
        {
            if (Blocked || ReopenEnsureCount != 0) return;
            EndWait("retired");
            Disqualify("replacement or tray request retired");
        }
        void CheckCurrent(LayoutSnapshot snapshot)
        {
            if (!lifetime.IsCancellationRequested && snapshot.Current && !Blocked) return;
            Retired();
            throw new OperationCanceledException(lifetime);
        }
        bool CanUse(LayoutSnapshot snapshot)
        {
            CheckCurrent(snapshot);
            if (!snapshot.OwnerVisible) return false; // minimized/covered: the app pauses its own deadline
            if (expired())
            {
                SawVisibleTimeout();
                return false; // no fallback to control; the real request deadline owns retirement
            }
            return snapshot.Ready;
        }
        var immediate = read();
        if (CanUse(immediate)) return Invoke(immediate);
        // The outer task finishes when we CALL the SDK, not when the returned native task completes.
        // On this single dispatcher an incomplete outer task proves that the gate actually gave up the turn.
        // A ready synchronous recheck (even following a synchronous event) is NOT a timing intervention.
        var gate = AwaitNaturalLayout();
        WaitedForLayout = !gate.IsCompleted && !Blocked && !lifetime.IsCancellationRequested;
        return gate.Unwrap();

        async Task<Task> AwaitNaturalLayout()
        {
            // All window transitions and retirement of its controller token are owned by the WPF dispatcher.
            // LayoutUpdated is dispatcher-wide, so its callback only coalesces a wake. Never Ensure in the handler.
            static TaskCompletionSource Pulse() => new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pulse = Pulse();
            void Wake() => pulse.TrySetResult();
            Action? detach = listen(Wake);
            void StopListening() => Interlocked.Exchange(ref detach, null)?.Invoke();
            using var cancel = lifetime.Register(() =>
            {
                // App exit can stop the dispatcher before an awaited continuation ever runs.
                Retired();
                StopListening();
                pulse.TrySetCanceled(lifetime);
            });
            Task native;
            try
            {
                while (true)
                {
                    lifetime.ThrowIfCancellationRequested();
                    var current = read(); // recheck immediately after subscribing, then after every coalesced wake
                    if (!Blocked && CanUse(current))
                    {
                        StopListening();
                        var exact = read();
                        if (CanUse(exact)) { native = Invoke(exact); break; }
                        detach = listen(Wake);
                        continue;
                    }
                    lifetime.ThrowIfCancellationRequested();
                    await pulse.Task;
                    pulse = Pulse();
                }
            }
            catch (OperationCanceledException)
            {
                Retired();
                throw;
            }
            finally { StopListening(); }
            return native; // Do not retain our gate, listener or cancellation registration while the SDK is pending.
        }
    }
}

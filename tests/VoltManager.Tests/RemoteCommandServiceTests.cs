using System.Collections.Concurrent;
using VoltManager.Host;

namespace VoltManager.Tests;

public sealed class RemoteCommandServiceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Start_rolls_back_the_whole_failed_batch_and_retries_once(bool failRegistration)
    {
        var native = new FakeSignals();
        var expected = new InvalidOperationException("synthetic start failure");
        var received = new List<string>();
        using var remote = new RemoteCommandService(native.Open);
        remote.CommandReceived += received.Add;

        if (failRegistration)
            native.OnRegister = signal =>
            {
                if (signal.Key == RemoteCommandProtocol.AllKeys[1]) throw expected;
            };
        else
            native.OnOpen = key =>
            {
                if (key == RemoteCommandProtocol.AllKeys[1]) throw expected;
            };

        Assert.Same(expected, Assert.Throws<InvalidOperationException>(remote.Start));

        var rolledBack = native.Opened.ToArray();
        Assert.Equal(failRegistration ? 2 : 1, rolledBack.Length);
        Assert.Equal(1, rolledBack[0].Unregistered);
        Assert.All(rolledBack, signal => Assert.Equal(1, signal.Closed));
        if (failRegistration) Assert.Equal(0, rolledBack[1].Unregistered);
        Assert.Equal("unregister", native.Released.First().Operation);
        Assert.Empty(received);

        rolledBack[0].Raise();
        Assert.Empty(received);

        native.OnOpen = null;
        native.OnRegister = null;
        Parallel.For(0, 12, _ => remote.Start());
        var active = native.Opened.Skip(rolledBack.Length).ToArray();
        Assert.Equal(RemoteCommandProtocol.AllKeys, active.Select(signal => signal.Key));

        rolledBack[0].Raise();
        Assert.Empty(received);
        foreach (var signal in active) signal.Raise();
        Assert.Equal(RemoteCommandProtocol.AllKeys, received);

        remote.Stop();
        remote.Stop();
        remote.Dispose();
        foreach (var signal in active) signal.Raise();
        Assert.Equal(RemoteCommandProtocol.AllKeys, received);
        Assert.All(active, signal => Assert.Equal(1, signal.Unregistered));
        Assert.All(rolledBack.Concat(active), signal => Assert.Equal(1, signal.Closed));
    }

    [Fact]
    public void Cleanup_failures_do_not_skip_other_resources_or_replace_the_start_error()
    {
        var native = new FakeSignals();
        var expected = new InvalidOperationException("synthetic start failure");
        using var remote = new RemoteCommandService(native.Open);
        native.OnRegister = signal =>
        {
            if (signal.Key == RemoteCommandProtocol.AllKeys[3]) throw expected;
        };
        native.OnUnregister = signal => signal.Key == RemoteCommandProtocol.AllKeys[0]
            ? throw new InvalidOperationException("synthetic unregister failure")
            : true;
        native.OnClose = signal =>
        {
            if (signal.Key == RemoteCommandProtocol.AllKeys[1])
                throw new InvalidOperationException("synthetic close failure");
        };

        Assert.Same(expected, Assert.Throws<InvalidOperationException>(remote.Start));
        var stillArmed = Assert.Single(native.Active);
        Assert.Same(native.Opened[0], stillArmed);
        Assert.Equal(1, stillArmed.UnregisterAttempts);
        Assert.Equal(0, stillArmed.CloseAttempts);
        Assert.Equal(1, native.Opened[1].Unregistered);
        Assert.Equal(1, native.Opened[1].CloseAttempts);
        Assert.Equal(0, native.Opened[1].Closed);
        AssertReleased(native.Opened[2], waitWasRegistered: true);
        AssertReleased(native.Opened[3], waitWasRegistered: false);

        native.OnRegister = null;
        native.OnUnregister = null;
        native.OnClose = null;
        remote.Start();
        Assert.Equal(RemoteCommandProtocol.AllKeys, native.Active.Select(signal => signal.Key));
        AssertReleased(stillArmed, waitWasRegistered: true);
        AssertReleased(native.Opened[1], waitWasRegistered: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unconfirmed_wait_blocks_retry_until_disarm_is_confirmed(bool throws)
    {
        var native = new FakeSignals();
        var received = new List<string>();
        var startupFailure = new InvalidOperationException("synthetic second registration failure");
        using var remote = new RemoteCommandService(native.Open);
        remote.CommandReceived += received.Add;
        native.OnRegister = signal =>
        {
            if (signal.Key == RemoteCommandProtocol.AllKeys[1]) throw startupFailure;
        };
        native.OnUnregister = _ => throws
            ? throw new InvalidOperationException("synthetic wait is still armed")
            : false;
        Assert.Same(startupFailure, Assert.Throws<InvalidOperationException>(remote.Start));

        var stillArmed = Assert.Single(native.Active);
        Assert.Same(native.Opened[0], stillArmed);
        Assert.Equal(1, stillArmed.UnregisterAttempts);
        Assert.Equal(0, stillArmed.CloseAttempts);
        AssertReleased(native.Opened[1], waitWasRegistered: false);

        native.OnRegister = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var blocked = Assert.Throws<InvalidOperationException>(remote.Start);
            Assert.Contains("no new listeners were started", blocked.Message, StringComparison.Ordinal);
            Assert.Equal(2, native.Opened.Count);
            Assert.Same(stillArmed, Assert.Single(native.Active));
            stillArmed.Raise();
            Assert.Empty(received);
        }
        Assert.Equal(3, stillArmed.UnregisterAttempts);
        Assert.Equal(0, stillArmed.Unregistered);

        native.OnUnregister = null;
        remote.Start();
        remote.Start();

        Assert.Equal(RemoteCommandProtocol.AllKeys, native.Active.Select(signal => signal.Key));
        Assert.Equal(4, stillArmed.UnregisterAttempts);
        AssertReleased(stillArmed, waitWasRegistered: true);
        stillArmed.Raise();
        Assert.Empty(received);
        foreach (var signal in native.Active) signal.Raise();
        Assert.Equal(RemoteCommandProtocol.AllKeys, received);
    }

    [Fact]
    public void A_pending_close_is_retried_without_repeating_the_already_confirmed_disarm()
    {
        var native = new FakeSignals();
        using var remote = new RemoteCommandService(native.Open);
        remote.Start();
        var firstBatch = native.Opened.ToArray();
        var first = firstBatch[0];
        native.OnClose = signal =>
        {
            if (ReferenceEquals(signal, first)) throw new InvalidOperationException("synthetic close failure");
        };

        remote.Stop();
        Assert.Empty(native.Active);
        Assert.All(firstBatch.Skip(1), signal => AssertReleased(signal, waitWasRegistered: true));
        Assert.Equal(1, first.UnregisterAttempts);
        Assert.Equal(1, first.Unregistered);
        Assert.Equal(1, first.CloseAttempts);
        Assert.Equal(0, first.Closed);
        Assert.Throws<InvalidOperationException>(remote.Start);
        Assert.Equal(firstBatch.Length, native.Opened.Count);
        Assert.Equal(1, first.UnregisterAttempts);

        native.OnClose = null;
        remote.Start();
        Assert.Equal(RemoteCommandProtocol.AllKeys, native.Active.Select(signal => signal.Key));
        Assert.Equal(1, first.UnregisterAttempts);
        Assert.Equal(3, first.CloseAttempts);
        AssertReleased(first, waitWasRegistered: true);
    }

    [Fact]
    public void Dispose_retries_only_pending_cleanup_and_never_reopens_listeners()
    {
        var native = new FakeSignals();
        var received = new List<string>();
        using var remote = new RemoteCommandService(native.Open);
        remote.CommandReceived += received.Add;
        remote.Start();
        var firstBatch = native.Opened.ToArray();
        var first = firstBatch[0];
        native.OnUnregister = signal => !ReferenceEquals(signal, first);
        remote.Dispose();

        Assert.Same(first, Assert.Single(native.Active));
        Assert.Equal(1, first.UnregisterAttempts);
        Assert.Equal(0, first.CloseAttempts);
        Assert.All(firstBatch.Skip(1), signal => AssertReleased(signal, waitWasRegistered: true));
        first.Raise();
        Assert.Empty(received);
        Assert.Throws<ObjectDisposedException>(remote.Start);
        Assert.Equal(1, first.UnregisterAttempts);
        Assert.Equal(firstBatch.Length, native.Opened.Count);

        native.OnUnregister = null;
        remote.Dispose();
        remote.Dispose();
        Assert.Empty(native.Active);
        Assert.Equal(2, first.UnregisterAttempts);
        Assert.All(firstBatch, signal => AssertReleased(signal, waitWasRegistered: true));
        Assert.Throws<ObjectDisposedException>(remote.Start);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Callback_during_staging_is_accepted_only_after_a_successful_commit(bool commit)
    {
        var native = new FakeSignals();
        var expected = new InvalidOperationException("synthetic registration failure");
        var received = new ConcurrentQueue<string>();
        using var remote = new RemoteCommandService(native.Open);
        remote.CommandReceived += received.Enqueue;

        var staging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var continueStart = new ManualResetEventSlim();
        native.OnRegister = signal =>
        {
            if (signal.Key != RemoteCommandProtocol.AllKeys[1]) return;
            staging.SetResult();
            WaitFor(continueStart);
            if (!commit) throw expected;
        };

        Task<Exception?> start = Task.Run<Exception?>(() => Record.Exception(remote.Start));
        Task? callback = null;
        try
        {
            await staging.Task.WaitAsync(TimeSpan.FromSeconds(5));
            FakeSignals.Signal first = native.Opened[0];
            var racing = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
            callback = Task.Factory.StartNew(() =>
            {
                racing.SetResult(Thread.CurrentThread);
                first.Raise();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            await AssertOperationWaiting(racing, callback);
            Assert.Empty(received);
        }
        finally
        {
            continueStart.Set();
            await start.WaitAsync(TimeSpan.FromSeconds(5));
            if (callback != null) await callback.WaitAsync(TimeSpan.FromSeconds(5));
        }

        if (commit)
        {
            Assert.Null(await start);
            Assert.Equal(RemoteCommandProtocol.AllKeys[0], Assert.Single(received));
        }
        else
        {
            Assert.Same(expected, await start);
            Assert.Empty(received);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Start_cannot_overlap_teardown_or_restart_a_disposed_service(bool dispose)
    {
        var native = new FakeSignals();
        using var remote = new RemoteCommandService(native.Open);
        remote.Start();
        var firstBatch = native.Opened.ToArray();

        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var continueTeardown = new ManualResetEventSlim();
        native.OnClose = signal =>
        {
            if (!ReferenceEquals(signal, firstBatch[0])) return;
            closing.SetResult();
            WaitFor(continueTeardown);
        };

        Task teardown = Task.Run(() =>
        {
            if (dispose) remote.Dispose();
            else remote.Stop();
        });
        Task<Exception?>? restart = null;
        try
        {
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var racing = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
            restart = Task.Factory.StartNew<Exception?>(() =>
            {
                racing.SetResult(Thread.CurrentThread);
                return Record.Exception(remote.Start);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            await AssertOperationWaiting(racing, restart);
            Assert.Equal(firstBatch.Length, native.Opened.Count);
        }
        finally
        {
            continueTeardown.Set();
            await teardown.WaitAsync(TimeSpan.FromSeconds(5));
            if (restart != null) await restart.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.NotNull(restart);
        Assert.All(firstBatch, signal => AssertReleased(signal, waitWasRegistered: true));

        if (dispose)
        {
            Assert.IsType<ObjectDisposedException>(await restart);
            Assert.Equal(firstBatch.Length, native.Opened.Count);
        }
        else
        {
            Assert.Null(await restart);
            Assert.Equal(RemoteCommandProtocol.AllKeys, native.Opened.Skip(firstBatch.Length).Select(signal => signal.Key));
        }
    }

    [Fact]
    public async Task Stop_does_not_wait_for_an_already_admitted_subscriber()
    {
        var native = new FakeSignals();
        using var remote = new RemoteCommandService(native.Open);
        remote.Start();

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var received = new ConcurrentQueue<string>();
        remote.CommandReceived += key =>
        {
            received.Enqueue(key);
            entered.TrySetResult();
            WaitFor(release);
        };
        var first = native.Opened[0];
        var callback = Task.Run(first.Raise);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Run(remote.Stop).WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Run(first.Raise).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(RemoteCommandProtocol.AllKeys[0], Assert.Single(received));
            AssertReleased(first, waitWasRegistered: true);
        }
        finally
        {
            release.Set();
            await callback.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static void AssertReleased(FakeSignals.Signal signal, bool waitWasRegistered)
    {
        Assert.Equal(1, signal.Closed);
        Assert.Equal(waitWasRegistered ? 1 : 0, signal.Unregistered);
    }

    private static void WaitFor(ManualResetEventSlim signal)
    {
        if (!signal.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("Test did not release a fake operation.");
    }

    private static async Task AssertOperationWaiting(TaskCompletionSource<Thread> racing, Task operation)
    {
        Thread thread = await racing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(SpinWait.SpinUntil(() => operation.IsCompleted ||
            (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(3)));
        Assert.False(operation.IsCompleted);
    }

    private sealed class FakeSignals
    {
        internal readonly List<Signal> Opened = new();
        internal readonly List<Signal> Active = new();
        internal readonly List<(Signal Signal, string Operation)> Released = new();
        internal Action<string>? OnOpen;
        internal Action<Signal>? OnRegister;
        internal Func<Signal, bool>? OnUnregister;
        internal Action<Signal>? OnClose;

        internal Signal Open(string key)
        {
            OnOpen?.Invoke(key);
            var signal = new Signal(this, key);
            Opened.Add(signal);
            return signal;
        }

        internal sealed class Signal(FakeSignals owner, string key) : RemoteCommandService.ICommandSignal
        {
            private Action? _callback;
            internal string Key { get; } = key;
            internal int UnregisterAttempts { get; private set; }
            internal int Unregistered { get; private set; }
            internal int CloseAttempts { get; private set; }
            internal int Closed { get; private set; }

            public Func<bool> Register(Action callback)
            {
                owner.OnRegister?.Invoke(this);
                _callback = callback;
                owner.Active.Add(this);

                return () =>
                {
                    UnregisterAttempts++;
                    owner.Released.Add((this, "unregister"));
                    if (owner.OnUnregister?.Invoke(this) == false || !owner.Active.Remove(this)) return false;
                    Unregistered++;
                    return true;
                };
            }

            internal void Raise() => _callback?.Invoke();

            public void Dispose()
            {
                CloseAttempts++;
                owner.Released.Add((this, "close"));
                owner.OnClose?.Invoke(this);
                Closed++;
                // Closing a wrapper does not remove a wait from the fake registry.
            }
        }
    }
}

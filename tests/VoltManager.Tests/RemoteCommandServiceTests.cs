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
            if (signal.Key == RemoteCommandProtocol.AllKeys[2]) throw expected;
        };
        native.OnUnregister = _ => throw new InvalidOperationException("synthetic unregister failure");
        native.OnClose = _ => throw new InvalidOperationException("synthetic close failure");

        Assert.Same(expected, Assert.Throws<InvalidOperationException>(remote.Start));
        Assert.Collection(native.Opened,
            signal => AssertReleased(signal, waitWasRegistered: true),
            signal => AssertReleased(signal, waitWasRegistered: true),
            signal => AssertReleased(signal, waitWasRegistered: false));
        Assert.Equal(new[] { "unregister", "unregister", "close", "close", "close" },
            native.Released.Select(item => item.Operation));

        native.OnRegister = null;
        native.OnUnregister = null;
        native.OnClose = null;
        remote.Start();
        Assert.Equal(RemoteCommandProtocol.AllKeys, native.Opened.Skip(3).Select(signal => signal.Key));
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
        internal readonly List<(Signal Signal, string Operation)> Released = new();
        internal Action<string>? OnOpen;
        internal Action<Signal>? OnRegister;
        internal Action<Signal>? OnUnregister;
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
            internal int Unregistered { get; private set; }
            internal int Closed { get; private set; }

            public Action Register(Action callback)
            {
                owner.OnRegister?.Invoke(this);
                _callback = callback;
                return () =>
                {
                    Unregistered++;
                    owner.Released.Add((this, "unregister"));
                    owner.OnUnregister?.Invoke(this);
                };
            }

            internal void Raise() => _callback?.Invoke();

            public void Dispose()
            {
                Closed++;
                owner.Released.Add((this, "close"));
                owner.OnClose?.Invoke(this);
            }
        }
    }
}

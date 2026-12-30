using System.Diagnostics;
using System.Globalization;
using VoltManager.Reliability;
using VoltManager.Supervisor;

namespace VoltManager.Tests;

public sealed class SupervisorBlockedLaunchTests
{
    [Fact]
    public void Blocked_icon_launch_notifies_once_after_releasing_the_supervisor_and_wake_handle()
    {
        using var f = new Fixture();
        int result = f.Launch([], () =>
        {
            Assert.False(f.SupervisorHeld);
            Assert.False(f.WakeHandleHeld);
            Assert.True(f.NoticeHeld);
            Assert.Equal(0, f.Starts);
            Assert.Equal(0, f.Waits);
            Assert.Equal(0, f.Saves);
            Assert.Equal(0, f.Resets);
            Assert.True(f.Trace.IndexOf("crash_loop_blocked") < f.Trace.IndexOf("notice-acquired"));

            // A second launch is supervised, but the original notice already owns the dialog.
            Assert.Equal(SupervisorExitCodes.CrashLoopBlocked, f.Launch([], () => Assert.Fail("Duplicate notice.")));
            // A dialog left open must not extend the stored restart block.
            f.UtcNow = f.State.BlockedUntilUtc!.Value;
            Assert.Equal(SupervisorExitCodes.Success, f.Launch([], () => Assert.Fail("No notice at expiry.")));
            Assert.Equal(1, f.Starts);
            Assert.True(f.NoticeHeld);
        });
        Assert.Equal(SupervisorExitCodes.CrashLoopBlocked, result);
        Assert.Equal(1, f.Messages);
        Assert.Equal(1, f.Starts);
        Assert.False(f.Trace.Contains("blocked_notice_failed"));
        Assert.False(f.NoticeHeld);
        Assert.False(f.SupervisorHeld);
    }

    [Theory]
    [InlineData("--minimized")]
    [InlineData("--updated")]
    [InlineData("--command")]
    [InlineData("--plan")]
    [InlineData("--show-blocked-notice")] // Child passthrough must not become a Supervisor marker.
    public void Non_icon_launch_remains_quiet_with_or_without_a_direct_marker(string firstArg)
    {
        using var f = new Fixture();
        string[] childArguments = [firstArg, "fixture"];
        var wrapped = f.Wrap(childArguments);
        Assert.Equal(new[] { "--child", f.ChildPath, "--", firstArg, "fixture" }, wrapped);
        Assert.Equal(SupervisorExitCodes.CrashLoopBlocked, f.Launch(childArguments, () => Assert.Fail("Non-icon notice.")));

        string[] direct = ["--child", f.ChildPath, "--show-blocked-notice", "--", .. childArguments];
        Assert.True(SupervisorOptions.TryParse(direct, out var options, out _));
        Assert.False(options!.ShowBlockedNotice);
        Assert.Equal(childArguments, options.ChildArguments);
        Assert.Equal(SupervisorExitCodes.CrashLoopBlocked, f.Run(options, () => Assert.Fail("Mixed-mode notice.")));
        Assert.False(f.Trace.Contains("notice-attempt"));
        Assert.Equal(0, f.Starts);
        Assert.Equal(0, f.Saves);
    }

    [Fact]
    public void Existing_block_has_no_notice_without_an_interactive_session()
    {
        using var f = new Fixture();
        Assert.Equal(SupervisorExitCodes.CrashLoopBlocked,
            f.Launch([], () => Assert.Fail("Noninteractive notice."), interactive: false));
        Assert.False(f.Trace.Contains("notice-attempt"));
        Assert.Equal(0, f.Starts);
    }

    [Fact]
    public void A_block_reached_during_supervision_does_not_show_a_modal_dialog()
    {
        using var f = new Fixture();
        f.State.BlockedUntilUtc = null;
        f.State.CrashTimesUtc = Enumerable.Repeat(f.UtcNow.AddMinutes(-1), RestartPolicyOptions.Default.MaximumRestarts).ToList();
        f.FakeChildExit = 1;

        Assert.Equal(SupervisorExitCodes.CrashLoopBlocked, f.Launch([], () => Assert.Fail("Automatic notice.")));
        Assert.True(f.Trace.Contains("restart_budget_exhausted"));
        Assert.False(f.Trace.Contains("notice-attempt"));
        Assert.Equal(1, f.Starts);
        Assert.Equal(1, f.Saves);
        Assert.Equal(0, f.Waits);
        Assert.Equal(f.UtcNow.AddMinutes(9), f.State.BlockedUntilUtc);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Notice_failure_keeps_exit_code_and_does_not_leak_the_notice_lease(bool failToAcquire)
    {
        using var f = new Fixture { FailNoticeLease = failToAcquire };
        int result = f.Launch([], () => throw new InvalidOperationException("Synthetic messenger failure."));
        Assert.Equal(SupervisorExitCodes.CrashLoopBlocked, result);
        Assert.True(f.Trace.Contains("crash_loop_blocked"));
        Assert.True(f.Trace.Contains("blocked_notice_failed"));
        Assert.Equal(0, f.Starts);
        Assert.Equal(0, f.Saves);
        Assert.False(f.NoticeHeld);
        Assert.False(f.WakeHandleHeld);
        Assert.False(f.SupervisorHeld);
    }

    [Theory]
    [InlineData("it-IT", "Riprova più tardi.")]
    [InlineData("en-GB", "Try again later.")]
    [InlineData("es-MX", "Vuelve a intentarlo más tarde.")]
    [InlineData("zh-CN", "请稍后重试。")]
    [InlineData("fr-FR", "Try again later.")]
    public void Notice_is_localized_and_includes_the_exact_log_path(string culture, string advice)
    {
        string path = Path.Combine("Synthetic Folder", "VoltManager", "logs", "supervisor-events.jsonl");
        string notice = BlockedLaunchNotice.Message(path, CultureInfo.GetCultureInfo(culture));
        Assert.True(notice.Contains(advice, StringComparison.Ordinal));
        Assert.Equal(path, notice.Split('\n')[^1]);
    }

    private sealed class Fixture : IClock, ISupervisorStateStore, ISupervisorEventSink, IChildProcessFactory, IDisposable
    {
        public string ChildPath { get; } = Path.GetTempFileName(); // Empty fixture; never a real child executable.
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 30, 11, 0, 0, TimeSpan.Zero);
        public SupervisorState State { get; }
        public List<string> Trace { get; } = [];
        public bool NoticeHeld { get; private set; }
        public bool SupervisorHeld { get; private set; }
        public bool WakeHandleHeld { get; private set; }
        public bool FailNoticeLease { get; init; }
        public int FakeChildExit { get; set; }
        public int Messages { get; private set; }
        public int Starts { get; private set; }
        public int Saves { get; private set; }
        public int Resets { get; private set; }
        public int Waits { get; private set; }

        public Fixture()
        {
            State = new SupervisorState
            {
                ChildVersion = FileVersionInfo.GetVersionInfo(ChildPath).FileVersion ??
                    File.GetLastWriteTimeUtc(ChildPath).Ticks.ToString(),
                BlockedUntilUtc = UtcNow.AddMinutes(2),
                CrashTimesUtc = [UtcNow.AddMinutes(-8)],
            };
        }

        public string[] Wrap(string[] args)
        {
            var start = new ProcessStartInfo();
            SupervisorBootstrap.SetSupervisorArguments(start, ChildPath, args);
            return start.ArgumentList.ToArray();
        }

        public int Launch(string[] args, Action show, bool interactive = true)
        {
            Assert.True(SupervisorOptions.TryParse(Wrap(args), out var options, out string error), error);
            return Run(options!, show, interactive);
        }

        public int Run(SupervisorOptions options, Action show, bool interactive = true) => SupervisorLaunch.Run(
            () =>
            {
                if (SupervisorHeld) return null;
                SupervisorHeld = true;
                return new FakeLease(() => SupervisorHeld = false);
            },
            () =>
            {
                Assert.True(SupervisorHeld);
                Assert.True(WakeHandleHeld);
                Trace.Add("notice-attempt");
                if (FailNoticeLease) throw new InvalidOperationException("Synthetic lease failure.");
                if (NoticeHeld) return null;
                NoticeHeld = true;
                Trace.Add("notice-acquired");
                return new FakeLease(() => NoticeHeld = false);
            },
            onBlocked =>
            {
                using var wake = new FakeWait(this);
                return new SupervisorEngine(this, new FixedJitter(), wake, this, this, this,
                    new RestartPolicy(RestartPolicyOptions.Default), onBlocked).Run(options);
            },
            () => { Messages++; show(); },
            interactive, this);

        public SupervisorState Load() => State;
        public void Save(SupervisorState state) => Saves++;
        public void Reset() => Resets++;
        public void Write(string eventName, object? fields = null) => Trace.Add(eventName);
        public IChildProcess Start(string childPath, IReadOnlyList<string> childArguments)
        {
            Starts++;
            return new FakeChild(FakeChildExit);
        }
        public void StopCurrent(TimeSpan gracefulTimeout) { }
        public void Dispose() => File.Delete(ChildPath);

        private sealed class FakeWait : IWaitStrategy
        {
            private readonly Fixture _fixture;
            public FakeWait(Fixture fixture)
            {
                _fixture = fixture;
                _fixture.WakeHandleHeld = true;
            }
            public bool Wait(TimeSpan delay) { _fixture.Waits++; return false; }
            public void Dispose() => _fixture.WakeHandleHeld = false;
        }
    }

    private sealed class FakeChild(int exitCode) : IChildProcess
    {
        public int Id => 42;
        public int WaitForExit() => exitCode;
        public void Dispose() { }
    }

    private sealed class FakeLease(Action release) : IDisposable { public void Dispose() => release(); }
    private sealed class FixedJitter : IJitterSource { public double NextUnit() => 0.5; }
}

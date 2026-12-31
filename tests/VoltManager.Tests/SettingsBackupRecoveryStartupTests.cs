using System.IO;
using System.Text.Json;
using VoltManager.Features.Gaming;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.Updates;
using VoltManager.Models;

namespace VoltManager.Tests;

public sealed class SettingsBackupRecoveryStartupTests
{
    [Theory]
    [InlineData("keep-awake")]
    [InlineData("override")]
    [InlineData("updates")]
    [InlineData("all")]
    public void Startup_services_persist_with_an_unusable_backup_directory(string service)
    {
        using var sample = new Profile();
        sample.SeedStartupSettings(service);
        string sentinel = sample.BlockBackupWithDirectory();

        StartServicesAndAssertDurableSettings(sample);

        Assert.Equal("unchanged", File.ReadAllText(sentinel));
    }

    [Fact]
    public void Startup_services_persist_with_an_exclusively_locked_backup_on_windows()
    {
        // The application targets Windows. An open handle does not stop rename on Unix.
        if (!OperatingSystem.IsWindows()) return;
        using var sample = new Profile();
        sample.SeedStartupSettings("all");
        byte[] unread = File.ReadAllBytes(sample.Backup);

        using (new FileStream(sample.Backup, FileMode.Open, FileAccess.Read, FileShare.None))
            StartServicesAndAssertDurableSettings(sample);

        Assert.Equal(unread, File.ReadAllBytes(sample.Backup));
        Assert.Single(sample.RecoverySlots());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Relative_action_requires_the_clear_to_be_saved_even_in_degraded_mode(bool rejectMainCommit)
    {
        using var sample = new Profile();
        sample.Seed(_ => { });
        sample.BlockBackupWithDirectory();
        bool reject = false;
        var settings = new SettingsService(sample.Path, (source, destination, archive) =>
        {
            if (reject) throw new IOException("Synthetic protected main write failure");
            File.Replace(source, destination, archive);
        });
        var time = new ManualTime();
        var executor = new NoNativeActions(() => Assert.False(sample.ReadPersisted().AutoShutdown.Enabled));
        using var scheduler = new ScheduledPowerActionService(settings, executor, time, time);
        scheduler.Start();
        scheduler.ScheduleAfter(TimeSpan.FromMinutes(1), ScheduledPowerActionType.Restart);
        Assert.True(sample.ReadPersisted().AutoShutdown.Enabled);
        var originalTimer = time.Latest;
        reject = rejectMainCommit;

        time.UtcNow = time.UtcNow.AddMinutes(1);
        originalTimer.Fire();
        if (rejectMainCommit)
        {
            Assert.Empty(executor.Actions);
            Assert.True(sample.ReadPersisted().AutoShutdown.Enabled);
            reject = false;
            scheduler.RecheckAfterResume();
            originalTimer.Fire();
            Assert.Empty(executor.Actions); // Recovery only retries clearing, not the action.
        }
        else
        {
            Assert.Equal(ScheduledPowerActionType.Restart, Assert.Single(executor.Actions));
        }

        Assert.False(sample.ReadPersisted().AutoShutdown.Enabled);
    }

    private static void StartServicesAndAssertDurableSettings(Profile sample)
    {
        var settings = new SettingsService(sample.Path);
        int updateTimers = 0;
        using var awake = new PowerAwakeService(settings, () => true, () => DateTime.UnixEpoch);
        Assert.False(awake.GetState().Applied);
        Assert.False(sample.ReadPersisted().KeepAwake.Enabled);

        using var heavy = new HeavyAppDetectionService(settings);
        using var profiles = new AppPowerProfileService(settings);
        var plans = new PowerPlanService(settings, () => Guid.Parse(PowerPlanService.BalancedGuid),
            _ => throw new InvalidOperationException("No native power commands are allowed."));
        var source = new PowerSourcePlanService(settings, () => new PowerSourceSnapshot(null, null));
        using var power = new PowerRequestCoordinator(settings, plans, awake, new AutomationEngine(),
            profiles, heavy, source, () => null);
        power.Start();
        Assert.Null(sample.ReadPersisted().Override);

        using var updates = UpdateCoordinator.ForTest(
            () => throw new InvalidOperationException("No network calls are allowed."),
            () => false, (_, _, _) => { updateTimers++; return new CallbackTimer(() => { }); });
        using var updateLifecycle = new UpdateLifecycleCoordinator(settings, heavy, updates, _ => { },
            _ => throw new InvalidOperationException("No installers are allowed."), _ => { });
        updateLifecycle.Start();
        Assert.Equal(1, updateTimers);
        Assert.Equal(UpdateSchedulePolicy.AutomaticCheckIntervalMinutes, sample.ReadPersisted().AutoUpdates.IntervalMinutes);
    }

    private sealed class Profile : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("VoltManager-recovery-startup-test-").FullName;

        public string Path => System.IO.Path.Combine(_root, "settings.json");
        public string Backup => Path + ".bak";

        public void Seed(Action<AppSettings> initialize) => new SettingsService(Path).Update(initialize);

        public void SeedStartupSettings(string service) => Seed(settings =>
        {
            settings.KeepAwake.Enabled = service is "keep-awake" or "all";
            settings.KeepAwake.AutoDisableOnBattery = true;
            if (service is "override" or "all")
                settings.Override = new ManualOverride { Plan = "balanced", ExpiresAtUtc = DateTime.UnixEpoch };
            settings.AutoUpdates.IntervalMinutes = service is "updates" or "all"
                ? 30
                : UpdateSchedulePolicy.AutomaticCheckIntervalMinutes;
        });

        public AppSettings ReadPersisted() => JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path),
            SettingsStore.JsonOptions)!;

        public string BlockBackupWithDirectory()
        {
            File.Delete(Backup);
            Directory.CreateDirectory(Backup);
            string sentinel = System.IO.Path.Combine(Backup, "contents.txt");
            File.WriteAllText(sentinel, "unchanged");
            return sentinel;
        }

        public IEnumerable<string> RecoverySlots() => Directory.EnumerateFiles(
            System.IO.Path.Combine(_root, SettingsStore.ImportBackupFolder), "settings-before-recovery-main-*.json");

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    private sealed class NoNativeActions(Action verify) : IPowerActionExecutor
    {
        internal readonly List<ScheduledPowerActionType> Actions = [];

        public void Execute(ScheduledPowerActionType action)
        {
            verify();
            Actions.Add(action);
        }
    }

    private sealed class ManualTime : TimeProvider, ISystemClock
    {
        public DateTime UtcNow { get; set; } = DateTime.UnixEpoch;
        public CallbackTimer Latest { get; private set; } = null!;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => Latest = new CallbackTimer(() => callback(state));
    }

    private sealed class CallbackTimer(Action callback) : ITimer
    {
        internal void Fire() => callback();
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

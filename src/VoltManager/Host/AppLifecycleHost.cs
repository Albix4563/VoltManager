using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using VoltManager.Bridge;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Reliability;
using VoltManager.Services;

namespace VoltManager;

public partial class App
{
    private ApplicationLifecycleCoordinator? _applicationLifecycle;
    private ResumeRecoveryCoordinator? _resumeRecovery;
    private SessionStateCoordinator? _sessionStateCoordinator;
    private CancellationTokenSource? _startupTasksCts;
    private readonly object _startupTasksGate = new();
    private ColdStartSchedule _startupSchedule = ComputeStartupDelays(startMinimized: false, tickCount64Ms: ColdBootUptimeThresholdMs);
    private volatile bool _deferBackgroundGpuSampling;
    private static readonly TimeSpan ExitWatchdogTimeout = TimeSpan.FromSeconds(10);
    internal const long ColdBootUptimeThresholdMs = 180_000;
    private int _exitStarted;
    private int _serviceDisposalStarted;

    internal static ColdStartSchedule ComputeStartupDelays(bool startMinimized, long tickCount64Ms)
    {
        bool isColdBoot = tickCount64Ms >= 0 && tickCount64Ms < ColdBootUptimeThresholdMs;
        if (startMinimized)
        {
            return new ColdStartSchedule(
                IsColdStart: true,
                PowerPlanPollDelay: TimeSpan.FromSeconds(5),
                HeavyAppsDelay: TimeSpan.FromSeconds(12),
                AppProfilesDelay: TimeSpan.FromSeconds(15),
                BatteryHistoryDelay: TimeSpan.FromSeconds(45),
                WidgetInitialDelay: TimeSpan.FromSeconds(isColdBoot ? 8 : 5),
                WidgetStaggerDelay: TimeSpan.FromMilliseconds(350),
                PostStartupTrimDelay: TimeSpan.FromSeconds(25));
        }

        if (isColdBoot)
        {
            return new ColdStartSchedule(
                IsColdStart: true,
                PowerPlanPollDelay: TimeSpan.FromSeconds(4),
                HeavyAppsDelay: TimeSpan.FromSeconds(10),
                AppProfilesDelay: TimeSpan.FromSeconds(13),
                BatteryHistoryDelay: TimeSpan.FromSeconds(40),
                WidgetInitialDelay: TimeSpan.FromMilliseconds(2500),
                WidgetStaggerDelay: TimeSpan.FromMilliseconds(350),
                PostStartupTrimDelay: TimeSpan.FromSeconds(22));
        }

        return new ColdStartSchedule(
            IsColdStart: false,
            PowerPlanPollDelay: TimeSpan.FromSeconds(2),
            HeavyAppsDelay: TimeSpan.FromSeconds(4),
            AppProfilesDelay: TimeSpan.FromSeconds(5),
            BatteryHistoryDelay: TimeSpan.FromSeconds(30),
            WidgetInitialDelay: TimeSpan.FromMilliseconds(1500),
            WidgetStaggerDelay: TimeSpan.FromMilliseconds(300),
            PostStartupTrimDelay: TimeSpan.FromSeconds(18));
    }

    private void MaybeMigrateAutostartTask()
    {
        // Cheap gate first: after the one-time migration this costs an int compare.
        if (!StartupService.NeedsMigration(Settings.ReadSnapshot.AutostartTaskSchemaVersion))
            return;

        // Everything below spawns schtasks.exe (IsEnabled included) — never on the UI thread.
        _ = Task.Run(() =>
        {
            try
            {
                // Autostart off: nothing to migrate, and a task registered later is already
                // built from the current schema — stamp anyway, or this retries every launch.
                if (!AutoStart.MigrateTaskIfNeeded(Settings.ReadSnapshot.AutostartTaskSchemaVersion)) return;
                Settings.Update(state =>
                    state.AutostartTaskSchemaVersion = StartupService.CurrentTaskSchemaVersion);
                Logger.Info("Autostart task schema now v" + StartupService.CurrentTaskSchemaVersion);
            }
            catch (Exception ex)
            {
                Logger.Warn("Autostart task migration failed: " + ex.Message);
            }
        });
    }

    private ApplicationLifecycleCoordinator CreateApplicationLifecycleCoordinator()
        => new(new ApplicationLifecycleActions(
            Attach: () =>
            {
                Monitor.MetricsUpdated += OnMetricsSampled;
                Settings.SnapshotChanged += OnLifecycleSettingsChanged;
                SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
                _sessionStateCoordinator?.Start();
                Activated += OnApplicationWindowActivated;
                if (_remoteCommands != null)
                    _remoteCommands.CommandReceived += ApplyRemoteCommand;
            },
            Detach: () =>
            {
                Monitor.MetricsUpdated -= OnMetricsSampled;
                Settings.SnapshotChanged -= OnLifecycleSettingsChanged;
                SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
                _sessionStateCoordinator?.Stop();
                Activated -= OnApplicationWindowActivated;
                if (_remoteCommands != null)
                    _remoteCommands.CommandReceived -= ApplyRemoteCommand;
            },
            StartServices: StartRuntimeServices,
            StopServices: StopRuntimeServices,
            CreatePlanPollTimer: CreatePlanPollTimer,
            CreateBatteryHistoryTimer: CreateBatteryHistoryTimer,
            CreateResumeRecovery: CreateResumeRecovery,
            CreateResourceSelfMonitor: CreateResourceSelfMonitor));

    private void OnLifecycleSettingsChanged(AppSettings _)
    {
        UpdateSamplingPeriod();
        RefreshHardwareSamplingDemand();
    }

    private void StartRuntimeServices()
    {
        PowerRequests.Start();
        Monitor.Start(PowerRequests.CurrentSamplingInterval);
        FullscreenCoverage.Start();
        HeavyApps.StartDelayed(_startupSchedule.HeavyAppsDelay);
        AppProfiles.StartDelayed(_startupSchedule.AppProfilesDelay);
        ScheduledPowerActions.Start();
        try { _remoteCommands?.Start(); }
        catch (Exception ex) { Logger.Error("Remote command listener failed to start", ex); }

        CancellationToken startupToken = ResetStartupTasksCancellation();
        if (_deferBackgroundGpuSampling)
        {
            _ = ScheduleStartupTaskAsync(_startupSchedule.HeavyAppsDelay, startupToken, () =>
            {
                _deferBackgroundGpuSampling = false;
                RefreshHardwareSamplingDemand();
            });
        }

        _ = ScheduleStartupTaskAsync(_startupSchedule.PostStartupTrimDelay, startupToken, () =>
        {
            MemoryTrimmer.TryTrim(compactGc: true);
        });
    }

    private void StopRuntimeServices()
    {
        SafeCleanup("startup tasks", CancelStartupTasks);
        SafeCleanup("remote commands", () => _remoteCommands?.Stop());
        SafeCleanup("scheduled power action service", ScheduledPowerActions.Stop);
        SafeCleanup("app profiles", AppProfiles.Stop);
        SafeCleanup("heavy apps", HeavyApps.Stop);
        SafeCleanup("fullscreen coverage", FullscreenCoverage.Stop);
        SafeCleanup("monitor", Monitor.Stop);
        SafeCleanup("power requests", () => PowerRequests.Stop());
    }

    private CancellationToken ResetStartupTasksCancellation()
    {
        CancellationTokenSource? previous;
        var next = new CancellationTokenSource();
        lock (_startupTasksGate)
        {
            previous = _startupTasksCts;
            _startupTasksCts = next;
        }
        CancelAndDispose(previous);
        return next.Token;
    }

    private void CancelStartupTasks()
    {
        CancellationTokenSource? previous;
        lock (_startupTasksGate)
        {
            previous = _startupTasksCts;
            _startupTasksCts = null;
        }
        CancelAndDispose(previous);
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        try { cts.Cancel(); } catch { /* best-effort: startup cancellation may race with exit. */ }
        try { cts.Dispose(); } catch { /* best-effort: startup cancellation cleanup is non-fatal. */ }
    }

    private static async Task ScheduleStartupTaskAsync(
        TimeSpan delay,
        CancellationToken cancellationToken,
        Action action)
    {
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            if (!cancellationToken.IsCancellationRequested)
                action();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* expected during stop */ }
        catch (Exception ex) { Logger.Warn("Deferred startup task failed: " + ex.Message); }
    }

    private System.Threading.Timer CreatePlanPollTimer(CancellationToken epoch)
    {
        var gate = new SingleFlightGate("Active power-plan poll");
        return new System.Threading.Timer(_ => SingleFlightCallback.Run(gate, () =>
        {
            if (_applicationLifecycle?.IsCurrent(epoch) != true) return;
            try { PowerRequests.RefreshActivePlanFromSystem(DateTime.UtcNow); }
            catch (Exception ex) { Logger.Error("Plan poll failed", ex); }
        }), null, _startupSchedule.PowerPlanPollDelay, TimeSpan.FromSeconds(3));
    }

    private System.Threading.Timer CreateBatteryHistoryTimer(CancellationToken epoch)
    {
        var gate = new SingleFlightGate("Battery history sample");
        return new System.Threading.Timer(_ => SingleFlightCallback.Run(gate, () =>
        {
            try
            {
                BatteryHistory.SampleIfCurrent(
                    () => _applicationLifecycle?.IsCurrent(epoch) == true,
                    HardwareInfoService.ReadBatteryPresenceForHistory,
                    PowerFlow.GetState);
            }
            catch (Exception ex)
            {
                Logger.Error("Battery history sample failed", ex);
            }
        }), null, _startupSchedule.BatteryHistoryDelay, TimeSpan.FromSeconds(60));
    }

    private ResumeRecoveryCoordinator CreateResumeRecovery(CancellationToken epoch)
    {
        var coordinator = new ResumeRecoveryCoordinator(
        [
            new("stop metric sampling", Monitor.Stop),
            new("reset metric providers", Monitor.ResetSamplingProviders),
            new("restart metric sampling", () =>
            {
                if (_applicationLifecycle?.IsCurrent(epoch) == true)
                    Monitor.Start(PowerRequests.CurrentSamplingInterval);
            }),
            new("refresh active power plan", () =>
            {
                if (_applicationLifecycle?.IsCurrent(epoch) == true)
                    PowerRequests.RefreshActivePlanFromSystem(DateTime.UtcNow);
            }),
        ]);
        _resumeRecovery = coordinator;
        return coordinator;
    }

    private ResourceSelfMonitor CreateResourceSelfMonitor(CancellationToken epoch)
        => new ResourceSelfMonitor(() =>
        {
            if (_applicationLifecycle?.IsCurrent(epoch) != true)
                throw new OperationCanceledException("Application lifecycle epoch ended.");
            return ResourceSelfMonitor.CaptureProcessResources(GetWebViewProcessIds);
        });

    private void OnSessionSamplingStateChanged(bool inactive)
    {
        void Apply() => RefreshHardwareSamplingDemand(requestFresh: !inactive);
        if (Dispatcher.CheckAccess()) Apply();
        else if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke((Action)Apply);
    }

    private void OnApplicationWindowActivated(object? sender, EventArgs e)
    {
        try { _sessionStateCoordinator?.MarkInteractive(); }
        catch (Exception ex) { Logger.Warn("Session activity update failed: " + ex.Message); }
    }

    private void OnSessionBecameActive()
    {
        try { _resumeRecovery?.SignalResume(); }
        catch (Exception ex) { Logger.Warn("Session recovery scheduling failed: " + ex.Message); }
    }

    private void OnMetricsSampled(MetricsSnapshot metrics)
        => PowerRequests.ProcessMetrics(metrics, DateTime.UtcNow);

    private void UpdateSamplingPeriod()
        => PowerRequests.UpdateSamplingPeriod(Monitor);

    private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        PowerFlow.InvalidateFullCapacity();
        if (e.Mode != PowerModes.Resume) return;
        try { _resumeRecovery?.SignalResume(); }
        catch (Exception ex) { Logger.Warn("Resume recovery scheduling failed: " + ex.Message); }
    }

    public void ExitApp()
    {
        if (Interlocked.Exchange(ref _exitStarted, 1) != 0) return;
        StartExitWatchdog();
        SafeCleanup("main window runtime", () => _mainWindow?.StopRuntime());
        SafeCleanup("widgets", Widgets.Dispose);
        SafeCleanup("application lifecycle", () => _applicationLifecycle?.Dispose());
        SafeCleanup("application services", DisposeApplicationServices);
        SafeCleanup("show wait", _singleInstance.UnregisterShowWait);
        SafeCleanup("show event", _singleInstance.DisposeShowEvent);
        SafeCleanup("mutex", _singleInstance.ReleaseMutex);
        Shutdown();
    }

    // A cleanup step or a foreground thread that hangs must not keep the process
    // alive: the updater waits for this PID before replacing files. Exit code 0 so
    // the supervisor treats it as a normal exit and does not restart the app.
    private static void StartExitWatchdog()
    {
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(ExitWatchdogTimeout);
            Logger.Error($"Shutdown did not complete within {ExitWatchdogTimeout.TotalSeconds:0}s; forcing process exit.");
            Environment.Exit(0);
        })
        {
            IsBackground = true,
            Name = "VoltManager exit watchdog",
        };
        watchdog.Start();
    }

    private void DisposeApplicationServices()
    {
        SafeCleanup("launcher icon dispatcher", LauncherIconStaDispatcher.Shutdown);
        if (Interlocked.Exchange(ref _serviceDisposalStarted, 1) != 0) return;
        SafeCleanup("power requests", PowerRequests.Dispose);
        SafeCleanup("update coordinator", UpdateCoordinator.Dispose);
        SafeCleanup("update service", Updates.Dispose);
        SafeCleanup("scheduled power action service", ScheduledPowerActions.Dispose);
        SafeCleanup("remote commands", () => _remoteCommands?.Dispose());
        SafeCleanup("app profiles", AppProfiles.Dispose);
        SafeCleanup("heavy apps", HeavyApps.Dispose);
        SafeCleanup("fullscreen coverage", FullscreenCoverage.Dispose);
        SafeCleanup("monitor", Monitor.Dispose);
        SafeCleanup("keep awake", Awake.Dispose);
        SafeCleanup("memory status counters", MemoryStatusService.DisposeStandbyCounters);
    }

    private static void SafeCleanup(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { Logger.Warn("Cleanup failed (" + what + "): " + ex.Message); }
    }
}

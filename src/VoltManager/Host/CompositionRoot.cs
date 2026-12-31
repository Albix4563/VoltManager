using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Reliability;
using VoltManager.Features.Gaming;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.SystemTools;
using VoltManager.Features.Updates;
using VoltManager.Host;
using VoltManager.Shell;
using VoltManager.Shell.Validation;
using VoltManager.WebView;

namespace VoltManager;

public partial class App
{
    public HardwareInfoService Hardware { get; private set; } = null!;
    public SettingsService Settings { get; private set; } = null!;
    public PowerPlanService Power { get; private set; } = null!;
    public PowerAwakeService Awake { get; private set; } = null!;
    public MonitorService Monitor { get; private set; } = null!;
    public UpdateService Updates { get; private set; } = null!;
    internal UpdateInstallerLauncher UpdateInstallerLauncher { get; private set; } = null!;
    public UpdateCoordinator UpdateCoordinator { get; private set; } = null!;
    public StartupService AutoStart { get; private set; } = null!;
    public AutomationEngine Automation { get; private set; } = null!;
    public HeavyAppDetectionService HeavyApps { get; private set; } = null!;
    public ProtectedFullscreenCoverageService FullscreenCoverage { get; private set; } = null!;
    public AppPowerProfileService AppProfiles { get; private set; } = null!;
    public PowerSourcePlanService PowerSourcePlans { get; private set; } = null!;
    public PowerRequestCoordinator PowerRequests { get; private set; } = null!;
    public BatteryHistoryService BatteryHistory { get; private set; } = null!;
    public ThemeService Theme { get; private set; } = null!;
    public LocalizationService Loc { get; private set; } = null!;
    public ScheduledPowerActionService ScheduledPowerActions { get; private set; } = null!;

    public event Action<object>? GamingModeStateChanged;

    internal object GetGamingModeState()
        => Dispatcher.Invoke(() => _mainWindow?.GamingMode.GetState() ?? new { active = false });

    internal Task<object?> SetGamingModeAsync(bool enabled)
        => Dispatcher.InvokeAsync(() => _mainWindow != null
                ? _mainWindow.GamingMode.SetFromBridgeAsync(enabled)
                : throw new InvalidOperationException(Loc.T("Error_GamingControlUnavailable")))
            .Task.Unwrap();

    internal void NotifyGamingModeStateChanged(object state)
    {
        try { GamingModeStateChanged?.Invoke(state); }
        catch (Exception ex) { Logger.Error("Gaming mode state broadcast failed", ex); }
    }

    internal PowerFlowService PowerFlow { get; } = new();
    internal BatteryPowerSmoother BatteryPowerSmoother { get; } = new();
    internal BatteryHealthService BatteryHealth { get; } = new();
    internal BrightnessService Brightness { get; } = new();
    internal PowerPlanParameterService PowerPlanParameters { get; private set; } = null!;

    private void StartupCore(StartupEventArgs e)
    {
        // Cumulative marks (one batched log after Show) — cold-path cost of each stage.
        var sw = Stopwatch.StartNew();
        var marks = new List<(string Name, long Ms)>(8);
        void Mark(string name)
        {
            marks.Add((name, sw.ElapsedMilliseconds));
            StartupValidationProbe.Mark("host:" + name);
        }

        string? startupCommand = RemoteCommandProtocol.ParseCommandArg(e.Args);

        if (!_singleInstance.TryStart(startupCommand, () =>
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(() => _mainWindow?.ShowFromTray());
        }))
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        Mark("logger+mutex");

        Hardware = new HardwareInfoService();
        Settings = new SettingsService();
        Mark("SettingsService");
        Loc = new LocalizationService();
        Loc.Initialize(Settings.ReadSnapshot);
        Theme = new ThemeService();
        Theme.SetTheme(Settings.ReadSnapshot.ThemeColor);
        Power = new PowerPlanService(Settings);
        PowerPlanParameters = new PowerPlanParameterService(Power);
        Awake = new PowerAwakeService(Settings);
        // Launched via jump list while closed: apply the command, stay in tray.
        bool startMinimized = e.Args.Contains("--minimized") || startupCommand != null;
        bool justUpdated    = e.Args.Contains("--updated");
        _startupSchedule = ComputeStartupDelays(startMinimized, Environment.TickCount64);
        _deferBackgroundGpuSampling = startMinimized;

        Monitor = new MonitorService();
        Monitor.SetSamplingDemand(new MonitorSamplingDemand(
            VisualDetails: !startMinimized,
            GpuProcessDetection: !startMinimized && Settings.ReadSnapshot.HeavyAppDetection?.Enabled == true));
        Mark("MonitorService");
        Updates = new UpdateService(Settings);
        UpdateInstallerLauncher = new UpdateInstallerLauncher();
        AutoStart = new StartupService();
        Automation = new AutomationEngine();
        HeavyApps = new HeavyAppDetectionService(Settings, Monitor.ReadGpu3DByProcess);
        FullscreenCoverage = new ProtectedFullscreenCoverageService(() =>
        {
            HeavyAppDetectionState state = HeavyApps.Current;
            if (!state.ProtectedWorkloadActive) return new HashSet<int>();
            return state.ProtectedProcesses.Select(process => process.ProcessId).ToHashSet();
        });
        AppProfiles = new AppPowerProfileService(Settings);
        PowerSourcePlans = new PowerSourcePlanService(Settings);
        PowerRequests = new PowerRequestCoordinator(
            Settings,
            Power,
            Awake,
            Automation,
            AppProfiles,
            HeavyApps,
            PowerSourcePlans,
            () => _adaptiveResourcesInitialized ? ResourcePressure.Current : null);
        UpdateCoordinator = new UpdateCoordinator(Updates, Settings, PowerRequests.IsProtectedWorkloadActive);
        BatteryHistory = new BatteryHistoryService();
        ScheduledPowerActions = new ScheduledPowerActionService(Settings, new PowerActionExecutor(), new SystemClock());
        var missedPowerNotice = new DeferredTrayNotice();
        ScheduledPowerActions.RelativeScheduleDiscarded += () =>
            Dispatcher.BeginInvoke((Action)missedPowerNotice.Request);
        var dailySaveNotice = new DeferredTrayNotice();
        ScheduledPowerActions.DailyScheduleSaveFailed += () =>
            Dispatcher.BeginInvoke((Action)dailySaveNotice.Request);
        _remoteCommands = new RemoteCommandService();
        _sessionStateCoordinator = new SessionStateCoordinator(
            new SystemSessionSwitchEventSource(),
            OnSessionSamplingStateChanged,
            OnSessionBecameActive);
        _applicationLifecycle = CreateApplicationLifecycleCoordinator();
        _applicationLifecycle.Start();
        Mark("ApplicationLifecycle.Start");

        // Don't force env creation here: MainWindow pulls it lazily.
        _mainWindow = new MainWindow(this, startMinimized, justUpdated);
        Mark("MainWindow");
        if (!startMinimized) _mainWindow.Show();
        missedPowerNotice.Attach(_mainWindow.NotifyRelativeScheduleDiscarded);
        dailySaveNotice.Attach(_mainWindow.NotifyDailyScheduleSaveFailed);
        Mark("Show");
        StartupValidationProbe.Mark("tray_ready");

        if (startupCommand != null)
            _ = Task.Run(() => ApplyRemoteCommand(startupCommand));

        // Jump list is not needed in the first second; defer off the critical path.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(SetupJumpList));

        // Re-register logon task when schema is stale (e.g. Priority 7 → 5).
        MaybeMigrateAutostartTask();

        string timing = string.Join(", ", marks.Select(m => $"{m.Name}={m.Ms}ms"));
        Logger.Info("Startup complete. Timing: " + timing);
    }
}

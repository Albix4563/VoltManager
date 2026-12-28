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
    public IdlePowerGuardService IdlePowerGuard { get; private set; } = null!;
    public PowerRequestCoordinator PowerRequests { get; private set; } = null!;
    public BatteryHistoryService BatteryHistory { get; private set; } = null!;
    public ThemeService Theme { get; private set; } = null!;
    public LocalizationService Loc { get; private set; } = null!;
    public WidgetManager Widgets { get; private set; } = null!;
    public ScheduledPowerActionService ScheduledPowerActions { get; private set; } = null!;
    internal LauncherDiscoveryService Launchers { get; private set; } = null!;

    internal PowerFlowService PowerFlow { get; } = new();
    internal BatteryPowerSmoother BatteryPowerSmoother { get; } = new();
    internal BatteryHealthService BatteryHealth { get; } = new();
    internal BrightnessService Brightness { get; } = new();
    internal StartupAppsService StartupApps { get; } = new();
    internal StorageService Storage { get; } = new();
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
        Theme.SetTheme(Settings.ReadSnapshot.ThemeColor, Settings.ReadSnapshot.CustomThemeColor);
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
        IdlePowerGuard = new IdlePowerGuardService(Settings);
        PowerRequests = new PowerRequestCoordinator(
            Settings,
            Power,
            Awake,
            Automation,
            AppProfiles,
            HeavyApps,
            PowerSourcePlans,
            IdlePowerGuard,
            () => _adaptiveResourcesInitialized ? ResourcePressure.Current : null);
        PowerRequests.ActivePlanChanged += plan =>
        {
            ActivePlan = plan;
            ActivePlanChanged?.Invoke(plan);
        };
        PowerRequests.ManualOverrideChanged += state => ManualOverrideChanged?.Invoke(state);
        PowerRequests.CpuAutomationStateChanged += state =>
        {
            CpuAutomationState = state;
            CpuAutomationStateChanged?.Invoke(state);
        };
        PowerRequests.ActivePlanReasonChanged += state => ActivePlanReasonChanged?.Invoke(state);
        PowerRequests.PowerPlanConflictDetected += notification => PowerPlanConflictDetected?.Invoke(notification);
        UpdateCoordinator = new UpdateCoordinator(Updates, Settings, IsHeavyAppSessionActive);
        Launchers = new LauncherDiscoveryService(Settings);
        BatteryHistory = new BatteryHistoryService();
        var widgetRuntime = new WidgetRuntimeContext(
            Hardware,
            Power,
            Settings,
            Updates,
            AutoStart,
            Monitor,
            Theme,
            Loc,
            Awake,
            FullscreenCoverage,
            PowerRequests,
            () => _adaptiveResourcesInitialized ? ResourcePressure.Current : new Performance.ResourcePressureState(),
            requestFresh => RefreshHardwareSamplingDemand(requestFresh),
            PrepareWebViewCacheAsync,
            (webView, subscribeGlobalEvents, widgetType) => new HostBridge(
                webView, Hardware, Power, Settings, Updates, AutoStart, Monitor, this, subscribeGlobalEvents, widgetType));
        Widgets = new WidgetManager(
            Settings,
            Theme,
            Loc,
            () => WebViewEnvironment,
            requestFresh => RefreshHardwareSamplingDemand(requestFresh),
            (manager, item, environment, size, placement) =>
                new WidgetWindow(widgetRuntime, manager, item, environment, size, placement));
        ScheduledPowerActions = new ScheduledPowerActionService(Settings, new PowerActionExecutor(), new SystemClock());
        _remoteCommands = new RemoteCommandService();
        _sessionStateCoordinator = new SessionStateCoordinator(
            new SystemSessionSwitchEventSource(),
            OnSessionSamplingStateChanged,
            OnSessionBecameActive);
        _applicationLifecycle = CreateApplicationLifecycleCoordinator();
        _applicationLifecycle.Start();
        Mark("ApplicationLifecycle.Start");

        // Don't force env creation here: MainWindow/Widgets pull it lazily.
        _mainWindow = new MainWindow(this, startMinimized, justUpdated);
        Mark("MainWindow");
        if (!startMinimized) _mainWindow.Show();
        Mark("Show");
        StartupValidationProbe.Mark("tray_ready");
        // Widgets are best-effort: a broken widget must not abort startup.
        try
        {
            if (Settings.ReadSnapshot.Widgets.Enabled)
                Widgets.ShowEnabledStaggered(
                    _startupSchedule.WidgetInitialDelay,
                    _startupSchedule.WidgetStaggerDelay,
                    dashboardReady: startMinimized ? null : _mainWindow.InitialDashboardNavigation);
        }
        catch (Exception ex) { Logger.Error("Widget startup failed", ex); }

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

using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Features.Gaming;
using VoltManager.Host;
using VoltManager.WebView;

namespace VoltManager.Shell;

public partial class MainWindow
{
    private readonly UiMetricsPublisher _adaptiveUiMetricsPublisher = new();
    private bool _adaptiveResourcesEnabled;
    private bool _adaptiveWindowActive;
    private bool _adaptiveFullscreenCovered;
    private bool _wasAdaptiveVisible;
    private int _adaptiveSurfaceEpoch;
    private (ulong Id, int Epoch) _adaptiveNavigationStart;
    private (long Revision, ulong Navigation)? _publishedTrayNavigation;
    private IntPtr _adaptiveHwnd;
    private CoreWebView2? _adaptiveNavigationCore;

    internal void InitializeAdaptiveResourceManagement()
    {
        if (_adaptiveResourcesEnabled) return;
        _adaptiveResourcesEnabled = true;

        _app.ResourcePressure.StateChanged += OnAdaptiveResourceStateChanged;
        IsVisibleChanged += OnAdaptiveWindowVisibilityChanged;
        StateChanged += OnAdaptiveWindowStateChanged;
        Activated += OnAdaptiveWindowActivationChanged;
        Deactivated += OnAdaptiveWindowActivationChanged;
        _app.FullscreenCoverage.CoverageChanged += OnAdaptiveCoverageChanged;
        Closed += OnAdaptiveWindowClosed;

        _adaptiveHwnd = new WindowInteropHelper(this).Handle;
        if (_adaptiveHwnd != IntPtr.Zero)
            _app.FullscreenCoverage.RegisterSurface(_adaptiveHwnd);
        AttachAdaptiveNavigationCore(_webViewLifecycleBinding.Current);
        SyncAdaptiveVisibility();
        ScheduleAdaptiveMetricsHook();
    }

    private void AttachAdaptiveNavigationCore(CoreWebView2? core)
    {
        if (!_adaptiveResourcesEnabled || core == null || ReferenceEquals(core, _adaptiveNavigationCore)) return;
        DetachAdaptiveNavigationCore();
        _adaptiveNavigationCore = core;
        core.NavigationCompleted += OnAdaptiveNavigationCompleted;
        SyncAdaptiveMemoryUsageTarget();
        ScheduleAdaptiveMetricsHook();
    }

    private void DetachAdaptiveNavigationCore()
    {
        var old = _adaptiveNavigationCore;
        _adaptiveNavigationCore = null;
        _adaptiveNavigationStart = default;
        if (old == null) return;
        try { old.NavigationCompleted -= OnAdaptiveNavigationCompleted; }
        catch (Exception ex) { Logger.Warn("Old adaptive navigation handler cleanup failed: " + ex.Message); }
    }

    private void OnAdaptiveNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        var navigation = _adaptiveNavigationStart;
        if (!e.IsSuccess || e.NavigationId != navigation.Id || !_webViewLifecycleBinding.IsCurrent(sender)) return;
        ScheduleAdaptiveMetricsHook();
        long revision = _dashboardRevision;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() =>
            {
                if (navigation != _adaptiveNavigationStart || revision != _dashboardRevision) return; // A newer document began before idle.
                if (_trayOpen != null || _publishedTrayNavigation == (revision, navigation.Id)) return; // This explicit open publishes once, at its route acknowledgement.
                PublishFreshAdaptiveState(navigation.Epoch);
                if (ValidationEnvironment.IsActive)
                    Logger.Info("Validation marker: fresh adaptive state published after navigation.");
            }));
    }

    private void ScheduleAdaptiveMetricsHook()
    {
        if (!_adaptiveResourcesEnabled) return;
        long revision = _dashboardRevision;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() => { if (revision == _dashboardRevision) EnsureAdaptiveMetricsHook(); }));
    }

    private void EnsureAdaptiveMetricsHook()
    {
        if (!_adaptiveResourcesEnabled || !_hostEventsWired) return;
        // Idempotent replacement. The original handler mixes UI transport with the
        // gaming reminder; OnAdaptiveMetricsUpdated preserves the reminder separately.
        _app.Monitor.MetricsUpdated -= OnMetricsUpdated;
        _app.Monitor.MetricsUpdated -= OnAdaptiveMetricsUpdated;
        _app.Monitor.MetricsUpdated += OnAdaptiveMetricsUpdated;
        _adaptiveUiMetricsPublisher.ResetCadence();
        PushAdaptiveResourceProfile(_app.ResourcePressure.Current);
    }

    private void OnAdaptiveMetricsUpdated(MetricsSnapshot metrics)
    {
        var state = _app.ResourcePressure.Current;
        var plan = WebViewResourceController.Resolve(state.Profile, _webViewVisible, _adaptiveWindowActive);
        if (_adaptiveUiMetricsPublisher.TryTake(metrics, plan, DateTime.UtcNow, out var snapshot) && snapshot != null)
            _bridge?.PushEvent(BridgeEventNames.Metrics, snapshot);

        // Keep the existing manual-performance gaming reminder at the safety sampling
        // cadence; only the WebView transport above is downsampled.
        if (_gamingMode.ObserveCpu(metrics.Cpu, DateTime.UtcNow) != GamingModeReminderDecision.Prompt)
            return;
        if (Interlocked.Exchange(ref _gamingReminderPromptRunning, 1) == 1)
            return;

        _ = Dispatcher.InvokeAsync(() =>
        {
            try { _gamingMode.ShowReminder(metrics.Cpu); }
            finally { Interlocked.Exchange(ref _gamingReminderPromptRunning, 0); }
        });
    }

    private void OnAdaptiveResourceStateChanged(ResourcePressureState state)
    {
        if (!_adaptiveResourcesEnabled) return;
        EnsureAdaptiveMetricsHook();
        _adaptiveUiMetricsPublisher.ResetCadence();
        PushAdaptiveResourceProfile(state);
        SyncAdaptiveMemoryUsageTarget();
        _autoUpdates.ResumeDeferredUpdateWorkAfterProtectedSession(state);
    }

    private void PushAdaptiveResourceProfile(ResourcePressureState state, bool? visibleOverride = null)
    {
        bool visible = visibleOverride ?? state.UiVisible;
        bool active = visible && _adaptiveWindowActive;
        var plan = WebViewResourceController.Resolve(state.Profile, visible, active);
        _bridge?.PushEvent(BridgeEventNames.ResourceProfileChanged, new
        {
            profile = state.Profile.ToString().ToLowerInvariant(),
            reason = state.Reason,
            gameActive = state.GameActive,
            workloadActive = state.WorkloadActive,
            protectedWorkloadActive = state.ProtectedWorkloadActive,
            uiVisible = visible,
            surfaceEpoch = _adaptiveSurfaceEpoch,
            uiActive = active,
            vramPercent = state.VramPercent,
            reducedEffects = plan.ReducedEffects,
            metricsIntervalMs = plan.PublishMetrics ? (int)plan.MetricsInterval.TotalMilliseconds : 0,
            allowProcessPolling = plan.AllowProcessPolling,
            processPollingIntervalMs = plan.AllowProcessPolling
                ? (int)plan.ProcessPollingInterval.TotalMilliseconds
                : 0,
        });
    }

    private void OnAdaptiveWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        => SyncAdaptiveVisibility();

    private void OnAdaptiveWindowStateChanged(object? sender, EventArgs e)
        => SyncAdaptiveVisibility();

    private void OnAdaptiveWindowActivationChanged(object? sender, EventArgs e)
        => SyncAdaptiveVisibility();

    internal bool HasVisibleResourceSurface
        => !_webViewTray.IsParked && IsVisible && WindowState != WindowState.Minimized && !_adaptiveFullscreenCovered;

    private void OnAdaptiveCoverageChanged(IntPtr hwnd, bool covered)
    {
        if (hwnd != _adaptiveHwnd || !_adaptiveResourcesEnabled) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!_adaptiveResourcesEnabled || hwnd != _adaptiveHwnd) return;
            _adaptiveFullscreenCovered = covered;
            SyncAdaptiveVisibility();
        });
    }

    private void SyncAdaptiveVisibility()
    {
        if (!_adaptiveResourcesEnabled) return;
        bool visible = HasVisibleResourceSurface;
        bool active = visible && IsActive;
        bool hidFromVisible = _wasAdaptiveVisible && !visible;
        _wasAdaptiveVisible = visible;
        _adaptiveWindowActive = active;
        UpdateWebViewVisibility();
        _app.ResourcePressure.SetUiVisible(visible);
        if (visible) _adaptiveUiMetricsPublisher.ResetCadence();
        SyncAdaptiveMemoryUsageTarget();
        PushAdaptiveResourceProfile(_app.ResourcePressure.Current);
        _app.RefreshHardwareSamplingDemand();
        if (hidFromVisible && !_webViewTray.IsParked && _webViewTray.TryGetActiveEpoch(out var epoch))
        {
            long revision = _webViewTray.VisibilityRevision;
            _ = Task.Run(() =>
            {
                if (!epoch.IsCancellationRequested && !_webViewVisible && _webViewTray.VisibilityRevision == revision)
                    _app.MemoryTrimmer.TryTrim(compactGc: true);
            });
        }
    }

    internal void SyncAdaptiveMemoryUsageTarget()
    {
        if (!_adaptiveResourcesEnabled) return;
        ResourceProfile profile = _app.ResourcePressure.Current.Profile;
        // An explicitly requested controller is booting, not parked. Don't ask Chromium to conserve
        // aggressively during this bounded interval. Sampling visibility itself is still physical.
        bool lowMemory = WebViewResourceController.ShouldUseLowMemoryTarget(profile, HasVisibleResourceSurface || _trayOpen != null);
        ApplyWebViewMemoryUsageTarget(lowMemory);
    }

    private void PublishFreshAdaptiveStateAfterResume() => PublishFreshAdaptiveState(navigationEpoch: null);

    private void PublishFreshAdaptiveState(int? navigationEpoch)
    {
        if (!_adaptiveResourcesEnabled || !_webViewVisible) return;
        HostBridge? bridge = _bridge;
        if (bridge == null) return;

        _adaptiveUiMetricsPublisher.ResetCadence();
        OnAdaptiveMetricsUpdated(_app.Monitor.Latest);
        PushAdaptiveResourceProfile(_app.ResourcePressure.Current);
        var plan = _app.PowerRequests.ActivePlan;
        var settings = _app.Settings.ReadSnapshot;
        bridge.PushEvent(BridgeEventNames.ActivePlanChanged, new
        {
            plan = plan?.PlanId,
            guid = plan?.Guid,
            name = plan?.Name
        });
        bridge.PushEvent(BridgeEventNames.ActivePlanReasonChanged, _app.PowerRequests.GetActivePlanReason());
        bridge.PushEvent(BridgeEventNames.AutomationStateChanged, new
        {
            masterEnabled = settings.MasterAutomationEnabled,
            @override = settings.Override
        });
        bridge.PushEvent(BridgeEventNames.ManualOverrideChanged, new { @override = settings.Override });
        bridge.PushEvent(BridgeEventNames.CpuAutomationStateChanged, _app.PowerRequests.CpuAutomationState);
        bridge.PushEvent(BridgeEventNames.GamingModeChanged, _gamingMode.GetState());
        bridge.PushEvent(BridgeEventNames.KeepAwakeChanged, _app.Awake.GetState());
        bridge.PushEvent(BridgeEventNames.PowerSourcePlanChanged, _app.PowerSourcePlans.Current);
        bridge.PushEvent(BridgeEventNames.ScheduledPowerActionChanged, _app.ScheduledPowerActions.GetState());
        // A new document already asks for its own rich snapshot. Mark its thin echo, even
        // when this WebView is reloaded in a host which has already survived several hides.
        var widgets = _app.Widgets.GetSettings();
        bridge.PushEvent(BridgeEventNames.WidgetsStateChanged, navigationEpoch.HasValue
            ? new { widgets.Enabled, widgets.Appearance, widgets.Items, navigationEpoch }
            : widgets);
        bridge.PushEvent(BridgeEventNames.AppPowerProfileActivityChanged, _app.AppProfiles.Current);
        bridge.PushEvent(BridgeEventNames.HeavyAppActivityChanged, _app.HeavyApps.Current);
        bridge.PushEvent(BridgeEventNames.ThemeChanged, _app.Theme.GetWebTheme());
        bridge.PushEvent(BridgeEventNames.LanguageChanged, new
        {
            language = _app.Loc.CurrentLanguage,
            locale = _app.Loc.CurrentCulture.Name
        });
        bridge.PushEvent(BridgeEventNames.FontChanged, new { font = settings.Font });
        bridge.PushEvent(BridgeEventNames.GlobalHotkeysChanged, new { registrations = _lastHotkeyRegistrations });
    }

    private void OnAdaptiveWindowClosed(object? sender, EventArgs e)
    {
        if (!_adaptiveResourcesEnabled) return;
        _adaptiveResourcesEnabled = false;
        try { _app.ResourcePressure.StateChanged -= OnAdaptiveResourceStateChanged; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        try { _app.Monitor.MetricsUpdated -= OnAdaptiveMetricsUpdated; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        try { IsVisibleChanged -= OnAdaptiveWindowVisibilityChanged; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        try { StateChanged -= OnAdaptiveWindowStateChanged; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        try { Activated -= OnAdaptiveWindowActivationChanged; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        try { Deactivated -= OnAdaptiveWindowActivationChanged; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        try { _app.FullscreenCoverage.CoverageChanged -= OnAdaptiveCoverageChanged; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        try { _app.FullscreenCoverage.UnregisterSurface(_adaptiveHwnd); } catch { /* best-effort: hot-path surface cleanup must stay non-fatal. */ }
        DetachAdaptiveNavigationCore();
    }
}

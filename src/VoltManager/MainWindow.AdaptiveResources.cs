using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using VoltManager.Bridge;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Services;

namespace VoltManager;

public partial class MainWindow
{
    private readonly UiMetricsPublisher _adaptiveUiMetricsPublisher = new();
    private bool _adaptiveResourcesEnabled;
    private bool _adaptiveWindowActive;
    private bool _adaptiveFullscreenCovered;
    private bool _wasAdaptiveVisible;
    private int _adaptiveSurfaceEpoch;
    private (ulong Id, int Epoch) _adaptiveNavigationStart;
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
        WebView.CoreWebView2InitializationCompleted += OnAdaptiveCoreWebViewInitialized;
        _app.FullscreenCoverage.CoverageChanged += OnAdaptiveCoverageChanged;
        Closed += OnAdaptiveWindowClosed;

        _adaptiveHwnd = new WindowInteropHelper(this).Handle;
        if (_adaptiveHwnd != IntPtr.Zero)
            _app.FullscreenCoverage.RegisterSurface(_adaptiveHwnd);
        AttachAdaptiveNavigationCore(WebView.CoreWebView2);
        SyncAdaptiveVisibility();
        ScheduleAdaptiveMetricsHook();
    }

    private void OnAdaptiveCoreWebViewInitialized(object? sender, CoreWebView2InitializationCompletedEventArgs e)
    {
        if (!e.IsSuccess) return;
        AttachAdaptiveNavigationCore(WebView.CoreWebView2);
        SyncAdaptiveMemoryUsageTarget();

        // WireWebViewCore subscribes the legacy metrics handler immediately after
        // EnsureCoreWebView2Async completes. ApplicationIdle runs after that continuation,
        // allowing us to atomically replace it with the coalescing publisher.
        ScheduleAdaptiveMetricsHook();
    }

    private void AttachAdaptiveNavigationCore(CoreWebView2? core)
    {
        if (core == null || ReferenceEquals(core, _adaptiveNavigationCore)) return;
        if (_adaptiveNavigationCore != null)
        {
            try { _adaptiveNavigationCore.NavigationCompleted -= OnAdaptiveNavigationCompleted; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        }
        _adaptiveNavigationCore = core;
        core.NavigationCompleted += OnAdaptiveNavigationCompleted;
    }

    private void OnAdaptiveNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        var navigation = _adaptiveNavigationStart;
        if (!e.IsSuccess || e.NavigationId != navigation.Id) return;
        ScheduleAdaptiveMetricsHook();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() =>
            {
                if (navigation != _adaptiveNavigationStart) return; // A newer document began before idle.
                PublishFreshAdaptiveState(navigation.Epoch);
                if (ValidationEnvironment.IsActive)
                    Logger.Info("Validation marker: fresh adaptive state published after navigation.");
            }));
    }

    private void ScheduleAdaptiveMetricsHook()
    {
        if (!_adaptiveResourcesEnabled) return;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(EnsureAdaptiveMetricsHook));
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
        if (_gamingReminder.ObserveCpu(metrics.Cpu, DateTime.UtcNow) != GamingModeReminderDecision.Prompt)
            return;
        if (Interlocked.Exchange(ref _gamingReminderPromptRunning, 1) == 1)
            return;

        _ = Dispatcher.InvokeAsync(() =>
        {
            try { ShowGamingModeReminder(metrics.Cpu); }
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
        ResumeDeferredUpdateWorkAfterProtectedSession(state);
    }

    private void PushAdaptiveResourceProfile(ResourcePressureState state)
    {
        var plan = WebViewResourceController.Resolve(state.Profile, state.UiVisible, _adaptiveWindowActive);
        _bridge?.PushEvent(BridgeEventNames.ResourceProfileChanged, new
        {
            profile = state.Profile.ToString().ToLowerInvariant(),
            reason = state.Reason,
            gameActive = state.GameActive,
            workloadActive = state.WorkloadActive,
            protectedWorkloadActive = state.ProtectedWorkloadActive,
            uiVisible = state.UiVisible,
            surfaceEpoch = _adaptiveSurfaceEpoch,
            uiActive = _adaptiveWindowActive,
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
        => IsVisible && WindowState != WindowState.Minimized && !_adaptiveFullscreenCovered;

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
        bool windowVisible = IsVisible && WindowState != WindowState.Minimized;
        bool visible = windowVisible && !_adaptiveFullscreenCovered;
        bool active = visible && IsActive;
        bool hidFromVisible = _wasAdaptiveVisible && !visible;
        _wasAdaptiveVisible = visible;
        _adaptiveWindowActive = active;
        _webViewTray.SetVisible(visible);
        _app.ResourcePressure.SetUiVisible(visible);
        if (visible) _adaptiveUiMetricsPublisher.ResetCadence();
        SyncAdaptiveMemoryUsageTarget();
        PushAdaptiveResourceProfile(_app.ResourcePressure.Current);
        _app.RefreshHardwareSamplingDemand();
        if (hidFromVisible)
            _ = Task.Run(() => _app.MemoryTrimmer.TryTrim(compactGc: true));
    }

    internal void SyncAdaptiveMemoryUsageTarget()
    {
        if (!_adaptiveResourcesEnabled) return;
        ResourceProfile profile = _app.ResourcePressure.Current.Profile;
        bool lowMemory = WebViewResourceController.ShouldUseLowMemoryTarget(profile, HasVisibleResourceSurface);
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
        var plan = _app.ActivePlan;
        var settings = _app.Settings.Current;
        bridge.PushEvent(BridgeEventNames.ActivePlanChanged, new
        {
            plan = plan?.PlanId,
            guid = plan?.Guid,
            name = plan?.Name
        });
        bridge.PushEvent(BridgeEventNames.ActivePlanReasonChanged, _app.GetActivePlanReason());
        bridge.PushEvent(BridgeEventNames.AutomationStateChanged, new
        {
            masterEnabled = settings.MasterAutomationEnabled,
            @override = settings.Override
        });
        bridge.PushEvent(BridgeEventNames.ManualOverrideChanged, new { @override = settings.Override });
        bridge.PushEvent(BridgeEventNames.CpuAutomationStateChanged, _app.CpuAutomationState);
        bridge.PushEvent(BridgeEventNames.GamingModeChanged, GetGamingModeState());
        bridge.PushEvent(BridgeEventNames.KeepAwakeChanged, _app.Awake.GetState());
        bridge.PushEvent(BridgeEventNames.PowerSourcePlanChanged, _app.PowerSourcePlans.Current);
        bridge.PushEvent(BridgeEventNames.IdlePowerGuardChanged, _app.IdlePowerGuard.Current);
        bridge.PushEvent(BridgeEventNames.ScheduledPowerActionChanged, _app.ScheduledPowerActions.GetState());
        // A new document already asks for its own rich snapshot. Mark its thin echo, even
        // when this WebView is reloaded in a host which has already survived several hides.
        var widgets = _app.Widgets.GetState();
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
        try { WebView.CoreWebView2InitializationCompleted -= OnAdaptiveCoreWebViewInitialized; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        try { _app.FullscreenCoverage.CoverageChanged -= OnAdaptiveCoverageChanged; } catch { /* best-effort: hot-path event cleanup must stay non-fatal. */ }
        try { _app.FullscreenCoverage.UnregisterSurface(_adaptiveHwnd); } catch { /* best-effort: hot-path surface cleanup must stay non-fatal. */ }
        try
        {
            if (_adaptiveNavigationCore != null)
                _adaptiveNavigationCore.NavigationCompleted -= OnAdaptiveNavigationCompleted;
        }
        catch { /* best-effort: adaptive-resource probing must stay non-fatal. */ }
        _adaptiveNavigationCore = null;
    }
}

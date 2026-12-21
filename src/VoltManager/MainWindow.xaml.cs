using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Bridge;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;
using Media = System.Windows.Media;

namespace VoltManager;

public partial class MainWindow : Window
{
    private const double DesiredMinWidth = 1200;
    private const double DesiredMinHeight = 820;
    private const int WmExitSizeMove = 0x0232;
    private const int MdtEffectiveDpi = 0;
    private const uint MonitorDefaultToNearest = 2;
    private readonly App _app;
    private Task<CoreWebView2Environment>? _webViewEnvironment;
    internal WebView2? WebView { get; private set; }
    private Task<CoreWebView2Environment>? _failedDashboardEnvironment;
    private CancellationTokenSource? _controllerLifetime;
    private long _dashboardRevision;
    private long _explicitOpenRevision, _hardCloseRevision;
    private bool _initialLaunchAllowed = true;
    private HostBridge? _bridge;
    private bool _exiting;
    private readonly bool _justUpdated;
    private bool _updatePromptOpen;
    private readonly GamingModeReminderService _gamingReminder = new();
    private int _gamingReminderPromptRunning;
    private bool _hostEventsWired;
    private volatile bool _webViewVisible;
    private readonly bool _startMinimized;
    private bool _hasShownWindow;
    private WindowState _lastVisibleWindowState = WindowState.Normal;
    private bool _webViewReady;
    private readonly WebViewNavigationReadiness<CoreWebView2> _navigationReady = new();
    private AsyncSingleFlight _webViewInitialization = new();
    private readonly DashboardMountWatchdog _dashboardMount = new();
    private bool _dashboardLoadFailed;
    private DashboardNavigationGuard _dashboardNavigationGuard = new();
    private readonly WebViewTrayCoordinator _webViewTray;
    private readonly WebViewLifecycleBinding<CoreWebView2> _webViewLifecycleBinding;
    private readonly SlidingFailureWindow _gpuFailureWindow = new(3, TimeSpan.FromMinutes(10));
    private bool _startupToastDone;
    private int _runtimeStopped;
    // Stable document version for HTTP/V8 code cache across tray reopens (not wall-clock).
    private static readonly string AppDocumentVersion =
        typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    private readonly Stopwatch _navStopwatch = new();
    private readonly TaskCompletionSource _initialDashboardNavigation =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task InitialDashboardNavigation => _initialDashboardNavigation.Task;
    private readonly GlobalHotkeyService _globalHotkeys = new();
    private IReadOnlyDictionary<string, bool> _lastHotkeyRegistrations =
        new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    private HwndSource? _hotkeySource;
    private CoreWebView2MemoryUsageTargetLevel? _lastMemoryUsageTargetLevel;

    private static readonly TimeSpan SlowRestoreFeedbackDelay = TimeSpan.FromMilliseconds(150);

    public MainWindow(App app, bool startMinimized, bool justUpdated = false,
        Task<CoreWebView2Environment>? webViewEnvironment = null)
    {
        _app = app;
        // May stay null until EnsureWebViewAsync — tray-only sessions skip Chromium.
        _webViewEnvironment = webViewEnvironment;
        _justUpdated = justUpdated;
        _startMinimized = startMinimized;
        InitializeComponent();
        _webViewLifecycleBinding = new WebViewLifecycleBinding<CoreWebView2>(
            AttachWebViewLifecycle,
            DetachWebViewLifecycle);
        _webViewTray = new WebViewTrayCoordinator(new DashboardSurface(this));
        _webViewTray.Start(initiallyVisible: false);
        SourceInitialized += (_, _) =>
        {
            BindGlobalHotkeys();
            UpdateAdaptiveMinimumSize();
        };
        // DpiChanged also fires mid-drag across monitors: only refresh the minimum there,
        // bounds are clamped once the move ends (WM_EXITSIZEMOVE).
        DpiChanged += (_, _) => UpdateAdaptiveMinimumSize(clampBounds: false);
        ApplyHostTheme();
        // Tray-only launch: keep Chromium unborn until the user opens the window.
        Loaded += OnFirstDashboardLoaded;
        IsVisibleChanged += (_, _) => UpdateWebViewVisibility();
        StateChanged += (_, _) =>
        {
            _lastVisibleWindowState = MainWindowStatePolicy.RememberVisibleState(WindowState, _lastVisibleWindowState);
            UpdateWebViewVisibility();
            if (WindowState == WindowState.Normal) UpdateAdaptiveMinimumSize();
        };
        Closing += OnClosingToTray;
        Closed += (_, _) => StopRuntime();
        // Fires from timer threads; tooltip lives on the UI thread. BeginInvoke, never Invoke:
        // these events are raised while services hold their own locks (e.g. the scheduler's
        // _sync around Settings.Update), and a synchronous hop would deadlock against a
        // UI-thread call waiting for the same lock.
        _app.ActivePlanChanged += _ => Dispatcher.BeginInvoke(RefreshTrayTooltip);
        _app.Settings.SettingsChanged += s => Dispatcher.BeginInvoke(() =>
        {
            _app.Theme.SetTheme(s.ThemeColor, s.CustomThemeColor);
            // Keep the main WebView font in sync with disk (import/other writers).
            _bridge?.PushEvent(BridgeEventNames.FontChanged, new { font = s.Font });
            BindGlobalHotkeys();
        });
        _app.Theme.ThemeChanged += _ => Dispatcher.Invoke(() =>
        {
            ApplyHostTheme();
            _bridge?.PushEvent(BridgeEventNames.ThemeChanged, _app.Theme.GetWebTheme());
        });
        _app.Loc.LanguageChanged += (code, culture) => Dispatcher.Invoke(() =>
        {
            LocalizeTrayMenu();
            _app.Widgets.PushLanguage();
            _bridge?.PushEvent(BridgeEventNames.LanguageChanged, new { language = code, locale = culture.Name });
        });
        _app.HeavyApps.ActivityChanged += OnHeavyAppActivityChangedForUpdates;
        _app.UpdateCoordinator.UpdateAvailable += OnCoordinatorUpdateAvailable;
        _app.UpdateCoordinator.InstallRequested += OnCoordinatorInstallRequested;
        LocalizeTrayMenu();
        InitializeAutoUpdateLifecycle();

        WindowState initialState = MainWindowStatePolicy.GetInitialState(
            startMinimized,
            _app.Settings.Current.StartMaximized);
        if (startMinimized)
        {
            // Window object exists for tray lifetime; WebView stays uncreated.
            WindowState = initialState;
            ShowInTaskbar = false;
            Show();
            Hide();
        }
        else
        {
            _hasShownWindow = true;
            _lastVisibleWindowState = MainWindowStatePolicy.RememberVisibleState(initialState, _lastVisibleWindowState);
            WindowState = initialState;
        }
    }

    private async void OnFirstDashboardLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstDashboardLoaded;
        if (_initialLaunchAllowed && !_startMinimized && IsVisible)
            await ShowFromTrayWithFeedbackAsync(activateWindow: false);
    }

    private void BindGlobalHotkeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        _hotkeySource ??= HwndSource.FromHwnd(hwnd);
        if (_hotkeySource != null && !_hotkeyHookInstalled)
        {
            _hotkeySource.AddHook(GlobalHotkeyWndProc);
            _hotkeyHookInstalled = true;
        }

        _lastHotkeyRegistrations = _globalHotkeys.Rebind(hwnd, _app.Settings.Current.GlobalHotkeys);
        _bridge?.PushEvent(BridgeEventNames.GlobalHotkeysChanged, new { registrations = _lastHotkeyRegistrations });
    }

    private void UpdateAdaptiveMinimumSize(bool clampBounds = true)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;

        var (scaleX, scaleY) = GetMonitorScale(monitor, hwnd);

        double workWidth = Math.Max(1, (info.rcWork.Right - info.rcWork.Left) / scaleX);
        double workHeight = Math.Max(1, (info.rcWork.Bottom - info.rcWork.Top) / scaleY);
        MinWidth = Math.Min(DesiredMinWidth, workWidth);
        MinHeight = Math.Min(DesiredMinHeight, workHeight);

        if (!clampBounds || WindowState != WindowState.Normal) return;

        double width = Math.Clamp(Width, MinWidth, workWidth);
        double height = Math.Clamp(Height, MinHeight, workHeight);
        if (!AreClose(Width, width)) Width = width;
        if (!AreClose(Height, height)) Height = height;

        double workLeft = info.rcWork.Left / scaleX;
        double workTop = info.rcWork.Top / scaleY;
        double workRight = info.rcWork.Right / scaleX;
        double workBottom = info.rcWork.Bottom / scaleY;
        double left = double.IsFinite(Left) ? Left : workLeft;
        double top = double.IsFinite(Top) ? Top : workTop;
        Left = Math.Clamp(left, workLeft, Math.Max(workLeft, workRight - width));
        Top = Math.Clamp(top, workTop, Math.Max(workTop, workBottom - height));
    }

    private (double X, double Y) GetMonitorScale(IntPtr monitor, IntPtr hwnd)
    {
        try
        {
            if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
                return (dpiX / 96d, dpiY / 96d);
        }
        catch (DllNotFoundException) { /* best-effort: optional native DPI API is unavailable. */ }
        catch (EntryPointNotFoundException) { /* best-effort: optional native DPI API is unavailable. */ }

        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi > 0)
            {
                double scale = dpi / 96d;
                return (scale, scale);
            }
        }
        catch (EntryPointNotFoundException) { /* best-effort: optional native DPI API is unavailable. */ }

        var fallback = Media.VisualTreeHelper.GetDpi(this);
        double fallbackX = fallback.DpiScaleX > 0 ? fallback.DpiScaleX : 1;
        double fallbackY = fallback.DpiScaleY > 0 ? fallback.DpiScaleY : 1;
        return (fallbackX, fallbackY);
    }

    private static bool AreClose(double left, double right)
        => Math.Abs(left - right) < 0.01;

    private bool _hotkeyHookInstalled;

    private IntPtr GlobalHotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmExitSizeMove)
        {
            UpdateAdaptiveMinimumSize();
            return IntPtr.Zero;
        }

        if (msg != GlobalHotkeyService.WmHotkey || !_globalHotkeys.TryGetCommand(wParam.ToInt32(), out var command))
            return IntPtr.Zero;

        handled = true;
        _ = Task.Run(() => _app.ApplyRemoteCommand(command));
        return IntPtr.Zero;
    }

    private bool IsCurrentDashboard(WebView2 control, CancellationToken epoch)
        => !epoch.IsCancellationRequested && !_exiting && _runtimeStopped == 0 && ReferenceEquals(WebView, control);

    private Task EnsureWebViewAsync(CancellationToken epoch)
    {
        epoch.ThrowIfCancellationRequested();
        // A visibility notification must not recreate a failed controller before an explicit Retry.
        if (_dashboardLoadFailed || (_webViewReady && _webViewLifecycleBinding.Current != null)) return Task.CompletedTask;
        return _webViewInitialization.Run(() => InitWebViewAsync(epoch));
    }

    private WebView2 CreateDashboardControl(CancellationToken epoch)
    {
        var color = _app.Theme.CurrentPalette.Background;
        var control = new WebView2
        {
            Visibility = Visibility.Hidden,
            DefaultBackgroundColor = Drawing.Color.FromArgb(color.R, color.G, color.B)
        };
        _controllerLifetime = CancellationTokenSource.CreateLinkedTokenSource(epoch);
        WebView = control;
        control.CoreWebView2InitializationCompleted += OnThemeBootstrapCoreInitialized;
        RootGrid.Children.Insert(0, control);
#if VOLTMANAGER_VALIDATION_HOOKS
        _restoreTrial?.Invoke("created", control, null);
#endif
        if (_trayOpen is { } open) TraceTrayPresentation("attached", open.Target);
        return control;
    }

    private async Task InitWebViewAsync(CancellationToken epoch)
    {
        epoch.ThrowIfCancellationRequested();
        if (WebView != null && _controllerLifetime == null) ReleaseDashboardControl();
        WebView2 control = WebView ?? CreateDashboardControl(epoch);
        if (!IsCurrentDashboard(control, epoch) || _controllerLifetime is not { } owned) return;
        CancellationToken lifetime = owned.Token;
#if VOLTMANAGER_VALIDATION_HOOKS
        var layoutTrial = ValidationLayoutTrial == null ? null : BindLayoutTrial(control, epoch, lifetime);
#endif
        StartupValidationProbe.Mark("webview_environment_requested");
        // On an ordinary reopen query the provider again: widgets may have replaced a
        // crashed browser while no dashboard existed. Never replace a healthy shared
        // environment merely because this window closed or reopened.
        var environmentTask = _webViewEnvironment ??= _failedDashboardEnvironment is { } failed
            ? _app.RecoverWebViewEnvironment(failed) : _app.WebViewEnvironment;
        try
        {
            var environment = await environmentTask.WaitAsync(lifetime);
            if (!IsCurrentDashboard(control, lifetime)) return;
            StartupValidationProbe.Mark("webview_environment_ready");
            await WebViewDiskCacheMaintenance.InitializeDefaultControllerAsync(control, environment, lifetime
#if VOLTMANAGER_VALIDATION_HOOKS
                , layoutTrial
#endif
            );
            if (!IsCurrentDashboard(control, lifetime)) return;
            StartupValidationProbe.Mark("webview_core_ready");
            bool ready = await WireWebViewCoreAsync(control, !_hostEventsWired, lifetime);
            if (!IsCurrentDashboard(control, lifetime) || !ready) return;
            _webViewReady = true;
            _failedDashboardEnvironment = null;
            if (_webViewLifecycleBinding.Current is { } core) RequestTrayReveal(core);
        }
        catch (Exception) when (!IsCurrentDashboard(control, lifetime)) { /* retired while awaiting native work */ }
        catch
        {
            if (environmentTask.IsFaulted || environmentTask.IsCanceled)
                _failedDashboardEnvironment = environmentTask;
            ReleaseDashboardControl();
            throw;
        }
    }

    /// <summary>
    /// Binds CoreWebView2 + HostBridge. App-level event subscriptions run once
    /// (firstBoot); recovery after BrowserProcessExited only re-binds the WebView.
    /// </summary>
    private async Task<bool> WireWebViewCoreAsync(WebView2 control, bool firstBoot, CancellationToken epoch)
    {
        var core = control.CoreWebView2
            ?? throw new InvalidOperationException("CoreWebView2 not ready");
        string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        core.SetVirtualHostNameToFolderMapping("app.local", wwwroot,
            CoreWebView2HostResourceAccessKind.DenyCors);

#if DEBUG
        core.Settings.AreDevToolsEnabled = true;
#else
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        // Local dashboard: no form autofill state / password store to keep around.
        try { core.Settings.IsGeneralAutofillEnabled = false; } catch { /* older runtime */ }
        try { core.Settings.IsPasswordAutosaveEnabled = false; } catch { /* older runtime */ }
        _lastMemoryUsageTargetLevel = null;

        _bridge?.Dispose();
        _bridge = new HostBridge(control, _app.Hardware, _app.Power, _app.Settings, _app.Updates,
            _app.AutoStart, _app.Monitor, _app, dashboardUpdates: DashboardManualUpdates);
        _bridge.Attach();
        _bridge.SetSurfaceVisible(_webViewVisible);
        // Queued, not inline: the requesting RPC must finish and reply before
        // ExitApp disposes the bridge it is still running on.
        _bridge.ExitRequested += RequestExitFromBridge;
        _bridge.MinimizeToTrayRequested += () =>
        {
            long request = _explicitOpenRevision;
            // Do not dispose the controller from inside its own RPC callback. The
            // queued request also loses authority to a later open or replacement.
            Dispatcher.BeginInvoke(() =>
            {
                if (request == _explicitOpenRevision && IsCurrentDashboard(control, epoch) &&
                    _webViewLifecycleBinding.IsCurrent(core))
                    HideToTray();
            });
        };
        _bridge.GamingModeRequested += SetGamingModeFromBridgeAsync;
        _bridge.GamingModeStateRequested += GetGamingModeState;
        _bridge.FreshStateRequested += PublishFreshAdaptiveStateAfterResume;

        if (firstBoot) WireAppDashboardEventsOnce();

        _webViewLifecycleBinding.Attach(core);
#if VOLTMANAGER_VALIDATION_HOOKS
        _restoreTrial?.Invoke("wired", control, core);
#endif
        AttachStartupProbe(core);

        if (!_webViewLifecycleBinding.IsCurrent(core) ||
            !await _navigationReady.WaitAsync(core, () => _app.PrepareWebViewCacheAsync(control), epoch) ||
            !IsCurrentDashboard(control, epoch) || !_webViewLifecycleBinding.IsCurrent(core)) return false;
        NavigateToAppDocument(core);
        return _webViewLifecycleBinding.IsCurrent(core);
    }

    // These are window-lifetime subscriptions. Keep them out of the controller
    // initializer so their targets can never capture its control, bridge or token.
    private void WireAppDashboardEventsOnce()
    {
        _app.Monitor.MetricsUpdated += OnMetricsUpdated;
        _app.ActivePlanChanged += p => _bridge?.PushEvent(BridgeEventNames.ActivePlanChanged, new { plan = p?.PlanId, guid = p?.Guid, name = p?.Name });
        _app.Settings.SettingsChanged += s => _bridge?.PushEvent(BridgeEventNames.AutomationStateChanged, new { masterEnabled = s.MasterAutomationEnabled, @override = s.Override });
        _app.CpuAutomationStateChanged += s => { if (_webViewVisible) _bridge?.PushEvent(BridgeEventNames.CpuAutomationStateChanged, s); };
        _app.ManualOverrideChanged += o =>
        {
            _bridge?.PushEvent(BridgeEventNames.ManualOverrideChanged, new { @override = o });
            if (!IsPerformanceOverride(o, DateTime.UtcNow))
                _gamingReminder.Stop();
            PushGamingModeState();
        };
        _app.Awake.StateChanged += s => _bridge?.PushEvent(BridgeEventNames.KeepAwakeChanged, s);
        _app.PowerSourcePlans.StateChanged += s => _bridge?.PushEvent(BridgeEventNames.PowerSourcePlanChanged, s);
        _app.IdlePowerGuard.StateChanged += s => { if (_webViewVisible) _bridge?.PushEvent(BridgeEventNames.IdlePowerGuardChanged, s); };
        _app.Widgets.StateChanged += s => _bridge?.PushEvent(BridgeEventNames.WidgetsStateChanged, s);
        _app.ScheduledPowerActions.StateChanged += state =>
        {
            _bridge?.PushEvent(BridgeEventNames.ScheduledPowerActionChanged, state);
            Dispatcher.BeginInvoke(() => RefreshScheduledPowerTrayState(state));
        };
        _hostEventsWired = true;
    }

    private void AttachWebViewLifecycle(CoreWebView2 core)
    {
        core.ProcessFailed += OnWebViewProcessFailed;
        core.NavigationCompleted += OnWebViewNavigationCompleted;
        core.NavigationStarting += OnWebViewNavigationStarting;
        core.NewWindowRequested += OnWebViewNewWindowRequested;
        AttachDashboardRoute(core);
        AttachAdaptiveNavigationCore(core);
    }

    private void DetachWebViewLifecycle(CoreWebView2 core)
    {
        DetachDashboardRoute(core);
        core.ProcessFailed -= OnWebViewProcessFailed;
        core.NavigationCompleted -= OnWebViewNavigationCompleted;
        core.NavigationStarting -= OnWebViewNavigationStarting;
        core.NewWindowRequested -= OnWebViewNewWindowRequested;
    }

    private void OnWebViewNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!_webViewLifecycleBinding.IsCurrent(sender)) { e.Cancel = true; return; }
        if (WebViewNavigationPolicy.IsAllowedTopLevelUri(e.Uri))
        {
            if (e.Cancel) return; // A gated theme bootstrap will replay with its own navigation ID.
            _trayOpen?.ResetDocument();
            bool dashboard = DashboardRouteSession.IsDashboardDocument(e.Uri);
            _dashboardMount.Reset(e.NavigationId, dashboard);
            if (dashboard) _dashboardNavigationGuard.BeginAppNavigation();
            // Its visibility baseline belongs to this document, not to the later idle replay.
            _adaptiveNavigationStart = (e.NavigationId, _adaptiveSurfaceEpoch);
            return;
        }
        e.Cancel = true;
        if (WebViewNavigationPolicy.IsExternalHttpUri(e.Uri))
            WebViewNavigationPolicy.OpenExternal(e.Uri);
    }

    private void OnWebViewNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Never let a popup replace the app document; only external links leave the app.
        e.Handled = true;
        if (!_webViewLifecycleBinding.IsCurrent(sender)) return;
        if (WebViewNavigationPolicy.IsExternalHttpUri(e.Uri))
            WebViewNavigationPolicy.OpenExternal(e.Uri);
    }

    private void OnWebViewNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (sender is not CoreWebView2 core || !_webViewLifecycleBinding.IsCurrent(sender)) return;
        bool failure = _dashboardNavigationGuard.IsFailure(args.NavigationId, args.IsSuccess,
            args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled);
        if (!_dashboardMount.IsCurrentNavigation(args.NavigationId)) return; // Superseded completion on the same core.
        if (!args.IsSuccess)
        {
            if (!failure) return;
            Logger.Warn($"Dashboard navigation failed: {args.WebErrorStatus}, HTTP {args.HttpStatusCode}, id {args.NavigationId}");
            _dashboardNavigationGuard.EndAppNavigation();
            ShowDashboardErrorState();
            return;
        }

        _webViewTray.NotifyNavigationSucceeded();
        NotifyUpdateNavigationCompleted(core, args);
        string src = core.Source ?? "";
        if (!src.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
        {
            _dashboardNavigationGuard.EndAppNavigation();
            if (IsDashboardRouterMounted && !_dashboardLoadFailed && _trayOpen == null) HideDashboardStatusState();
            else if (_trayOpen == null && !_dashboardLoadFailed && DashboardRouteSession.IsDashboardDocument(src) &&
                _controllerLifetime is { IsCancellationRequested: false } lifetime)
                _ = _dashboardMount.OnNavigationSucceededAsync(args.NavigationId, lifetime.Token, OnDashboardMountTimedOut);
            if (_navStopwatch.IsRunning)
            {
                Logger.Info($"NavigationCompleted in {_navStopwatch.ElapsedMilliseconds}ms (source={src})");
                _navStopwatch.Reset();
            }
            StartupValidationProbe.Mark("navigation_completed");
            _ = StartStartupProbeAsync(core);
            LoadUpdateSuspensionUi(core);
            _initialDashboardNavigation.TrySetResult();
        }

        if (_startupToastDone) return;
        _startupToastDone = true;
        if (_justUpdated)
            _ = PushUpdatedToastAsync(core);
    }

    private void NavigateToAppDocument(CoreWebView2 core)
    {
        if (!_webViewLifecycleBinding.IsCurrent(core) || !_navigationReady.CanNavigate(core)) return;
        _dashboardMount.Reset(); // Revoke the old document before even a queued Retry navigation can start.
        _dashboardNavigationGuard.BeginAppNavigation();
        StartupValidationProbe.Mark("navigation_started");
        _navStopwatch.Restart();
        core.Navigate(GetDashboardDocumentUri());
    }

    // The local router emits this only after real controls (including a restored route)
    // have mounted. A navigation success or a bare controller is not a painted dashboard.
    partial void OnDashboardRouterMounted(CoreWebView2 core)
    {
        if (!_webViewLifecycleBinding.IsCurrent(core) || _dashboardLoadFailed ||
            _controllerLifetime is not { IsCancellationRequested: false }) return;
        _dashboardMount.Mounted(); // A soft-occluded but mounted document is healthy too.
        if (!_webViewVisible || !HasVisibleResourceSurface || WebView is not { } control) return;
        control.Visibility = Visibility.Visible;
        // A visible child is necessary for the new native surface, not a confirmation of paint.
        if (_trayOpen != null) { DashboardTrayWait.Visibility = Visibility.Collapsed; return; }
        if (_dashboardLoadFailed || !_webViewLifecycleBinding.IsCurrent(core)) return;
        HideDashboardStatusState();
        PresentDashboardLauncherChangesIfReady();
    }

    private void PresentDashboardLauncherChangesIfReady()
    {
        if (!_dashboardLoadFailed && IsDashboardRouterMounted && _dashboardMount.CanReceiveCheckpoints && HasVisibleResourceSurface)
            _bridge?.PresentDashboardLauncherChanges();
    }

    private void OnDashboardMountTimedOut()
    {
        if (_exiting || _runtimeStopped != 0 || _dashboardLoadFailed || IsDashboardRouterMounted ||
            !_webViewTray.TryGetActiveEpoch(out _) || _controllerLifetime is not { IsCancellationRequested: false }) return;
#if VOLTMANAGER_VALIDATION_HOOKS
        _restoreTrial?.Invoke("timeout", null, null);
#endif
        Logger.Warn("Dashboard HTML loaded but its router did not mount; waiting for manual retry.");
        ShowDashboardErrorState();
        // The failed document may still post a late mount. Drop it rather than reuse it for Retry.
        ReleaseDashboardControl();
    }

    private static void LoadUpdateSuspensionUi(CoreWebView2 core)
    {
        _ = core.ExecuteScriptAsync(
            "(()=>{if(document.querySelector('script[data-update-suspension]'))return;" +
            "const s=document.createElement('script');s.dataset.updateSuspension='true';" +
            "s.src='js/update-suspension.js?v=suspend2';document.head.appendChild(s);})();");
    }

    private void OnWebViewProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (_runtimeStopped != 0 || !_webViewLifecycleBinding.IsCurrent(sender)) return;
#if VOLTMANAGER_VALIDATION_HOOKS
        _restoreTrial?.Invoke("app-error", null, null);
#endif
        Logger.Warn($"WebView2 process failed: {e.ProcessFailedKind} (reason: {e.Reason})");
        WebViewProcessFailureAction action = WebViewProcessFailureClassifier.Classify(e.ProcessFailedKind, e.Reason);
        if (_webViewTray.IsParked && action != WebViewProcessFailureAction.LogOnly)
        {
            // An unresponsive notification during best-effort sleep is not proof of death.
            if (action == WebViewProcessFailureAction.ReloadRendererOnce) return;
            if (action == WebViewProcessFailureAction.RecoverBrowser) _failedDashboardEnvironment = _webViewEnvironment;
            RetireDashboardCore(); // Invalidate immediately; don't dispose inside the native callback.
            Dispatcher.BeginInvoke(() => _webViewTray.DiscardParkedDashboard(sender!));
            return; // A deliberate open, not a hidden process event, may build a replacement.
        }
        switch (action)
        {
            case WebViewProcessFailureAction.RecoverBrowser:
                // Also revoke a replacement that exits while the shared recovery is still pending.
                _failedDashboardEnvironment = _webViewEnvironment;
                RetireDashboardCore();
                _ = _webViewTray.HandleProcessFailureAsync(WebViewFailureKind.BrowserProcessExited);
                break;
            case WebViewProcessFailureAction.ReloadRenderer:
                _ = _webViewTray.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
                break;
            case WebViewProcessFailureAction.ReloadRendererOnce:
                _ = _webViewTray.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
                break;
            case WebViewProcessFailureAction.LogOnly:
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.GpuProcessExited)
                {
                    FailureWindowObservation observation = _gpuFailureWindow.Record();
                    if (observation.ThresholdReachedNow)
                    {
                        WebViewSoftwareRendererFallback.Request();
                        Logger.Error(
                            $"WebView2 GPU process exited {observation.Count} times within 10 minutes; " +
                            "SwiftShader fallback will be used on the next browser environment creation.");
                    }
                }
                break;
        }
    }

    private void RetireDashboardCore()
    {
        _trayOpen?.ResetDocument();
        _dashboardMount.Reset();
        ++_dashboardRevision;
        var lifetime = _controllerLifetime;
        _controllerLifetime = null;
        _webViewReady = false;
        _dashboardNavigationGuard = new();
        _navStopwatch.Reset();
        _navigationReady.Reset();
        _webViewLifecycleBinding.Detach();
        DetachAdaptiveNavigationCore();
        DetachThemeBootstrapCore();
        DetachStartupProbe();
        _updateReadyCheckCore = null;
        _lastMemoryUsageTargetLevel = null;
        var retiredBridge = _bridge;
        _bridge = null;
        try { retiredBridge?.Dispose(); }
        finally
        {
            lifetime?.Cancel();
            lifetime?.Dispose();
        }
    }

    private void ReleaseDashboardControl()
    {
        WebView2? retired = WebView;
        WebView = null; // No event/continuation may claim this control from now on.
        _webViewEnvironment = null;
        _webViewInitialization = new(); // A retired native Ensure need never complete.
        try { RetireDashboardCore(); }
        finally
        {
            if (retired != null)
            {
                try
                {
                    retired.CoreWebView2InitializationCompleted -= OnThemeBootstrapCoreInitialized;
                    RootGrid.Children.Remove(retired);
                }
                finally
                {
                    try
                    {
                        retired.Dispose();
#if VOLTMANAGER_VALIDATION_HOOKS
                        _restoreTrial?.Invoke("disposed", retired, null);
#endif
                    }
                    catch (Exception ex) { Logger.Warn("Dashboard controller disposal failed: " + ex.Message); }
                }
            }
        }
    }

    private async Task RecoverWebViewBrowserAsync(CancellationToken epoch)
    {
        // Leave the ProcessFailed COM callback before closing its controller. If the
        // user parks the dashboard first, no replacement or environment is requested.
        await System.Windows.Threading.Dispatcher.Yield();
        epoch.ThrowIfCancellationRequested();
        ReleaseDashboardControl();
        await EnsureWebViewAsync(epoch);
        epoch.ThrowIfCancellationRequested();
        if (!_webViewReady)
            throw new InvalidOperationException("Replacement dashboard browser exited before navigation.");
        if (WebView is { } replacement)
            replacement.Visibility = _webViewVisible && IsDashboardRouterMounted && !_dashboardLoadFailed ? Visibility.Visible : Visibility.Hidden;
    }

    internal void ApplyWebViewMemoryUsageTarget(bool lowMemory)
    {
        if (_exiting) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(() => ApplyWebViewMemoryUsageTarget(lowMemory));
            return;
        }

        CoreWebView2MemoryUsageTargetLevel target = lowMemory
            ? CoreWebView2MemoryUsageTargetLevel.Low
            : CoreWebView2MemoryUsageTargetLevel.Normal;
        if (_lastMemoryUsageTargetLevel == target) return;

        try
        {
            CoreWebView2? core = _webViewLifecycleBinding.Current;
            if (core == null) return;
            core.MemoryUsageTargetLevel = target;
            _lastMemoryUsageTargetLevel = target;
        }
        catch (Exception ex) { Logger.Warn("Could not update WebView2 memory target level: " + ex.Message); }
    }

    private void UpdateWebViewVisibility()
    {
        bool visible = HasVisibleResourceSurface;
        if (_trayOpen is { } open && OwnsTrayOpen(open))
        {
            if (visible) ArmTrayDeadlines(open);
            else open.PauseDeadlines();
        }
        _webViewTray.SetVisible(visible);
#if VOLTMANAGER_VALIDATION_HOOKS
        ValidationLayoutSurfaceChanged?.Invoke();
#endif
    }

    private void OnMetricsUpdated(MetricsSnapshot metrics)
    {
        if (_webViewVisible)
            _bridge?.PushEvent(BridgeEventNames.Metrics, metrics);

        if (_gamingReminder.ObserveCpu(metrics.Cpu, DateTime.UtcNow) != GamingModeReminderDecision.Prompt)
            return;

        if (Interlocked.Exchange(ref _gamingReminderPromptRunning, 1) == 1)
            return;

        _ = Dispatcher.InvokeAsync(() =>
        {
            try
            {
                ShowGamingModeReminder(metrics.Cpu);
            }
            finally
            {
                Interlocked.Exchange(ref _gamingReminderPromptRunning, 0);
            }
        });
    }

    private void ShowGamingModeReminder(double currentCpu)
    {
        if (!_gamingReminder.Active)
            return;

        var currentOverride = _app.Settings.Current.Override;
        if (!IsPerformanceOverride(currentOverride, DateTime.UtcNow))
        {
            _gamingReminder.Stop();
            return;
        }

        var result = MessageBox.Show(
            _app.Loc.T("Dialog_GamingReminder", currentCpu),
            _app.Loc.T("Dialog_GamingTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
            return;

        _gamingReminder.Stop();
        _ = Task.Run(_app.SetAutomaticMode);
    }

    private static bool IsPerformanceOverride(ManualOverride? manualOverride, DateTime nowUtc)
        => manualOverride?.IsActive(nowUtc) == true &&
           string.Equals(manualOverride.Plan, "performance", StringComparison.OrdinalIgnoreCase);

    private bool IsGamingModeActive()
        => _gamingReminder.Active && IsPerformanceOverride(_app.Settings.Current.Override, DateTime.UtcNow);

    internal object GetGamingModeState()
    {
        bool active = IsGamingModeActive();
        return new { active, plan = active ? "performance" : null, @override = _app.Settings.Current.Override };
    }

    private void PushGamingModeState()
    {
        object state = GetGamingModeState();
        _bridge?.PushEvent(BridgeEventNames.GamingModeChanged, state);
        _app.NotifyGamingModeStateChanged(state);
    }

    internal async Task<object?> SetGamingModeFromBridgeAsync(bool enabled)
    {
        bool success = enabled
            ? await EnableGamingModeAsync()
            : await DisableGamingModeAsync();

        return new { success, state = GetGamingModeState() };
    }

    private async Task<bool> EnableGamingModeAsync()
    {
        _gamingReminder.Start(DateTime.UtcNow);

        try
        {
            bool applied = await Task.Run(() => _app.SetManualOverride(
                PlanId.Performance,
                null,
                "gamingManual",
                "gaming_manual"));
            if (applied)
            {
                PushGamingModeState();
                return true;
            }
        }
        catch
        {
            // Fall through to the same recovery path used when powercfg returns failure.
        }

        _gamingReminder.Stop();
        PushGamingModeState();
        return false;
    }

    private async Task<bool> DisableGamingModeAsync()
    {
        _gamingReminder.Stop();
        try
        {
            await Task.Run(_app.SetAutomaticMode);
            PushGamingModeState();
            return true;
        }
        catch
        {
            PushGamingModeState();
            return false;
        }
    }

    private void ApplyHostTheme()
    {
        var color = _app.Theme.CurrentPalette.Background;
        Background = new Media.SolidColorBrush(color);
        if (WebView is { } control)
            control.DefaultBackgroundColor = Drawing.Color.FromArgb(color.R, color.G, color.B);
    }

    private async Task PushUpdatedToastAsync(CoreWebView2 core)
    {
        if (!_webViewTray.TryGetActiveEpoch(out var epoch)) return;
        try { await Task.Delay(TimeSpan.FromSeconds(2), epoch); }
        catch (OperationCanceledException) { return; }
        if (!_webViewLifecycleBinding.IsCurrent(core)) return;
        string ver = _app.Updates.CurrentVersion;
        _bridge?.PushEvent(BridgeEventNames.AppUpdated, new { version = ver });
    }

    private void InitializeAutoUpdateLifecycle()
    {
        if (_app.Settings.Current.AutoUpdates.IntervalMinutes != UpdateSchedulePolicy.AutomaticCheckIntervalMinutes)
            _app.Settings.Update(state =>
                state.AutoUpdates.IntervalMinutes = UpdateSchedulePolicy.AutomaticCheckIntervalMinutes);

        _app.UpdateCoordinator.Start();
        _ = _app.UpdateCoordinator.CheckNowAsync(automatic: true);
    }

    private void OnCoordinatorUpdateAvailable(UpdateInfo info)
        => _ = Dispatcher.InvokeAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(info.DownloadUrl)) return;
            if (_app.Settings.Current.AutoUpdates is { Enabled: true, SilentInstallEnabled: true })
                await PrepareUpdateInstallAsync(info.DownloadUrl);
            else if (IsAppInForeground() && _bridge != null)
                _bridge.PushEvent(BridgeEventNames.UpdateAvailable, info);
            else
                await ShowBackgroundUpdatePromptAsync(info);
        });

    private void OnCoordinatorInstallRequested(VerifiedUpdateDownload download)
        => _ = Dispatcher.InvokeAsync(async () => await LaunchDownloadedInstallerAsync(download));

    private void OnHeavyAppActivityChangedForUpdates(HeavyAppDetectionState state)
    {
        _ = Dispatcher.InvokeAsync(async () =>
            await ResumeDeferredUpdateWorkAsync(state.Active));
    }

    private void ResumeDeferredUpdateWorkAfterProtectedSession(VoltManager.Performance.ResourcePressureState state)
    {
        _ = Dispatcher.InvokeAsync(async () =>
            await ResumeDeferredUpdateWorkAsync(state.ProtectedWorkloadActive));
    }

    private async Task ResumeDeferredUpdateWorkAsync(bool active)
    {
        try
        {
            await _app.UpdateCoordinator.NotifyProtectedWorkloadChangedAsync(active);
        }
        catch (Exception ex)
        {
            ShowUpdateDownloadError(ex);
        }
    }

    internal void StopRuntime()
    {
        if (Interlocked.Exchange(ref _runtimeStopped, 1) != 0) return;
        StopDashboardManualUpdates();
        EndTrayPresentation();
        _webViewTray.Dispose();
        _webViewLifecycleBinding.Dispose();
        _app.HeavyApps.ActivityChanged -= OnHeavyAppActivityChangedForUpdates;
        _app.UpdateCoordinator.UpdateAvailable -= OnCoordinatorUpdateAvailable;
        _app.UpdateCoordinator.InstallRequested -= OnCoordinatorInstallRequested;
        _app.UpdateCoordinator.Stop();
        _hotkeySource?.RemoveHook(GlobalHotkeyWndProc);
        _globalHotkeys.Dispose();
    }

    private bool IsAppInForeground()
        => IsVisible && WindowState != WindowState.Minimized && IsActive;

    private async Task ShowBackgroundUpdatePromptAsync(UpdateInfo info)
    {
        if (_updatePromptOpen) return;
        _updatePromptOpen = true;
        try
        {
            var prompt = new UpdatePromptWindow(info, _app.Loc);
            if (IsVisible) prompt.Owner = this;
            prompt.Icon = Icon;
            prompt.ShowDialog();

            switch (prompt.Action)
            {
                case UpdatePromptAction.Install:
                    await PrepareUpdateInstallAsync(info.DownloadUrl!);
                    break;
                case UpdatePromptAction.Snooze:
                    SnoozeUpdate(prompt.SnoozeMinutes);
                    break;
                case UpdatePromptAction.Skip:
                    SkipUpdateVersion(info.LatestVersion);
                    break;
            }
        }
        finally
        {
            _updatePromptOpen = false;
        }
    }

    private async Task PrepareUpdateInstallAsync(string url)
    {
        try
        {
            await _app.UpdateCoordinator.PrepareInstallAsync(
                url,
                (downloadUrl, cancellationToken) => _app.Updates.DownloadUpdateAsync(downloadUrl, cancellationToken));
        }
        catch (Exception ex)
        {
            ShowUpdateDownloadError(ex);
        }
    }

    private async Task LaunchDownloadedInstallerAsync(VerifiedUpdateDownload download)
    {
        try
        {
            await _app.UpdateInstallerLauncher.LaunchOrLegacyAsync(
                download,
                $"/update --pid {Environment.ProcessId} --lang {_app.Loc.CurrentLanguage}",
                BridgeHandlerFactory.GetUpdatePalette(_app));
            _exiting = true;
            _app.ExitApp();
        }
        catch (Exception ex)
        {
            ShowUpdateDownloadError(ex);
        }
    }

    private void ShowUpdateDownloadError(Exception ex)
    {
        Logger.Error("Update download/install failed", ex);
        MessageBox.Show(_app.Loc.T("Dialog_UpdateDownloadFailed", ex.Message),
            _app.Loc.T("Dialog_VoltManagerTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void SnoozeUpdate(int minutes)
        => _app.UpdateCoordinator.Snooze(minutes);

    private void SkipUpdateVersion(string? version)
        => _app.UpdateCoordinator.SkipVersion(version);

    private void OnClosingToTray(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        if (_app.Settings.Current.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
        }
        else
        {
            _exiting = true;
            _app.ExitApp();
        }
    }

    private void HideToTray()
    {
        ++_explicitOpenRevision;
        ++_hardCloseRevision;
        _initialLaunchAllowed = false;
        _webViewTray.HideToTray(beforeHardHide: () =>
        {
            // Only interrupted/failed opens release the document and roll back their route.
            _dashboardRoute.Park(_routeBeforeTrayOpen);
            _trayRetryTarget = null;
            EndTrayPresentation();
            _dashboardLoadFailed = false;
            HideDashboardStatusState();
        });
    }

    public void ShowFromTray()
        => _ = ShowFromTrayWithFeedbackAsync();

    private async Task ShowFromTrayWithFeedbackAsync(bool activateWindow = true)
    {
#if VOLTMANAGER_VALIDATION_HOOKS
        bool mapped = _restoreMapped;
        _restoreMapped = false; // Consume provenance before Show() or any synchronous reentry.
#endif
        if (_exiting || _runtimeStopped != 0) return;
        if (activateWindow)
        {
            ++_explicitOpenRevision;
            if (_webViewTray.IsParked)
            {
                if (_webViewTray.TryShowParkedDashboard())
                {
                    if (_webViewLifecycleBinding.Current is { } core) SendSchedulerIntent(core);
                    return; // No cold request, route change or loading panel for a resident document.
                }
                await OpenDashboardFromHardTrayAsync(_dashboardRoute.RequestedRoute);
                return;
            }
            if (_webViewTray.PresentingResident) return; // A reentrant click joins the in-progress show.
            if (_trayOpen != null)
            {
                // Duplicate tray/shortcut requests join the same request; a deliberate click
                // can restore an intentionally minimized owner, never an unsolicited ready/timeout.
                if (IsVisible && WindowState == WindowState.Minimized && !_dashboardLoadFailed)
                    await _webViewTray.ShowFromTrayAsync();
                return;
            }
            if (_trayRetryTarget != null)
            {
                if (!IsVisible || WindowState == WindowState.Minimized) ShowWindowShell();
                else if (!IsActive) Activate();
                return; // Retry, not repeated opens, authorizes the next controller.
            }
            if (!IsVisible && !_webViewTray.TryGetActiveEpoch(out _))
            {
#if VOLTMANAGER_VALIDATION_HOOKS
                if (ValidationSelectLegacyRestore(mapped))
                {
                    await _webViewTray.ShowFromTrayAsync(); // Existing coordinator with no hard request. No fallback or second show.
                    return;
                }
#endif
                await OpenDashboardFromHardTrayAsync(_dashboardRoute.RequestedRoute);
                return;
            }
            if (IsVisible && WindowState != WindowState.Minimized && _webViewTray.TryGetActiveEpoch(out _))
            {
                if (!IsActive) Activate();
                return;
            }
        }
        Task restore = _webViewTray.ShowFromTrayAsync(activateWindow);
        if (!_webViewTray.TryGetActiveEpoch(out var epoch)) return;
        long revision = _dashboardRevision;
        long visibility = _webViewTray.VisibilityRevision, intent = _explicitOpenRevision;
        bool Current() => revision == _dashboardRevision && visibility == _webViewTray.VisibilityRevision &&
                          intent == _explicitOpenRevision && _webViewTray.CanPresent(epoch);
        // A slow warm resume may need feedback too, but a delayed continuation
        // must never present or hide anything belonging to a later generation.
        try
        {
            if (!Current()) return;
            if (!_dashboardLoadFailed && (!_webViewReady || !IsDashboardRouterMounted))
                ShowDashboardLoadingState();
            else if (!restore.IsCompleted)
            {
                Task first = await Task.WhenAny(restore, Task.Delay(SlowRestoreFeedbackDelay, epoch));
                if (first != restore && !restore.IsCompleted && Current() && !_dashboardLoadFailed)
                    ShowDashboardLoadingState();
            }
            await restore;
            if (Current() && IsDashboardRouterMounted && !_dashboardNavigationGuard.IsAppNavigationPending && !_dashboardLoadFailed)
                HideDashboardStatusState();
        }
        catch (Exception) when (!Current()) { }
        catch (Exception ex)
        {
            Logger.Error("Dashboard restore failed", ex);
            ShowDashboardErrorState();
        }
    }

    private void ShowWindowShell()
    {
        if (_exiting || _runtimeStopped != 0) return;
        long beforeShow = _hardCloseRevision;
        var open = _trayOpen;
        bool Current() => !_exiting && _runtimeStopped == 0 && beforeShow == _hardCloseRevision &&
            (open == null || OwnsTrayOpen(open) && !_dashboardLoadFailed);
        WindowState targetState = MainWindowStatePolicy.GetRestoreFromTrayState(
            _hasShownWindow,
            !_hasShownWindow && _app.Settings.Current.StartMaximized,
            _lastVisibleWindowState);
        _hasShownWindow = true;
        _lastVisibleWindowState = targetState;
        WindowState = targetState;
        if (!Current()) return;
        ShowInTaskbar = true;
        if (!Current()) return;
        Show();
        if (Current() && IsVisible && WindowState != WindowState.Minimized && !IsActive) Activate();
    }

    private void ShowDashboardLoadingState()
    {
        if (_trayOpen != null) return; // The owner-first open already has bounded slow/error feedback.
        _dashboardLoadFailed = false;
        DashboardStatusMessage.Text = "Caricamento dell'interfaccia…";
        DashboardLoadingIndicator.Visibility = Visibility.Visible;
        DashboardRetryButton.Visibility = Visibility.Collapsed;
        DashboardStatusPanel.Visibility = Visibility.Visible;
    }

    private void ShowDashboardErrorState()
    {
#if VOLTMANAGER_VALIDATION_HOOKS
        _restoreTrial?.Invoke("app-error", null, null);
#endif
        if (_trayOpen is { } open)
        {
            // NavigationCompleted and ProcessFailed are COM callbacks. Reject messages immediately;
            // abort/dispose the controller on the dispatcher only if this request still owns it.
            _dashboardMount.Reset();
            _dashboardLoadFailed = true;
            Dispatcher.BeginInvoke(() => FailTrayOpen(open));
            return;
        }
        _dashboardMount.Reset();
        _dashboardLoadFailed = true;
        if (WebView is { } control) control.Visibility = Visibility.Hidden;
        DashboardStatusMessage.Text = _app.Loc.T("Dashboard_OpenFailed");
        DashboardRetryButton.Content = _app.Loc.T("Dashboard_Retry");
        DashboardLoadingIndicator.Visibility = Visibility.Collapsed;
        DashboardRetryButton.Visibility = Visibility.Visible;
        DashboardStatusPanel.Visibility = Visibility.Visible;
    }

    private void HideDashboardStatusState()
    {
        DashboardStatusPanel.Visibility = Visibility.Collapsed;
        DashboardRetryButton.Visibility = Visibility.Collapsed;
    }

    private async void DashboardRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_trayRetryTarget is { } target)
        {
            await OpenDashboardFromHardTrayAsync(target, fromRetry: true);
            return;
        }
        if (!_webViewTray.TryGetActiveEpoch(out var epoch) || !_webViewTray.CanPresent(epoch)) return;
        ShowDashboardLoadingState();
        try
        {
            if (_webViewReady && _webViewLifecycleBinding.Current is { } core)
            {
                NavigateToAppDocument(core);
                return;
            }

            await ShowFromTrayWithFeedbackAsync(activateWindow: false);
        }
        catch (Exception ex)
        {
            if (!_webViewTray.CanPresent(epoch)) return;
            Logger.Error("Dashboard retry failed", ex);
            ShowDashboardErrorState();
        }
    }

    /// <summary>Applies localized strings to tray menu items with x:Name in XAML.</summary>
    private void LocalizeTrayMenu()
    {
        var loc = _app.Loc;
        RefreshTrayTooltip();
        TrayOpenItem.Header = loc.T("Tray_Open");
        TrayPowerPlanCategoryItem.Header = loc.T("Tray_PowerPlanCategory");
        TrayGamingPlanItem.Header = loc.T("Tray_GamingPlan");
        TrayChangePlanItem.Header = loc.T("Tray_ChangePlan");
        TrayPlanSaverItem.Header = loc.T("Tray_PlanSaver");
        TrayPlanBalancedItem.Header = loc.T("Tray_PlanBalanced");
        TrayPlanPerfItem.Header = loc.T("Tray_PlanPerformance");
        TrayPlanSaver1h.Header = loc.T("Tray_Duration1h");
        TrayPlanSaver10h.Header = loc.T("Tray_Duration10h");
        TrayPlanSaver12h.Header = loc.T("Tray_Duration12h");
        TrayPlanSaverForever.Header = loc.T("Tray_DurationForever");
        TrayBalanced1h.Header = loc.T("Tray_Duration1h");
        TrayBalanced10h.Header = loc.T("Tray_Duration10h");
        TrayBalanced12h.Header = loc.T("Tray_Duration12h");
        TrayBalancedForever.Header = loc.T("Tray_DurationForever");
        TrayPerf1h.Header = loc.T("Tray_Duration1h");
        TrayPerf10h.Header = loc.T("Tray_Duration10h");
        TrayPerf12h.Header = loc.T("Tray_Duration12h");
        TrayPerfForever.Header = loc.T("Tray_DurationForever");
        TrayAutomationItem.Header = loc.T("Tray_Automation");
        TrayClearOverrideItem.Header = loc.T("Tray_ClearOverride");
        TrayPcControlsCategoryItem.Header = loc.T("Tray_PcControlsCategory");
        TrayKeepAwakeItem.Header = loc.T("Tray_KeepAwake");
        TraySchedulePowerItem.Header = loc.T("Tray_Schedule");
        TraySchedule30mItem.Header = loc.T("Tray_30min");
        TraySchedule45mItem.Header = loc.T("Tray_45min");
        TraySchedule1hItem.Header = loc.T("Tray_1hour");
        TraySchedule2hItem.Header = loc.T("Tray_2hours");
        TraySchedule4hItem.Header = loc.T("Tray_4hours");
        TraySchedule30mShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule45mShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule1hShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule2hShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule4hShutdownItem.Header = loc.T("Tray_ScheduleShutdown");
        TraySchedule30mSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TraySchedule45mSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TraySchedule1hSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TraySchedule2hSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TraySchedule4hSleepItem.Header = loc.T("Tray_ScheduleSleep");
        TrayScheduleCustomItem.Header = loc.T("Tray_ScheduleCustom");
        TrayCancelScheduledItem.Header = loc.T("Tray_CancelScheduled");
        TrayExitItem.Header = loc.T("Tray_Exit");
        RefreshScheduledPowerTrayState(_app.ScheduledPowerActions.GetState());
    }

    private void TrayIcon_LeftClick(object sender, RoutedEventArgs e)
    {
#if VOLTMANAGER_VALIDATION_HOOKS
        if (_restoreTrial is { } trace && ReferenceEquals(sender, TrayIcon) && e.RoutedEvent == H.NotifyIcon.TaskbarIcon.TrayLeftMouseUpEvent)
        {
            trace("mapped", null, null);
            _restoreMapped = true;
        }
#endif
        ShowFromTray();
    }
    private void TrayOpen_Click(object sender, RoutedEventArgs e) => ShowFromTray();

    private string PlanDisplayName(Models.PowerPlan? plan) => plan?.PlanId switch
    {
        PlanId.PowerSaver => _app.Loc.T("Plan_Saver"),
        PlanId.Balanced => _app.Loc.T("Plan_Balanced"),
        PlanId.Performance => _app.Loc.T("Plan_Performance"),
        _ => string.IsNullOrEmpty(plan?.Name) ? _app.Loc.T("Plan_Unknown") : plan.Name,
    };

    private void TrayMenu_Opened(object sender, RoutedEventArgs e)
    {
        TrayActivePlanItem.Header = _app.Loc.T("Tray_ActivePlan", PlanDisplayName(_app.ActivePlan));
        TrayGamingPlanItem.IsChecked = IsGamingModeActive();
        TrayKeepAwakeItem.IsChecked = _app.Awake.GetState().Enabled;
        TrayAutomationItem.IsChecked = _app.Settings.Current.MasterAutomationEnabled;
        TrayClearOverrideItem.Visibility = _app.Settings.Current.Override != null
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshScheduledPowerTrayState(_app.ScheduledPowerActions.GetState());
    }

    private async void TrayGamingPlan_Click(object sender, RoutedEventArgs e)
    {
        bool enable = TrayGamingPlanItem.IsChecked;
        bool applied = enable
            ? await EnableGamingModeAsync()
            : await DisableGamingModeAsync();

        TrayGamingPlanItem.IsChecked = IsGamingModeActive();
        if (applied || !enable) return;

        MessageBox.Show(
            _app.Loc.T("Dialog_GamingActivationFailed"),
            _app.Loc.T("Dialog_GamingModeTitle"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void TrayPlanDuration_Click(object sender, RoutedEventArgs e)
    {
        _gamingReminder.Stop();
        if (sender is not System.Windows.Controls.MenuItem { Tag: string tag } item) return;
        var parts = tag.Split('|');
        if (parts.Length != 2 || !int.TryParse(parts[1], out int hours)) return;

        PlanId plan = parts[0] switch
        {
            "powerSaver" => PlanId.PowerSaver,
            "performance" => PlanId.Performance,
            _ => PlanId.Balanced,
        };
        TimeSpan? duration = hours == 0 ? null : TimeSpan.FromHours(hours);
        // SetManualOverride shells out to powercfg; keep it off the UI thread.
        _ = RunTrayActionAsync(
            "set manual power-plan override",
            () => Task.Run(() => _app.SetManualOverride(plan, duration)),
            item,
            item.IsChecked);
    }

    private void TrayKeepAwake_Click(object sender, RoutedEventArgs e)
    {
        bool enable = TrayKeepAwakeItem.IsChecked;
        _ = RunTrayActionAsync(
            "set keep-awake state",
            () => Task.Run(() => _app.SetKeepAwake(enable)),
            TrayKeepAwakeItem,
            !enable);
    }

    private void TrayClearOverride_Click(object sender, RoutedEventArgs e)
    {
        _gamingReminder.Stop();
        _ = RunTrayActionAsync("clear manual power-plan override", () => Task.Run(_app.ClearManualOverride));
    }

    private async Task RunTrayActionAsync(
        string operation,
        Func<Task> action,
        System.Windows.Controls.MenuItem? checkItem = null,
        bool? restoreChecked = null)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Logger.Error("Tray action failed: " + operation, ex);
            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (checkItem != null && restoreChecked.HasValue)
                        checkItem.IsChecked = restoreChecked.Value;

                    TrayIcon.ShowNotification(
                        "VoltManager",
                        _app.Loc.T("Tray_ActionFailed"),
                        H.NotifyIcon.Core.NotificationIcon.Error,
                        null,
                        false,
                        true,
                        false,
                        true,
                        null);
                });
            }
            catch (Exception notificationEx)
            {
                Logger.Warn("Tray action failure notification could not be shown: " + notificationEx.Message);
            }
        }
    }

    private void TrayAutomation_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.Update(state =>
            state.MasterAutomationEnabled = TrayAutomationItem.IsChecked);
    }

    private void TrayExit_Click(object sender, RoutedEventArgs e)
    {
        // Warn if a relative schedule is active; closing exits the process so the timer dies.
        var state = _app.ScheduledPowerActions.GetState();
        if (state.Enabled && state.Mode == ScheduledPowerMode.Relative)
        {
            var result = MessageBox.Show(
                _app.Loc.T("Dialog_ScheduleExitWarning"),
                _app.Loc.T("Dialog_VoltManagerTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes)
                return;
            _app.ScheduledPowerActions.Cancel();
        }
        _exiting = true;
        _app.ExitApp();
    }

    // -- Tray schedule menu (dynamic, built in XAML generation or code) --

    private void TraySchedulePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem { Tag: string tag })
            return;

        string[] parts = tag.Split('|');
        if (parts.Length != 2 || !int.TryParse(parts[1], out int minutes))
            return;

        if (!Enum.TryParse<ScheduledPowerActionType>(parts[0], ignoreCase: true, out var action))
            return;

        if (!ConfirmScheduleReplacement())
            return;

        _ = RunTrayActionAsync(
            "schedule power action",
            () => Task.Run(() => _app.ScheduledPowerActions.ScheduleAfter(TimeSpan.FromMinutes(minutes), action)));
    }

    private void TrayScheduleCustom_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmScheduleReplacement())
            return;

        var dialog = new SchedulePowerActionWindow(_app.Loc);
        dialog.Owner = this;
        dialog.Icon = Icon;
        if (dialog.ShowDialog() != true)
            return;

        _ = RunTrayActionAsync(
            "schedule custom power action",
            () => Task.Run(() => _app.ScheduledPowerActions.ScheduleAfter(dialog.SelectedDelay, dialog.SelectedAction)));
    }

    private void TrayCancelScheduled_Click(object sender, RoutedEventArgs e)
    {
        _ = RunTrayActionAsync("cancel scheduled power action", () => Task.Run(() => _app.ScheduledPowerActions.Cancel()));
    }

    private bool ConfirmScheduleReplacement()
    {
        var current = _app.ScheduledPowerActions.GetState();
        if (!current.Enabled)
            return true;

        return MessageBox.Show(
            _app.Loc.T("Dialog_ReplaceScheduledAction"),
            _app.Loc.T("Dialog_VoltManagerTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private void RefreshScheduledPowerTrayState(ScheduledPowerActionState state)
    {
        TrayCancelScheduledItem.Visibility = state.Enabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!state.Enabled)
        {
            TrayScheduledStateItem.Header = _app.Loc.T("Tray_NoScheduledAction");
            return;
        }

        TrayScheduledStateItem.Header = BuildScheduledActionTrayText(state);
    }

    private string BuildScheduledActionTrayText(ScheduledPowerActionState state)
    {
        string actionName = state.Action switch
        {
            ScheduledPowerActionType.Shutdown => _app.Loc.T("Schedule_Shutdown"),
            ScheduledPowerActionType.Sleep => _app.Loc.T("Schedule_Sleep"),
            ScheduledPowerActionType.Restart => _app.Loc.T("Schedule_Restart"),
            _ => state.Action.ToString(),
        };

        if (state.Mode == ScheduledPowerMode.Relative && state.RemainingSeconds > 0)
        {
            var remaining = TimeSpan.FromSeconds(state.RemainingSeconds);
            string timeText = remaining.TotalHours >= 1
                ? $"{(int)remaining.TotalHours}h {remaining.Minutes}min"
                : $"{remaining.Minutes}min";
            return $"{actionName} {_app.Loc.T("Tray_ScheduledIn")} {timeText}";
        }

        if (state.Mode == ScheduledPowerMode.Daily && state.DailyTime != null)
            return $"{actionName} {_app.Loc.T("Tray_ScheduledAt")} {state.DailyTime}";

        return actionName;
    }

    private sealed class DashboardSurface : IDashboardSurface
    {
        private readonly MainWindow _owner;

        public DashboardSurface(MainWindow owner) => _owner = owner;

        public bool OwnerVisible => _owner.HasVisibleResourceSurface;
        public bool DashboardReady => _owner._webViewReady && _owner._webViewLifecycleBinding.Current != null;
        public object? MountedDashboard => DashboardReady && !_owner._exiting && _owner._runtimeStopped == 0 &&
            _owner._controllerLifetime is { IsCancellationRequested: false } && !_owner._dashboardLoadFailed &&
            _owner._trayOpen == null && _owner._trayRetryTarget == null && _owner.IsDashboardRouterMounted &&
            _owner._dashboardMount.CanReceiveCheckpoints && !_owner._dashboardNavigationGuard.IsAppNavigationPending
                ? _owner._webViewLifecycleBinding.Current : null;
        public void ReleaseDashboard() => Run(_owner.ReleaseDashboardControl);

        public void HideWindow() => Run(() =>
        {
            _owner._lastVisibleWindowState = MainWindowStatePolicy.RememberVisibleState(
                _owner.WindowState,
                _owner._lastVisibleWindowState);
            long closeIntent = _owner._explicitOpenRevision;
            _owner.Hide();
            if (closeIntent == _owner._explicitOpenRevision && !_owner.IsVisible) _owner.ShowInTaskbar = false;
        });

        public void ShowAndActivateWindow() => Run(_owner.ShowWindowShell);

        public Task EnsureWebViewAsync(CancellationToken cancellationToken)
            => RunAsync(() => _owner.EnsureWebViewAsync(cancellationToken));

        public void SetWebViewVisible(bool visible) => Run(() =>
        {
            // The bridge does not publish to a hidden surface. Record a gap once at that
            // boundary; focus changes and initial navigation do not count as restores.
            if (_owner._webViewVisible && !visible)
            {
                ++_owner._adaptiveSurfaceEpoch;
                // Deliver the existing no-polling/no-metrics budget before closing the bridge.
                // This stops elective dashboard work even if Chromium declines suspension.
                if (_owner._webViewTray.IsParked)
                    _owner.PushAdaptiveResourceProfile(_owner._app.ResourcePressure.Current, visibleOverride: false);
            }
            _owner._webViewVisible = visible;
            if (!visible) _owner._dashboardRoute.ResetSchedulerDelivery();
            _owner._bridge?.SetSurfaceVisible(visible);
            if (_owner.WebView is { } control)
                control.Visibility = visible && _owner.IsDashboardRouterMounted && !_owner._dashboardLoadFailed
                    ? Visibility.Visible : Visibility.Hidden;
            if (visible && _owner.IsDashboardRouterMounted && !_owner._dashboardLoadFailed)
            {
                if (_owner._trayOpen == null) _owner.HideDashboardStatusState();
                else if (_owner._webViewLifecycleBinding.Current is { } core)
                {
                    _owner.DashboardTrayWait.Visibility = Visibility.Collapsed;
                    _owner.RequestTrayReveal(core);
                }
            }
        });

        public Task<bool> SuspendAsync(CancellationToken cancellationToken)
            => RunAsync(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                CoreWebView2? core = _owner._webViewLifecycleBinding.Current;
                if (core == null || _owner._webViewVisible) return false;
                _owner.ApplyWebViewMemoryUsageTarget(lowMemory: true);
                return await core.TrySuspendAsync().WaitAsync(cancellationToken);
            });

        public void Resume() => Run(() =>
        {
            if (_owner._exiting) return;
            _owner._webViewLifecycleBinding.Current?.Resume();
            _owner.SyncAdaptiveMemoryUsageTarget();
        });

        public void NavigateApp() => Run(() =>
        {
            if (!_owner._webViewVisible || _owner._exiting) return;
            CoreWebView2? core = _owner._webViewLifecycleBinding.Current;
            if (core != null && _owner._navigationReady.CanNavigate(core) &&
                _owner._dashboardNavigationGuard.CanStartAppNavigation(_owner._webViewReady, core.Source))
                _owner.NavigateToAppDocument(core);
        });

        public void ReplayPendingScheduler() => Run(() =>
        {
            if (_owner._webViewLifecycleBinding.Current is { } core) _owner.SendSchedulerIntent(core);
        });

        public void Reload() => Run(() =>
        {
            try
            {
                if (_owner._webViewLifecycleBinding.Current is { } core && _owner._navigationReady.CanNavigate(core))
                {
                    if (_owner._trayOpen != null) _owner.NavigateToAppDocument(core);
                    else
                    {
                        _owner._dashboardMount.Reset();
                        core.Reload();
                    }
                }
            }
            catch (Exception ex) { Logger.Error("WebView reload after crash failed", ex); }
        });

        public void ShowLoading()
            => Run(_owner.ShowDashboardLoadingState);

        public void ShowLoadError()
            => Run(_owner.ShowDashboardErrorState);

        public Task RecoverBrowserAsync(CancellationToken cancellationToken)
            => RunAsync(() => _owner.RecoverWebViewBrowserAsync(cancellationToken));

        public void PublishFreshState(bool newDocument = false) => Run(() =>
        {
            _owner.PresentDashboardLauncherChangesIfReady();
            if (newDocument && _owner._adaptiveNavigationStart is { Id: > 0 } navigation)
            {
                _owner._publishedTrayNavigation = (_owner._dashboardRevision, navigation.Id);
                _owner.PublishFreshAdaptiveState(navigation.Epoch);
            }
            else _owner.PublishFreshAdaptiveStateAfterResume();
            _owner._app.RefreshHardwareSamplingDemand(requestFresh: true);
            if (ValidationEnvironment.IsActive && _owner.WebView?.Visibility == Visibility.Visible &&
                _owner._webViewLifecycleBinding.Current?.Source?.StartsWith(
                    "https://app.local/index.html", StringComparison.OrdinalIgnoreCase) == true)
                Logger.Info("Validation marker: dashboard restored and visible.");
        });

        private void Run(Action action)
        {
            if (_owner.Dispatcher.CheckAccess()) action();
            else _owner.Dispatcher.Invoke(action);
        }

        private Task RunAsync(Func<Task> action)
            => _owner.Dispatcher.CheckAccess()
                ? action()
                : _owner.Dispatcher.InvokeAsync(action).Task.Unwrap();

        private Task<T> RunAsync<T>(Func<Task<T>> action)
            => _owner.Dispatcher.CheckAccess()
                ? action()
                : _owner.Dispatcher.InvokeAsync(action).Task.Unwrap();
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}

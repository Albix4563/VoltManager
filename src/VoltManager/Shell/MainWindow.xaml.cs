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
    private readonly App _app;
    private bool _initialLaunchAllowed = true;
    private bool _exiting;
    private readonly bool _justUpdated;
    private readonly bool _startMinimized;
    private bool _hasShownWindow;
    private WindowState _lastVisibleWindowState = WindowState.Normal;
    private int _runtimeStopped;

    public MainWindow(App app, bool startMinimized, bool justUpdated = false,
        Task<CoreWebView2Environment>? webViewEnvironment = null)
    {
        _app = app;
        _gamingMode = new GamingModeController(app, PublishGamingModeState);
        _updateLifecycle = new UpdateLifecycleCoordinator(app, OnCoordinatorUpdateAvailable,
            OnCoordinatorInstallRequested, OnHeavyAppActivityChangedForUpdates);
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
        _app.Settings.SnapshotChanged += s => Dispatcher.BeginInvoke(() =>
        {
            _app.Theme.SetTheme(s.ThemeColor, s.CustomThemeColor);
            // Keep the main WebView font in sync with disk (import/other writers).
            _bridge?.PushEvent(BridgeEventNames.FontChanged, new { font = s.Font });
            BindGlobalHotkeys();
        });
        _app.Theme.ThemeChanged += _ => Dispatcher.BeginInvoke(() =>
        {
            ApplyHostTheme();
            _bridge?.PushEvent(BridgeEventNames.ThemeChanged, _app.Theme.GetWebTheme());
        });
        _app.Loc.LanguageChanged += (code, culture) => Dispatcher.BeginInvoke(() =>
        {
            LocalizeTrayMenu();
            _app.Widgets.PushLanguage();
            _bridge?.PushEvent(BridgeEventNames.LanguageChanged, new { language = code, locale = culture.Name });
        });
        LocalizeTrayMenu();
        InitializeAutoUpdateLifecycle();

        WindowState initialState = MainWindowStatePolicy.GetInitialState(
            startMinimized,
            _app.Settings.ReadSnapshot.StartMaximized);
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

    private void ApplyHostTheme()
    {
        var color = _app.Theme.CurrentPalette.Background;
        var brush = new Media.SolidColorBrush(color);
        brush.Freeze();
        Background = brush;
        if (WebView is { } control)
            control.DefaultBackgroundColor = Drawing.Color.FromArgb(color.R, color.G, color.B);
    }

    internal void StopRuntime()
    {
        if (Interlocked.Exchange(ref _runtimeStopped, 1) != 0) return;
        StopDashboardManualUpdates();
        EndTrayPresentation();
        _webViewTray.Dispose();
        _webViewLifecycleBinding.Dispose();
        _updateLifecycle.Dispose();
        _hotkeySource?.RemoveHook(GlobalHotkeyWndProc);
        _globalHotkeys.Dispose();
    }
}

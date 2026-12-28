using System.Windows;
using Microsoft.Web.WebView2.Core;
using VoltManager.Bridge;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;

namespace VoltManager.Services;

public sealed record WidgetDisplayState(string Id, int Number, string Name, bool IsPrimary);

public sealed record WidgetItemState(
    string Type,
    bool Enabled,
    bool Pinned,
    string Size,
    string Orientation,
    double Width,
    double Height,
    bool CustomSize,
    string? MonitorId,
    string? MonitorName,
    int? MonitorNumber,
    string Anchor,
    double OffsetX,
    double OffsetY,
    string EffectiveMonitorId,
    string EffectiveAnchor,
    bool UsesFallbackDisplay,
    WidgetAppearance? Appearance,
    WidgetAppearance EffectiveAppearance,
    double? X,
    double? Y);

public sealed record WidgetStateSnapshot(
    bool Enabled,
    WidgetAppearance Appearance,
    IReadOnlyList<WidgetItemState> Items,
    IReadOnlyList<WidgetDisplayState> Monitors);

public sealed partial class WidgetManager : IDisposable
{
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly LocalizationService _loc;
    private readonly Func<Task<CoreWebView2Environment>> _envFactory;
    private readonly Action<bool> _refreshSamplingDemand;
    private readonly Func<WidgetManager, WidgetItem, Task<CoreWebView2Environment>, Size, WidgetPlacement, WidgetWindow> _windowFactory;
    private readonly Func<DisplayService> _displayFactory;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<Action, Task> _dispatchToUi;
    private readonly Action<WidgetItem, WidgetPlacement>? _showWidgetOverride;
    private readonly Action<AppSettings> _settingsChangedHandler;
    private readonly Action<AppThemeColor> _themeChangedHandler;
    private readonly Dictionary<string, WidgetWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private DisplayService? _displays;
    private readonly object _staggerGate = new();
    private DisplaySnapshot _snapshot;
    private CancellationTokenSource? _staggerCts;
    private bool _disposing;
    private bool _relayoutQueued;
    private bool _displayInit;
    internal bool HasVisibleHardwareMetricsConsumers
        => _windows.Any(entry => RequiresDetailedHardwareSampling(entry.Key, entry.Value.HasVisibleResourceSurface));

    internal static bool RequiresDetailedHardwareSampling(string type, bool surfaceVisible)
        => surfaceVisible && type == "usage";

    public event Action<WidgetStateSnapshot>? StateChanged;

    public WidgetManager(
        SettingsService settings,
        ThemeService theme,
        LocalizationService loc,
        Func<Task<CoreWebView2Environment>> environmentFactory,
        Action<bool> refreshSamplingDemand,
        Func<WidgetManager, WidgetItem, Task<CoreWebView2Environment>, Size, WidgetPlacement, WidgetWindow> windowFactory)
        : this(settings, theme, loc, environmentFactory, refreshSamplingDemand, windowFactory, () => new DisplayService())
    {
    }

    internal WidgetManager(
        SettingsService settings,
        ThemeService theme,
        LocalizationService loc,
        Func<Task<CoreWebView2Environment>> environmentFactory,
        Action<bool> refreshSamplingDemand,
        Func<WidgetManager, WidgetItem, Task<CoreWebView2Environment>, Size, WidgetPlacement, WidgetWindow> windowFactory,
        Func<DisplayService> displayFactory,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        Action<Action>? dispatchToUi = null,
        Action<WidgetItem, WidgetPlacement>? showWidgetOverride = null)
    {
        _settings = settings;
        _theme = theme;
        _loc = loc;
        _envFactory = environmentFactory;
        _refreshSamplingDemand = refreshSamplingDemand;
        _windowFactory = windowFactory;
        _displayFactory = displayFactory;
        _delayAsync = delayAsync ?? (static (delay, token) => Task.Delay(delay, token));
        _dispatchToUi = dispatchToUi == null ? DefaultDispatchToUi : action =>
        {
            dispatchToUi(action);
            return Task.CompletedTask;
        };
        _showWidgetOverride = showWidgetOverride;
        // Defer DisplayService init: display enumeration queries monitor APIs
        // and subscribes SystemEvents — not needed if widgets are disabled.
        _snapshot = DisplaySnapshot.SyntheticPrimary();

        _settingsChangedHandler = OnSettingsChanged;
        _themeChangedHandler = OnThemeChanged;
        _settings.SnapshotChanged += _settingsChangedHandler;
        _theme.ThemeChanged += _themeChangedHandler;
    }

    private Task<CoreWebView2Environment> EnvTask() => _envFactory();

    public static Size GetWidgetSize(string type, string size = "medium") => WidgetSizeCatalog.GetWidgetSize(type, size);

    public static Size GetWidgetSize(WidgetItem item) => WidgetSizeCatalog.GetWidgetSize(item);

    internal static (double Min, double Max) GetLauncherLengthRange(string size, string orientation, DisplayInfo? display = null)
        => WidgetSizeCatalog.GetLauncherLengthRange(size, orientation, display);

    private void EnsureDisplayService()
    {
        if (_displayInit || _disposing) return;
        _displayInit = true;
        _displays = _displayFactory();
        _snapshot = DisplayService.GetSnapshot();
        _displays.DisplaysChanged += OnDisplaysChanged;
    }

    public void ShowEnabled()
    {
        if (_disposing) return;
        CancelStaggeredOpen();
        EnsureDisplayService();
        Relayout(save: true);
    }

    /// <summary>
    /// Opens enabled widgets with an initial delay and per-widget spacing so Chromium/WPF
    /// allocations do not burst simultaneously during cold start. Cancellable via
    /// <see cref="HideAll"/>, <see cref="SetMasterEnabled"/>, or <see cref="Dispose"/>.
    /// </summary>
    public void ShowEnabledStaggered(TimeSpan initialDelay, TimeSpan perWidgetDelay, Task? dashboardReady = null)
        => _ = ShowEnabledStaggeredAsync(initialDelay, perWidgetDelay, dashboardReady: dashboardReady);

    internal async Task ShowEnabledStaggeredAsync(
        TimeSpan initialDelay,
        TimeSpan perWidgetDelay,
        CancellationToken cancellationToken = default,
        Task? dashboardReady = null)
    {
        if (_disposing) return;

        WidgetSettings initialSettings = GetSettings();
        if (!initialSettings.Enabled || !initialSettings.Items.Any(i => i.Enabled))
            return;

        CancellationToken token = ResetStaggerCancellation(cancellationToken);
        try
        {
            // Foreground startup gives the main WebView the first slot. Tray-only startup
            // has no dashboard to wait for, and a failed navigation must not strand widgets.
            if (dashboardReady is not null)
            {
                try { await dashboardReady.WaitAsync(TimeSpan.FromSeconds(8), token).ConfigureAwait(false); }
                catch (TimeoutException) { /* Continue widget startup if the dashboard never finishes. */ }
            }
            if (initialDelay > TimeSpan.Zero)
                await _delayAsync(initialDelay, token).ConfigureAwait(false);

            if (token.IsCancellationRequested || _disposing) return;

            List<string> typesToOpen = new();
            await _dispatchToUi(() =>
            {
                if (token.IsCancellationRequested || _disposing) return;
                EnsureDisplayService();
                typesToOpen = PrepareStaggeredLayout();
            }).ConfigureAwait(false);

            for (int i = 0; i < typesToOpen.Count; i++)
            {
                if (token.IsCancellationRequested || _disposing) return;
                if (i > 0 && perWidgetDelay > TimeSpan.Zero)
                    await _delayAsync(perWidgetDelay, token).ConfigureAwait(false);

                if (token.IsCancellationRequested || _disposing) return;
                string widgetType = typesToOpen[i];
                await _dispatchToUi(() =>
                {
                    if (token.IsCancellationRequested || _disposing) return;
                    OpenSinglePreparedWidget(widgetType);
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Expected when HideAll(), SetMasterEnabled(false), or Dispose() cancels staggered startup.
        }
        catch (Exception ex)
        {
            Logger.Error("Staggered widget startup failed", ex);
        }
    }

    public void HideAll()
    {
        CancelStaggeredOpen();
        if (_disposing) return;
        CloseAll();
        _refreshSamplingDemand(false);
    }

    internal void ForgetWindow(string type)
    {
        _windows.Remove(type);
        _refreshSamplingDemand(false);
    }

    public void Dispose()
    {
        if (_disposing) return;
        _disposing = true;
        CancelStaggeredOpen();
        _settings.SnapshotChanged -= _settingsChangedHandler;
        _theme.ThemeChanged -= _themeChangedHandler;
        if (_displays != null)
        {
            _displays.DisplaysChanged -= OnDisplaysChanged;
            _displays.Dispose();
        }
        CloseAll();
    }

    internal WidgetSettings GetSettings() => _settings.ReadSnapshot.Widgets;

    private CancellationToken ResetStaggerCancellation(CancellationToken externalToken)
    {
        CancellationTokenSource? previous;
        CancellationTokenSource next = externalToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
            : new CancellationTokenSource();
        lock (_staggerGate)
        {
            if (_disposing)
            {
                next.Cancel();
                next.Dispose();
                return new CancellationToken(canceled: true);
            }
            previous = _staggerCts;
            _staggerCts = next;
        }
        CancelAndDispose(previous);
        return next.Token;
    }

    private void CancelStaggeredOpen()
    {
        CancellationTokenSource? previous;
        lock (_staggerGate)
        {
            previous = _staggerCts;
            _staggerCts = null;
        }
        CancelAndDispose(previous);
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        try { cts.Cancel(); } catch { /* best-effort: cancellation may race with disposal. */ }
        try { cts.Dispose(); } catch { /* best-effort: cancellation source disposal is non-fatal. */ }
    }

    private async Task DispatchNotificationAsync(Action action)
    {
        try { await _dispatchToUi(action).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_disposing || Application.Current?.Dispatcher.HasShutdownStarted == true) { }
        catch (Exception ex) { Logger.Warn("Widget dispatcher operation failed: " + ex.Message); }
    }

    private static Task DefaultDispatchToUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            action();
            return Task.CompletedTask;
        }
        return dispatcher.HasShutdownStarted ? Task.CompletedTask : dispatcher.InvokeAsync(action).Task;
    }
}

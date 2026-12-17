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

public sealed class WidgetManager : IDisposable
{
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly LocalizationService _loc;
    private readonly Func<Task<CoreWebView2Environment>> _envFactory;
    private readonly Action<bool> _refreshSamplingDemand;
    private readonly Func<WidgetManager, WidgetItem, Task<CoreWebView2Environment>, Size, WidgetPlacement, WidgetWindow> _windowFactory;
    private readonly Func<DisplayService> _displayFactory;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Action<Action> _dispatchToUi;
    private readonly Action<WidgetItem, WidgetPlacement>? _showWidgetOverride;
    private readonly Action<AppSettings> _settingsChangedHandler;
    private readonly Action<AppThemeColor> _themeChangedHandler;
    private readonly Dictionary<string, WidgetWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    private DisplayService? _displays;
    private readonly Dictionary<string, WidgetPlacement> _lastPlacements = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _staggerGate = new();
    private DisplaySnapshot _snapshot;
    private CancellationTokenSource? _staggerCts;
    private bool _disposing;
    private bool _relayoutQueued;
    private bool _displayInit;
    internal bool HasVisibleHardwareMetricsConsumers
        => _windows.Any(entry => RequiresDetailedHardwareSampling(entry.Key, entry.Value.HasVisibleResourceSurface));

    internal static bool RequiresDetailedHardwareSampling(string type, bool surfaceVisible)
        => surfaceVisible && type is ("usage" or "temps" or "cpuTemp");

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
        _dispatchToUi = dispatchToUi ?? DefaultDispatchToUi;
        _showWidgetOverride = showWidgetOverride;
        // Defer DisplayService init: display enumeration queries monitor APIs
        // and subscribes SystemEvents — not needed if widgets are disabled.
        _snapshot = DisplaySnapshot.SyntheticPrimary();

        _settingsChangedHandler = OnSettingsChanged;
        _themeChangedHandler = OnThemeChanged;
        _settings.SettingsChanged += _settingsChangedHandler;
        _theme.ThemeChanged += _themeChangedHandler;
    }

    private void OnSettingsChanged(AppSettings _)
    {
        if (_disposing) return;
        PushTheme();
        PushFont();
        PushAnimationLevel();
        PushAppearance();
    }

    private void OnThemeChanged(AppThemeColor _)
    {
        if (_disposing) return;
        PushTheme();
    }

    private Task<CoreWebView2Environment> EnvTask() => _envFactory();

    private void EnsureDisplayService()
    {
        if (_displayInit || _disposing) return;
        _displayInit = true;
        _displays = _displayFactory();
        _snapshot = DisplayService.GetSnapshot();
        _displays.DisplaysChanged += OnDisplaysChanged;
    }

    public WidgetStateSnapshot GetSnapshot()
    {
        EnsureDisplayService();
        return BuildSnapshotFromCurrent();
    }

    // Returns a detached settings snapshot for callers that need widget configuration.
    public WidgetSettings GetState()
    {
        var widgets = GetSettings();
        return widgets;
    }

    public WidgetStateSnapshot SetMasterEnabled(bool enabled)
    {
        if (_disposing) return GetSnapshot();
        _settings.Update(state => state.Widgets.Enabled = enabled);
        if (!enabled)
        {
            CancelStaggeredOpen();
            CloseAll();
            var closed = BuildSnapshotFromCurrent();
            StateChanged?.Invoke(closed);
            return closed;
        }

        return Relayout(save: false);
    }

    public WidgetStateSnapshot SetEnabled(string type, bool enabled)
    {
        if (_disposing) return GetSnapshot();
        if (!WidgetSettings.IsKnownType(type))
            throw new ArgumentException(_loc.T("Error_UnknownWidget", type));

        _settings.Update(state => state.Widgets.GetOrAdd(type).Enabled = enabled);
        return Relayout(save: false);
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
            _dispatchToUi(() =>
            {
                if (token.IsCancellationRequested || _disposing) return;
                EnsureDisplayService();
                typesToOpen = PrepareStaggeredLayout();
            });

            for (int i = 0; i < typesToOpen.Count; i++)
            {
                if (token.IsCancellationRequested || _disposing) return;
                if (i > 0 && perWidgetDelay > TimeSpan.Zero)
                    await _delayAsync(perWidgetDelay, token).ConfigureAwait(false);

                if (token.IsCancellationRequested || _disposing) return;
                string widgetType = typesToOpen[i];
                _dispatchToUi(() =>
                {
                    if (token.IsCancellationRequested || _disposing) return;
                    OpenSinglePreparedWidget(widgetType);
                });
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

    public WidgetStateSnapshot SetPinned(string type, bool pinned)
    {
        if (_disposing || !WidgetSettings.IsKnownType(type)) return GetSnapshot();
        _settings.Update(state => state.Widgets.GetOrAdd(type).Pinned = pinned);

        if (_windows.TryGetValue(type, out var window))
            window.Topmost = pinned;

        var snapshot = BuildSnapshotFromCurrent();
        StateChanged?.Invoke(snapshot);
        return snapshot;
    }

    public WidgetStateSnapshot SetSize(string type, string size)
    {
        if (_disposing || !WidgetSettings.IsKnownType(type)) return GetSnapshot();
        string normalizedSize = WidgetSettings.NormalizeSize(type, size);
        _settings.Update(state =>
        {
            var item = state.Widgets.GetOrAdd(type);
            item.Size = normalizedSize;
            item.Width = null;
            item.Height = null;
        });
        return Relayout(save: false);
    }

    public WidgetStateSnapshot SetOrientation(string type, string orientation)
    {
        if (_disposing || !WidgetSettings.IsKnownType(type)) return GetSnapshot();
        if (!WidgetSettings.IsLauncherType(type))
            throw new ArgumentException("Widget orientation is only supported for launcher widgets.");
        if (!WidgetSettings.Orientations.Contains(orientation, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Unknown widget orientation: " + orientation);

        string normalized = WidgetSettings.NormalizeOrientation(orientation);
        _settings.Update(state =>
        {
            var item = state.Widgets.GetOrAdd(type);
            item.Orientation = normalized;
            item.Width = null;
            item.Height = null;
        });
        return Relayout(save: false);
    }

    public WidgetStateSnapshot SetAppearance(WidgetAppearance appearance)
    {
        if (_disposing) return GetSnapshot();
        appearance ??= new WidgetAppearance();
        appearance.Normalize();
        _settings.Update(state =>
        {
            state.Widgets.Appearance = appearance.CloneNormalized();
            foreach (var item in state.Widgets.Items.Where(item => item.Appearance != null))
            {
                item.Appearance!.Tint = appearance.Tint;
                item.Appearance.Gradient = appearance.Gradient;
                item.Appearance.Intensity = appearance.Intensity;
                item.Appearance.Normalize();
            }
        });

        var snapshot = BuildSnapshotFromCurrent();
        StateChanged?.Invoke(snapshot);
        return snapshot;
    }

    public WidgetStateSnapshot SetAppearanceOverride(string type, WidgetAppearance? appearance)
    {
        if (_disposing || !WidgetSettings.IsKnownType(type)) return GetSnapshot();
        appearance?.Normalize();
        _settings.Update(state =>
            state.Widgets.GetOrAdd(type).Appearance = appearance?.CloneNormalized());

        var snapshot = BuildSnapshotFromCurrent();
        StateChanged?.Invoke(snapshot);
        return snapshot;
    }

    public WidgetStateSnapshot ResetPosition(string type)
    {
        if (_disposing || !WidgetSettings.IsKnownType(type)) return GetSnapshot();
        _settings.Update(state =>
        {
            var item = state.Widgets.GetOrAdd(type);
            item.OffsetX = 0;
            item.OffsetY = 0;
        });
        return Relayout(save: false);
    }

    public WidgetStateSnapshot SetPlacement(string type, string monitorId, string anchor)
    {
        if (_disposing || !WidgetSettings.IsKnownType(type)) return GetSnapshot();
        if (!WidgetSettings.IsKnownAnchor(anchor))
            throw new ArgumentException("Unknown widget anchor: " + anchor);

        var display = _snapshot.Displays.FirstOrDefault(d =>
            string.Equals(d.Id, monitorId, StringComparison.OrdinalIgnoreCase));
        if (display == null)
            throw new ArgumentException("Unknown monitor: " + monitorId);

        string normalizedAnchor = WidgetSettings.NormalizeAnchor(anchor);
        _settings.Update(state =>
        {
            var item = state.Widgets.GetOrAdd(type);
            item.MonitorId = display.Id;
            item.MonitorName = display.Name;
            item.MonitorNumber = display.Number;
            item.Anchor = normalizedAnchor;
        });
        return Relayout(save: false);
    }

    internal void SaveDragOffset(string type, PixelRect draggedBoundsPixels)
    {
        if (_disposing || !WidgetSettings.IsKnownType(type)) return;
        if (!_lastPlacements.TryGetValue(type, out var placement)) return;

        double sx = placement.EffectiveDisplay.DpiScaleX <= 0 ? 1 : placement.EffectiveDisplay.DpiScaleX;
        double sy = placement.EffectiveDisplay.DpiScaleY <= 0 ? 1 : placement.EffectiveDisplay.DpiScaleY;

        // Delta from the nominal (pre-offset) base bounds.
        double offsetX = (draggedBoundsPixels.X - placement.BaseBounds.X) / sx;
        double offsetY = (draggedBoundsPixels.Y - placement.BaseBounds.Y) / sy;
        if (!double.IsFinite(offsetX)) offsetX = 0;
        if (!double.IsFinite(offsetY)) offsetY = 0;
        _settings.Update(state =>
        {
            var item = state.Widgets.GetOrAdd(type);
            item.OffsetX = offsetX;
            item.OffsetY = offsetY;
        });
        Relayout(save: false);
    }

    internal void SaveCustomSize(string type, double width, double height)
    {
        if (_disposing || !WidgetSettings.IsLauncherType(type)) return;
        if (!double.IsFinite(width) || !double.IsFinite(height)) return;
        if (!_lastPlacements.TryGetValue(type, out var previousPlacement)) return;

        var current = GetSettings().GetOrAdd(type);
        string orientation = WidgetSettings.NormalizeOrientation(current.Orientation);
        var lengthRange = GetLauncherLengthRange(current.Size, orientation, previousPlacement.EffectiveDisplay);
        double length = orientation == "vertical" ? height : width;
        length = Math.Clamp(length, lengthRange.Min, lengthRange.Max);
        double targetX = previousPlacement.FinalBounds.X;
        double targetY = previousPlacement.FinalBounds.Y;

        _settings.Update(state =>
        {
            var item = state.Widgets.GetOrAdd(type);
            item.Orientation = orientation;
            item.Width = orientation == "horizontal" ? length : null;
            item.Height = orientation == "vertical" ? length : null;
        });

        Relayout(save: false);
        if (!_lastPlacements.TryGetValue(type, out var resizedPlacement)) return;

        double sx = resizedPlacement.EffectiveDisplay.DpiScaleX <= 0 ? 1 : resizedPlacement.EffectiveDisplay.DpiScaleX;
        double sy = resizedPlacement.EffectiveDisplay.DpiScaleY <= 0 ? 1 : resizedPlacement.EffectiveDisplay.DpiScaleY;
        if (Math.Abs(targetX - resizedPlacement.FinalBounds.X) <= 0.5 &&
            Math.Abs(targetY - resizedPlacement.FinalBounds.Y) <= 0.5) return;

        // Same model as SaveDragOffset: offset relative to the nominal base bounds.
        double offsetX = (targetX - resizedPlacement.BaseBounds.X) / sx;
        double offsetY = (targetY - resizedPlacement.BaseBounds.Y) / sy;
        if (!double.IsFinite(offsetX) || !double.IsFinite(offsetY)) return;

        _settings.Update(state =>
        {
            var item = state.Widgets.GetOrAdd(type);
            item.OffsetX = offsetX;
            item.OffsetY = offsetY;
        });
        Relayout(save: false);
    }

    internal void RequestRelayout()
    {
        if (_disposing || _relayoutQueued) return;
        _relayoutQueued = true;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _relayoutQueued = false;
            if (!_disposing) Relayout(save: true);
        });
    }

    internal void ForgetWindow(string type)
    {
        _windows.Remove(type);
        _refreshSamplingDemand(false);
    }

    internal void PushTheme()
    {
        var data = _theme.GetWebTheme();
        foreach (var window in _windows.Values.ToList())
            window.PushEvent(BridgeEventNames.ThemeChanged, data);
    }

    internal void PushLanguage()
    {
        var data = new { language = _loc.CurrentLanguage, locale = _loc.CurrentCulture.Name };
        foreach (var window in _windows.Values.ToList())
            window.PushEvent(BridgeEventNames.LanguageChanged, data);
    }

    internal void PushFont()
    {
        var data = new { font = _settings.Current.Font };
        foreach (var window in _windows.Values.ToList())
            window.PushEvent(BridgeEventNames.FontChanged, data);
    }

    internal void PushAnimationLevel()
    {
        var data = new { level = _settings.Current.AnimationLevel };
        foreach (var window in _windows.Values.ToList())
            window.PushEvent(BridgeEventNames.AnimationLevelChanged, data);
    }

    internal void PushAppearance()
    {
        var widgets = GetSettings();
        foreach (var pair in _windows.ToList())
        {
            var item = widgets.Items.FirstOrDefault(i =>
                string.Equals(i.Type, pair.Key, StringComparison.OrdinalIgnoreCase));
            if (item != null)
            {
                var appearance = widgets.ResolveAppearance(item);
                if (!pair.Value.MatchesAppearance(appearance))
                    pair.Value.ApplyAppearance(appearance);
            }
        }
    }

    internal void PushResourceProfile(ResourcePressureState state)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposing) return;
            foreach (var window in _windows.Values) window.PushResourceProfile(state);
        });
    }

    public static Size GetWidgetSize(string type, string size = "medium") => (type, WidgetSettings.NormalizeSize(type, size)) switch
    {
        ("clock", "mini") => new Size(180, 96),
        ("clock", "large") => new Size(340, 200),
        ("calendar", "mini") => new Size(190, 120),
        ("calendar", "medium") => new Size(320, 330),
        ("calendar", "large") => new Size(420, 430),
        ("usage", "mini") => new Size(220, 118),
        ("usage", "medium") => new Size(300, 220),
        ("usage", "large") => new Size(390, 285),
        ("temps", "mini") => new Size(210, 110),
        ("temps", "medium") => new Size(280, 180),
        ("temps", "large") => new Size(360, 235),
        ("cpuTemp", "mini") => new Size(180, 96),
        ("cpuTemp", "medium") => new Size(240, 140),
        ("cpuTemp", "large") => new Size(320, 180),
        ("power", "mini") => new Size(220, 118),
        ("power", "medium") => new Size(300, 230),
        ("power", "large") => new Size(390, 300),
        ("plans", "mini") => new Size(280, 96),
        ("plans", "medium") => new Size(340, 150),
        ("plans", "large") => new Size(420, 190),
        ("launcher", "mini") or ("apps", "mini") => new Size(WidgetSettings.LauncherDefaultLength("mini"), WidgetSettings.LauncherThickness("mini")),
        ("launcher", "medium") or ("apps", "medium") => new Size(WidgetSettings.LauncherDefaultLength("medium"), WidgetSettings.LauncherThickness("medium")),
        ("launcher", "large") or ("apps", "large") => new Size(WidgetSettings.LauncherDefaultLength("large"), WidgetSettings.LauncherThickness("large")),
        ("actions", "mini") => new Size(240, 96),
        ("actions", "medium") => new Size(320, 200),
        ("actions", "large") => new Size(400, 250),
        ("brightness", "mini") => new Size(220, 96),
        ("brightness", "medium") => new Size(280, 140),
        ("brightness", "large") => new Size(360, 170),
        ("processes", "mini") => new Size(240, 140),
        ("processes", "medium") => new Size(300, 250),
        ("processes", "large") => new Size(380, 380),
        ("memory", "mini") => new Size(220, 118),
        ("memory", "medium") => new Size(300, 210),
        ("memory", "large") => new Size(380, 270),
        (_, "mini") => new Size(180, 96),
        (_, "large") => new Size(340, 200),
        _ => new Size(260, 150),
    };

    public static Size GetWidgetSize(WidgetItem item)
    {
        var preset = GetWidgetSize(item.Type, item.Size);
        if (!WidgetSettings.IsLauncherType(item.Type)) return preset;
        string size = WidgetSettings.NormalizeSize(item.Type, item.Size);
        string orientation = WidgetSettings.NormalizeOrientation(item.Orientation);
        double minLength = WidgetSettings.LauncherMinLength(size);
        double maxLength = WidgetSettings.LauncherMaxLength(size);
        double? customLength = orientation == "vertical" ? item.Height : item.Width;
        double length = customLength is double value && double.IsFinite(value)
            ? Math.Clamp(value, minLength, maxLength)
            : WidgetSettings.LauncherDefaultLength(size);
        double thickness = WidgetSettings.LauncherThickness(size);
        return orientation == "vertical"
            ? new Size(thickness, length)
            : new Size(length, thickness);
    }

    internal static (double Min, double Max) GetLauncherLengthRange(
        string size,
        string orientation,
        DisplayInfo? display = null)
    {
        string normalizedSize = WidgetSettings.NormalizeSize(size);
        string normalizedOrientation = WidgetSettings.NormalizeOrientation(orientation);
        double min = WidgetSettings.LauncherMinLength(normalizedSize);
        double max = WidgetSettings.LauncherMaxLength(normalizedSize);
        if (display == null) return (min, max);

        double scale = normalizedOrientation == "vertical" ? display.DpiScaleY : display.DpiScaleX;
        if (scale <= 0) scale = 1;
        double workLength = (normalizedOrientation == "vertical" ? display.WorkArea.Height : display.WorkArea.Width) / scale;
        double available = Math.Max(1, workLength - WidgetLayout.MarginDip * 2);
        max = Math.Min(max, available);
        min = Math.Min(min, max);
        return (min, max);
    }

    public void Dispose()
    {
        if (_disposing) return;
        _disposing = true;
        CancelStaggeredOpen();
        _settings.SettingsChanged -= _settingsChangedHandler;
        _theme.ThemeChanged -= _themeChangedHandler;
        if (_displays != null)
        {
            _displays.DisplaysChanged -= OnDisplaysChanged;
            _displays.Dispose();
        }
        CloseAll();
    }

    private void OnDisplaysChanged(DisplaySnapshot snapshot)
    {
        if (_disposing) return;
        _snapshot = snapshot;
        Relayout(save: true);
    }

    private WidgetSettings GetSettings()
    {
        var widgets = _settings.Current.Widgets;
        widgets.Normalize();
        return widgets;
    }

    private IReadOnlyList<WidgetPlacement> ComputeAndStoreLayout(
        WidgetSettings widgets,
        out bool changed,
        out List<WidgetItem> enabledItems)
    {
        changed = false;

        if (_snapshot.IsReliable)
        {
            foreach (var item in widgets.Items)
                changed |= EnsurePlacementModel(item, _snapshot);
        }

        enabledItems = widgets.Enabled
            ? widgets.Items.Where(i => i.Enabled).ToList()
            : new List<WidgetItem>();

        var requests = enabledItems.Select(item =>
        {
            EnsurePlacementModel(item, _snapshot);
            return new LayoutRequest(
                item.Type,
                item.MonitorId ?? _snapshot.Primary.Id,
                item.Anchor ?? "topRight",
                item.OffsetX,
                item.OffsetY,
                GetWidgetSizeForDisplay(item));
        }).ToList();

        var placements = WidgetLayout.Calculate(requests, _snapshot);
        _lastPlacements.Clear();
        foreach (var p in placements)
            _lastPlacements[p.Type] = p;

        // Apply clamped offsets back when they differ (persistent clamp).
        foreach (var p in placements)
        {
            var item = widgets.Items.FirstOrDefault(i =>
                string.Equals(i.Type, p.Type, StringComparison.OrdinalIgnoreCase));
            if (item == null) continue;

            // Only persist clamp when the desired monitor is present (not temporary fallback).
            if (!p.UsesFallbackDisplay)
            {
                if (Math.Abs(item.OffsetX - p.AppliedOffsetX) > 0.01 ||
                    Math.Abs(item.OffsetY - p.AppliedOffsetY) > 0.01)
                {
                    item.OffsetX = p.AppliedOffsetX;
                    item.OffsetY = p.AppliedOffsetY;
                    changed = true;
                }
            }

            // Snapshot absolute coords for legacy/diagnostics (DIP of effective display).
            double sx = p.EffectiveDisplay.DpiScaleX <= 0 ? 1 : p.EffectiveDisplay.DpiScaleX;
            double sy = p.EffectiveDisplay.DpiScaleY <= 0 ? 1 : p.EffectiveDisplay.DpiScaleY;
            item.X = p.FinalBounds.X / sx;
            item.Y = p.FinalBounds.Y / sy;
            changed = true;
        }

        return placements;
    }

    private WidgetStateSnapshot Relayout(bool save)
    {
        EnsureDisplayService();
        var widgets = GetSettings();
        IReadOnlyList<WidgetPlacement> placements = ComputeAndStoreLayout(widgets, out bool changed, out List<WidgetItem> enabledItems);

        if (!widgets.Enabled)
        {
            CloseAll();
        }
        else
        {
            var enabledTypes = new HashSet<string>(
                enabledItems.Select(i => i.Type), StringComparer.OrdinalIgnoreCase);

            foreach (var type in _windows.Keys.Where(t => !enabledTypes.Contains(t)).ToList())
                CloseWindow(type);

            foreach (var item in enabledItems)
            {
                if (!_lastPlacements.TryGetValue(item.Type, out var placement)) continue;
                ShowWindow(item, placement);
            }
        }

        if (save || changed)
            _settings.Update(state => state.Widgets = widgets);

        var snapshot = BuildSnapshot(placements, widgets);
        StateChanged?.Invoke(snapshot);
        _refreshSamplingDemand(false);
        return snapshot;
    }

    private List<string> PrepareStaggeredLayout()
    {
        var widgets = GetSettings();
        IReadOnlyList<WidgetPlacement> placements = ComputeAndStoreLayout(widgets, out bool changed, out List<WidgetItem> enabledItems);

        if (!widgets.Enabled)
        {
            CloseAll();
            if (changed)
                _settings.Update(state => state.Widgets = widgets);
            return new List<string>();
        }

        var enabledTypes = new HashSet<string>(
            enabledItems.Select(i => i.Type), StringComparer.OrdinalIgnoreCase);
        foreach (var type in _windows.Keys.Where(t => !enabledTypes.Contains(t)).ToList())
            CloseWindow(type);

        if (changed)
            _settings.Update(state => state.Widgets = widgets);

        StateChanged?.Invoke(BuildSnapshot(placements, widgets));
        return enabledItems.Select(i => i.Type).ToList();
    }

    private void OpenSinglePreparedWidget(string type)
    {
        var widgets = GetSettings();
        if (!widgets.Enabled) return;

        WidgetItem? item = widgets.Items.FirstOrDefault(i =>
            string.Equals(i.Type, type, StringComparison.OrdinalIgnoreCase));
        if (item is not { Enabled: true }) return;
        if (!_lastPlacements.TryGetValue(item.Type, out var placement)) return;

        ShowWindow(item, placement);
        _refreshSamplingDemand(false);
    }

    private static bool EnsurePlacementModel(WidgetItem item, DisplaySnapshot displays)
    {
        if (item.Anchor != null && !string.IsNullOrEmpty(item.MonitorId))
            return false;

        if (!displays.IsReliable)
            return false;

        if (item.X != null && item.Y != null)
        {
            var size = GetWidgetSize(item);
            // Treat stored X/Y as DIP on the primary scale for migration.
            double sx = displays.Primary.DpiScaleX <= 0 ? 1 : displays.Primary.DpiScaleX;
            double sy = displays.Primary.DpiScaleY <= 0 ? 1 : displays.Primary.DpiScaleY;
            var legacy = new PixelRect(
                item.X.Value * sx,
                item.Y.Value * sy,
                size.Width * sx,
                size.Height * sy);
            var migrated = WidgetLayout.MigrateLegacy(legacy, displays);
            item.MonitorId = migrated.Display.Id;
            item.MonitorName = migrated.Display.Name;
            item.MonitorNumber = migrated.Display.Number;
            item.Anchor = migrated.Anchor;
            item.OffsetX = migrated.OffsetX;
            item.OffsetY = migrated.OffsetY;
            return true;
        }

        var primary = displays.Primary;
        item.MonitorId = primary.Id;
        item.MonitorName = primary.Name;
        item.MonitorNumber = primary.Number;
        item.Anchor = "topRight";
        item.OffsetX = 0;
        item.OffsetY = 0;
        return true;
    }

    private void ShowWindow(WidgetItem item, WidgetPlacement placement)
    {
        if (_showWidgetOverride != null)
        {
            _showWidgetOverride(item, placement);
            return;
        }

        if (_windows.TryGetValue(item.Type, out var existing))
        {
            existing.Topmost = item.Pinned;
            var appearance = GetSettings().ResolveAppearance(item);
            if (!existing.MatchesAppearance(appearance))
                existing.ApplyAppearance(appearance);
            existing.ApplyPlacement(placement, item.Size, item.Orientation);
            if (!existing.IsVisible) existing.Show();
            return;
        }

        var window = _windowFactory(this, item, EnvTask(), PlacementSizeDip(placement), placement);
        window.ApplyAppearance(GetSettings().ResolveAppearance(item));
        _windows[item.Type] = window;
        window.Closed += (_, _) => ForgetWindow(item.Type);
        window.Show();
    }

    private void CloseWindow(string type)
    {
        if (!_windows.TryGetValue(type, out var window)) return;
        window.Close();
    }

    private void CloseAll()
    {
        foreach (var window in _windows.Values.ToList())
            window.Close();
        _windows.Clear();
        _lastPlacements.Clear();
    }

    private WidgetStateSnapshot BuildSnapshotFromCurrent()
    {
        var widgets = GetSettings();
        var placements = widgets.Enabled
            ? WidgetLayout.Calculate(
                widgets.Items.Where(i => i.Enabled).Select(item =>
                {
                    EnsurePlacementModel(item, _snapshot);
                    return new LayoutRequest(
                        item.Type,
                        item.MonitorId ?? _snapshot.Primary.Id,
                        item.Anchor ?? "topRight",
                        item.OffsetX,
                        item.OffsetY,
                        GetWidgetSizeForDisplay(item));
                }).ToList(),
                _snapshot)
            : Array.Empty<WidgetPlacement>();
        return BuildSnapshot(placements, widgets);
    }

    private WidgetStateSnapshot BuildSnapshot(IReadOnlyList<WidgetPlacement> placements, WidgetSettings widgets)
    {
        var byType = placements.ToDictionary(p => p.Type, StringComparer.OrdinalIgnoreCase);
        var items = widgets.Items.Select(item =>
        {
            byType.TryGetValue(item.Type, out var p);
            var size = p == null ? GetWidgetSizeForDisplay(item) : PlacementSizeDip(p);
            return new WidgetItemState(
                item.Type,
                item.Enabled,
                item.Pinned,
                WidgetSettings.NormalizeSize(item.Type, item.Size),
                WidgetSettings.IsLauncherType(item.Type) ? WidgetSettings.NormalizeOrientation(item.Orientation) : "horizontal",
                size.Width,
                size.Height,
                WidgetSettings.IsLauncherType(item.Type) &&
                    (WidgetSettings.NormalizeOrientation(item.Orientation) == "vertical" ? item.Height != null : item.Width != null),
                item.MonitorId,
                item.MonitorName,
                item.MonitorNumber,
                item.Anchor ?? "topRight",
                item.OffsetX,
                item.OffsetY,
                p?.EffectiveDisplay.Id ?? item.MonitorId ?? _snapshot.Primary.Id,
                p?.EffectiveAnchor ?? item.Anchor ?? "topRight",
                p?.UsesFallbackDisplay ?? false,
                item.Appearance?.CloneNormalized(),
                widgets.ResolveAppearance(item),
                item.X,
                item.Y);
        }).ToList();

        var monitors = _snapshot.Displays
            .Select(d => new WidgetDisplayState(d.Id, d.Number, d.Name, d.IsPrimary))
            .ToList();

        return new WidgetStateSnapshot(widgets.Enabled, widgets.Appearance.CloneNormalized(), items, monitors);
    }

    private Size GetWidgetSizeForDisplay(WidgetItem item)
    {
        var display = _snapshot.Displays.FirstOrDefault(d =>
            string.Equals(d.Id, item.MonitorId, StringComparison.OrdinalIgnoreCase)) ?? _snapshot.Primary;
        var size = GetWidgetSize(item);
        double sx = display.DpiScaleX <= 0 ? 1 : display.DpiScaleX;
        double sy = display.DpiScaleY <= 0 ? 1 : display.DpiScaleY;
        double maxWidth = Math.Max(1, display.WorkArea.Width / sx - WidgetLayout.MarginDip * 2);
        double maxHeight = Math.Max(1, display.WorkArea.Height / sy - WidgetLayout.MarginDip * 2);
        return new Size(Math.Min(size.Width, maxWidth), Math.Min(size.Height, maxHeight));
    }

    private static Size PlacementSizeDip(WidgetPlacement placement)
    {
        double sx = placement.EffectiveDisplay.DpiScaleX <= 0 ? 1 : placement.EffectiveDisplay.DpiScaleX;
        double sy = placement.EffectiveDisplay.DpiScaleY <= 0 ? 1 : placement.EffectiveDisplay.DpiScaleY;
        return new Size(placement.FinalBounds.Width / sx, placement.FinalBounds.Height / sy);
    }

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

    private static void DefaultDispatchToUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
            return;
        }
        if (!dispatcher.HasShutdownStarted)
            dispatcher.Invoke(action);
    }
}

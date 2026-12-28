using System.Windows;
using Microsoft.Web.WebView2.Core;
using VoltManager.Bridge;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;

namespace VoltManager.Services;

public sealed partial class WidgetManager
{
    private readonly Dictionary<string, WidgetPlacement> _lastPlacements = new(StringComparer.OrdinalIgnoreCase);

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

        var widgets = GetSettings().DeepClone();
        var current = widgets.Items.First(item => string.Equals(item.Type, type, StringComparison.OrdinalIgnoreCase));
        string orientation = WidgetSettings.NormalizeOrientation(current.Orientation);
        var lengthRange = GetLauncherLengthRange(current.Size, orientation, previousPlacement.EffectiveDisplay);
        double length = orientation == "vertical" ? height : width;
        length = Math.Clamp(length, lengthRange.Min, lengthRange.Max);
        double targetX = previousPlacement.FinalBounds.X;
        double targetY = previousPlacement.FinalBounds.Y;

        current.Orientation = orientation;
        current.Width = orientation == "horizontal" ? length : null;
        current.Height = orientation == "vertical" ? length : null;

        var resizedPlacement = CalculateLayout(widgets, out _, out _).FirstOrDefault(p => p.Type == current.Type);
        if (resizedPlacement != null &&
            (Math.Abs(targetX - resizedPlacement.FinalBounds.X) > 0.5 ||
             Math.Abs(targetY - resizedPlacement.FinalBounds.Y) > 0.5))
        {
            double sx = resizedPlacement.EffectiveDisplay.DpiScaleX <= 0 ? 1 : resizedPlacement.EffectiveDisplay.DpiScaleX;
            double sy = resizedPlacement.EffectiveDisplay.DpiScaleY <= 0 ? 1 : resizedPlacement.EffectiveDisplay.DpiScaleY;
            double offsetX = (targetX - resizedPlacement.BaseBounds.X) / sx;
            double offsetY = (targetY - resizedPlacement.BaseBounds.Y) / sy;
            if (double.IsFinite(offsetX) && double.IsFinite(offsetY))
            {
                current.OffsetX = offsetX;
                current.OffsetY = offsetY;
            }
        }

        Relayout(save: true, widgets);
    }

    internal void RequestRelayout()
    {
        if (_disposing || _relayoutQueued) return;
        _relayoutQueued = true;
        _ = DispatchNotificationAsync(() =>
        {
            _relayoutQueued = false;
            if (!_disposing) Relayout(save: true);
        });
    }

    private void OnDisplaysChanged(DisplaySnapshot snapshot)
    {
        if (_disposing) return;
        _snapshot = snapshot;
        Relayout(save: true);
    }

    private IReadOnlyList<WidgetPlacement> ComputeAndStoreLayout(
        WidgetSettings widgets,
        out bool changed,
        out List<WidgetItem> enabledItems)
    {
        var placements = CalculateLayout(widgets, out changed, out enabledItems);
        _lastPlacements.Clear();
        foreach (var placement in placements)
            _lastPlacements[placement.Type] = placement;

        foreach (var placement in placements)
        {
            var item = enabledItems.First(i => i.Type == placement.Type);
            if (!placement.UsesFallbackDisplay &&
                (Math.Abs(item.OffsetX - placement.AppliedOffsetX) > 0.01 ||
                 Math.Abs(item.OffsetY - placement.AppliedOffsetY) > 0.01))
            {
                item.OffsetX = placement.AppliedOffsetX;
                item.OffsetY = placement.AppliedOffsetY;
                changed = true;
            }

            double sx = placement.EffectiveDisplay.DpiScaleX <= 0 ? 1 : placement.EffectiveDisplay.DpiScaleX;
            double sy = placement.EffectiveDisplay.DpiScaleY <= 0 ? 1 : placement.EffectiveDisplay.DpiScaleY;
            double x = placement.FinalBounds.X / sx;
            double y = placement.FinalBounds.Y / sy;
            if (item.X != x || item.Y != y)
            {
                item.X = x;
                item.Y = y;
                changed = true;
            }
        }
        return placements;
    }

    private IReadOnlyList<WidgetPlacement> CalculateLayout(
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

        return WidgetLayout.Calculate(requests, _snapshot);
    }

    private WidgetStateSnapshot Relayout(bool save, WidgetSettings? draft = null)
    {
        EnsureDisplayService();
        var widgets = draft ?? GetSettings().DeepClone();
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
        var widgets = GetSettings().DeepClone();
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
        var widgets = GetSettings().DeepClone();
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
}

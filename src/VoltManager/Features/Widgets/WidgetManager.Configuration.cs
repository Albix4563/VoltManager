using System.Windows;
using Microsoft.Web.WebView2.Core;
using VoltManager.Bridge;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;

namespace VoltManager.Services;

public sealed partial class WidgetManager
{
    public WidgetStateSnapshot GetSnapshot()
    {
        EnsureDisplayService();
        return BuildSnapshotFromCurrent();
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
}

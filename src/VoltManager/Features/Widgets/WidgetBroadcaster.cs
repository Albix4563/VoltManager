using System.Windows;
using Microsoft.Web.WebView2.Core;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.WebView;

namespace VoltManager.Features.Widgets;

public sealed partial class WidgetManager
{
    private void OnSettingsChanged(AppSettings settings) => _ = DispatchNotificationAsync(() =>
    {
        if (_disposing) return;
        PushTheme();
        PushFont();
        PushAnimationLevel();
        PushAppearance();
    });

    private void OnThemeChanged(AppThemeColor theme) => _ = DispatchNotificationAsync(() =>
    {
        if (_disposing) return;
        PushTheme();
    });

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
        var data = new { font = _settings.ReadSnapshot.Font };
        foreach (var window in _windows.Values.ToList())
            window.PushEvent(BridgeEventNames.FontChanged, data);
    }

    internal void PushAnimationLevel()
    {
        var data = new { level = _settings.ReadSnapshot.AnimationLevel };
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
        _ = DispatchNotificationAsync(() =>
        {
            if (_disposing) return;
            foreach (var window in _windows.Values) window.PushResourceProfile(state);
        });
    }
}

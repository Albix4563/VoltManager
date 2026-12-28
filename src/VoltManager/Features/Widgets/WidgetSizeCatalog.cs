using System.Windows;
using VoltManager.Models;

namespace VoltManager.Features.Widgets;

internal static class WidgetSizeCatalog
{
    public static Size GetWidgetSize(string type, string size = "medium") => (type, WidgetSettings.NormalizeSize(type, size)) switch
    {
        ("usage", "mini") => new Size(220, 118),
        ("usage", "medium") => new Size(300, 220),
        ("usage", "large") => new Size(390, 285),
        ("power", "mini") => new Size(220, 118),
        ("power", "medium") => new Size(300, 230),
        ("power", "large") => new Size(390, 300),
        ("plans", "mini") => new Size(280, 96),
        ("plans", "medium") => new Size(340, 150),
        ("plans", "large") => new Size(420, 190),
        ("actions", "mini") => new Size(240, 96),
        ("actions", "medium") => new Size(320, 200),
        ("actions", "large") => new Size(400, 250),
        ("brightness", "mini") => new Size(220, 96),
        ("brightness", "medium") => new Size(280, 140),
        ("brightness", "large") => new Size(360, 170),
        (_, "mini") => new Size(180, 96),
        (_, "large") => new Size(340, 200),
        _ => new Size(260, 150),
    };

    public static Size GetWidgetSize(WidgetItem item) => GetWidgetSize(item.Type, item.Size);
}

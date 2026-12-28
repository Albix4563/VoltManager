using System.Windows;
using VoltManager.Models;

namespace VoltManager.Services;

internal static class WidgetSizeCatalog
{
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
}

using System.Text.Json.Serialization;

namespace VoltManager.Models;

public class WidgetAppearance
{
    internal WidgetAppearance DeepClone() => (WidgetAppearance)MemberwiseClone();

    public static readonly string[] Materials = ["solid", "acrylic", "transparent"];
    public static readonly string[] Tints = ["theme", "midnight", "graphite", "aurora", "ember", "neutral"];
    public static readonly string[] Gradients = ["vertical", "diagonal", "radial", "flat"];

    [JsonPropertyName("material")] public string Material { get; set; } = "solid";
    [JsonPropertyName("tint")] public string Tint { get; set; } = "theme";
    [JsonPropertyName("gradient")] public string Gradient { get; set; } = "vertical";
    [JsonPropertyName("intensity")] public int Intensity { get; set; } = 60;

    public void Normalize()
    {
        Material = NormalizeMaterial(Material);
        Tint = NormalizeTint(Tint);
        Gradient = NormalizeGradient(Gradient);
        Intensity = Math.Clamp(Intensity, 0, 100);
    }

    public WidgetAppearance CloneNormalized()
    {
        var copy = new WidgetAppearance
        {
            Material = Material,
            Tint = Tint,
            Gradient = Gradient,
            Intensity = Intensity,
        };
        copy.Normalize();
        return copy;
    }

    public bool ValueEquals(WidgetAppearance? other)
    {
        if (other is null) return false;
        var left = CloneNormalized();
        var right = other.CloneNormalized();
        return string.Equals(left.Material, right.Material, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.Tint, right.Tint, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.Gradient, right.Gradient, StringComparison.OrdinalIgnoreCase)
            && left.Intensity == right.Intensity;
    }

    public static string NormalizeMaterial(string? value)
        => Materials.FirstOrDefault(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase)) ?? "solid";

    public static string NormalizeTint(string? value)
        => Tints.FirstOrDefault(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase)) ?? "theme";

    public static string NormalizeGradient(string? value)
        => Gradients.FirstOrDefault(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase)) ?? "vertical";
}

public class WidgetItem
{
    internal WidgetItem DeepClone()
    {
        var copy = (WidgetItem)MemberwiseClone();
        copy.Appearance = Appearance?.DeepClone();
        return copy;
    }

    [JsonPropertyName("type")] public string Type { get; set; } = "";
    // Off until the user (or installer) explicitly enables a widget type.
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("pinned")] public bool Pinned { get; set; } = false;
    [JsonPropertyName("size")] public string Size { get; set; } = "medium";
    [JsonPropertyName("x")] public double? X { get; set; }
    [JsonPropertyName("y")] public double? Y { get; set; }
    [JsonPropertyName("monitorId")] public string? MonitorId { get; set; }
    [JsonPropertyName("monitorName")] public string? MonitorName { get; set; }
    [JsonPropertyName("monitorNumber")] public int? MonitorNumber { get; set; }
    // null = legacy item not yet migrated to anchor/offset placement.
    [JsonPropertyName("anchor")] public string? Anchor { get; set; }
    [JsonPropertyName("offsetX")] public double OffsetX { get; set; }
    [JsonPropertyName("offsetY")] public double OffsetY { get; set; }
    [JsonPropertyName("appearance")] public WidgetAppearance? Appearance { get; set; }
}

public class WidgetSettings
{
    internal WidgetSettings DeepClone()
    {
        var copy = (WidgetSettings)MemberwiseClone();
        copy.Appearance = Appearance?.DeepClone()!;
        copy.Items = Items?.ConvertAll(static item => item?.DeepClone()!)!;
        return copy;
    }

    public static readonly string[] Types =
    [
        "usage", "power", "plans", "actions", "brightness",
    ];
    public static readonly string[] Sizes = ["mini", "medium", "large"];
    public static readonly string[] Anchors =
    [
        "topLeft", "topCenter", "topRight",
        "middleLeft", "center", "middleRight",
        "bottomLeft", "bottomCenter", "bottomRight",
    ];

    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("appearance")] public WidgetAppearance Appearance { get; set; } = new();
    [JsonPropertyName("items")] public List<WidgetItem> Items { get; set; } = DefaultItems();

    public static List<WidgetItem> DefaultItems() => Types.Select(t => new WidgetItem { Type = t }).ToList();

    public static bool IsKnownType(string? type)
        => Types.Contains(type ?? "", StringComparer.OrdinalIgnoreCase);

    public static bool IsKnownAnchor(string? anchor)
        => Anchors.Contains(anchor ?? "", StringComparer.OrdinalIgnoreCase);

    public static string NormalizeSize(string? size)
        => Sizes.FirstOrDefault(s => string.Equals(s, size, StringComparison.OrdinalIgnoreCase)) ?? "medium";

    public static string NormalizeSize(string? type, string? size)
        => Sizes.FirstOrDefault(s => string.Equals(s, size, StringComparison.OrdinalIgnoreCase)) ?? "medium";

    public static string NormalizeAnchor(string? anchor)
        => Anchors.FirstOrDefault(a => string.Equals(a, anchor, StringComparison.OrdinalIgnoreCase)) ?? "topRight";

    public void Normalize()
    {
        Appearance ??= new WidgetAppearance();
        Appearance.Normalize();
        Items ??= new List<WidgetItem>();

        var byType = new Dictionary<string, WidgetItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items)
        {
            if (item == null || !IsKnownType(item.Type)) continue;
            item.Type = Types.First(t => string.Equals(t, item.Type, StringComparison.OrdinalIgnoreCase));
            item.Size = NormalizeSize(item.Type, item.Size);
            if (double.IsNaN(item.X ?? 0) || double.IsInfinity(item.X ?? 0)) item.X = null;
            if (double.IsNaN(item.Y ?? 0) || double.IsInfinity(item.Y ?? 0)) item.Y = null;
            if (item.Anchor != null) item.Anchor = NormalizeAnchor(item.Anchor);
            if (!double.IsFinite(item.OffsetX)) item.OffsetX = 0;
            if (!double.IsFinite(item.OffsetY)) item.OffsetY = 0;
            if (item.MonitorNumber is <= 0) item.MonitorNumber = null;
            item.MonitorId = string.IsNullOrWhiteSpace(item.MonitorId) ? null : item.MonitorId.Trim();
            item.MonitorName = string.IsNullOrWhiteSpace(item.MonitorName) ? null : item.MonitorName.Trim();
            item.Appearance?.Normalize();
            byType.TryAdd(item.Type, item);
        }

        Items = Types.Select(t => byType.TryGetValue(t, out var item)
            ? item
            : new WidgetItem { Type = t }).ToList();
    }

    public WidgetItem GetOrAdd(string type)
    {
        Normalize();
        var item = Items.FirstOrDefault(i => string.Equals(i.Type, type, StringComparison.OrdinalIgnoreCase));
        if (item != null) return item;

        item = new WidgetItem { Type = type };
        Items.Add(item);
        Normalize();
        return Items.First(i => string.Equals(i.Type, type, StringComparison.OrdinalIgnoreCase));
    }

    public WidgetAppearance ResolveAppearance(WidgetItem item)
        => (item.Appearance ?? Appearance ?? new WidgetAppearance()).CloneNormalized();
}

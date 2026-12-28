using System.Text.Json;
using System.Windows;
using VoltManager.Models;
using VoltManager.Features.Settings;
using VoltManager.Features.SystemTools;
using VoltManager.Features.Widgets;

namespace VoltManager.Tests;

public sealed class WidgetCustomizationTests
{
    [Fact]
    public void WidgetAppearance_normalizes_unknown_values_and_clamps_intensity()
    {
        var appearance = new WidgetAppearance
        {
            Material = "glass",
            Tint = "invalid",
            Gradient = "sideways",
            Intensity = 240,
        };

        appearance.Normalize();

        Assert.Equal("solid", appearance.Material);
        Assert.Equal("theme", appearance.Tint);
        Assert.Equal("vertical", appearance.Gradient);
        Assert.Equal(100, appearance.Intensity);
    }

    [Fact]
    public void WidgetAppearance_value_equality_compares_normalized_values()
    {
        var left = new WidgetAppearance { Material = "ACRYLIC", Tint = "Graphite", Gradient = "RADIAL", Intensity = 42 };
        var right = new WidgetAppearance { Material = "acrylic", Tint = "graphite", Gradient = "radial", Intensity = 42 };
        var different = right.CloneNormalized();
        different.Intensity = 43;

        Assert.True(left.ValueEquals(right));
        Assert.False(left.ValueEquals(different));
        Assert.False(left.ValueEquals(null));
    }

    [Fact]
    public void Legacy_widget_json_without_appearance_keeps_classic_defaults()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(
            """{"widgets":{"enabled":true,"items":[{"type":"power","enabled":true,"size":"medium"}]}}""")!;

        settings.Widgets.Normalize();

        Assert.Equal("solid", settings.Widgets.Appearance.Material);
        Assert.Equal("theme", settings.Widgets.Appearance.Tint);
        Assert.Equal("vertical", settings.Widgets.Appearance.Gradient);
        Assert.Equal(60, settings.Widgets.Appearance.Intensity);
        Assert.Null(settings.Widgets.Items.Single(x => x.Type == "power").Appearance);
    }

    [Fact]
    public void Legacy_settings_drop_all_removed_widgets_and_launcher_properties()
    {
        const string legacy = """
            {
                "unknownRemovedFlag": true,
                "language": "en",
                "closeToTray": false,
                "launcher": {
                    "customApps": [ { "id": "custom-1", "path": "D:\\Games\\tool.exe", "category": "games" } ],
                    "hiddenIds": [ "steam" ]
                },
                "widgets": {
                    "enabled": true,
                    "items": [
                        { "type": "clock", "enabled": true, "size": "large" },
                        { "type": "calendar", "enabled": true, "size": "medium" },
                        { "type": "processes", "enabled": true, "size": "mini" },
                        { "type": "memory", "enabled": true, "size": "medium" },
                        { "type": "launcher", "enabled": true, "size": "large", "orientation": "vertical", "height": 500 },
                        { "type": "apps", "enabled": true, "size": "mini", "orientation": "horizontal", "width": 400 },
                        { "type": "power", "enabled": true, "size": "large" },
                        { "type": "usage", "enabled": true, "size": "mini" }
                    ]
                }
            }
            """;

        var settings = Assert.IsType<AppSettings>(JsonSerializer.Deserialize<AppSettings>(legacy));
        settings.Widgets.Normalize();

        Assert.Equal("en", settings.Language);
        Assert.False(settings.CloseToTray);
        Assert.True(settings.Widgets.Enabled);
        foreach (string removed in new[] { "clock", "calendar", "processes", "memory", "launcher", "apps" })
            Assert.DoesNotContain(settings.Widgets.Items, item => item.Type == removed);
        Assert.True(settings.Widgets.Items.Single(item => item.Type == "power").Enabled);
        Assert.Equal("large", settings.Widgets.Items.Single(item => item.Type == "power").Size);
        Assert.True(settings.Widgets.Items.Single(item => item.Type == "usage").Enabled);
        Assert.Equal("mini", settings.Widgets.Items.Single(item => item.Type == "usage").Size);
        Assert.Equal(WidgetSettings.Types.Length, settings.Widgets.Items.Count);
    }

    [Fact]
    public void WidgetLayout_clamps_oversized_widgets_to_monitor_work_area_margin()
    {
        var display = new DisplayInfo(
            "display-1", 1, "Display 1",
            new PixelRect(0, 0, 500, 300),
            1, 1, true);
        var placements = WidgetLayout.Calculate(
            [new LayoutRequest("power", "display-1", "topLeft", 0, 0, new Size(2000, 1200))],
            new DisplaySnapshot([display], true));

        var bounds = Assert.Single(placements).FinalBounds;
        Assert.Equal(500 - WidgetLayout.MarginDip * 2, bounds.Width);
        Assert.Equal(300 - WidgetLayout.MarginDip * 2, bounds.Height);
        Assert.True(bounds.X >= display.WorkArea.X);
        Assert.True(bounds.Y >= display.WorkArea.Y);
        Assert.True(bounds.Right <= display.WorkArea.Right);
        Assert.True(bounds.Bottom <= display.WorkArea.Bottom);
    }

    [Fact]
    public void Loading_legacy_settings_discards_only_retired_features()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "voltmanager-upgrade-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            string path = System.IO.Path.Combine(dir, "settings.json");
            const string original = """
                {"themeColor":"blue","language":"es","closeToTray":false,"thermalGuard":{"enabled":true},
                 "idlePowerGuard":{"enabled":true,"idleMinutes":17},"widgets":{"enabled":true,"items":[
                 {"type":"temps","enabled":true},{"type":"cpuTemp","enabled":true},
                 {"type":"usage","enabled":true,"pinned":true,"size":"large"}]}}
                """;
            System.IO.File.WriteAllText(path, original);
            var service = new SettingsService(path);
            var saved = service.Current;
            Assert.Equal(original, System.IO.File.ReadAllText(path)); // No destructive migration on opening.
            Assert.Equal("es", saved.Language);
            Assert.False(saved.CloseToTray);
            var usage = Assert.Single(saved.Widgets.Items, item => item.Type == "usage");
            Assert.True(usage.Enabled && usage.Pinned);
            Assert.Equal("large", usage.Size);
            Assert.DoesNotContain(saved.Widgets.Items, item => item.Type == "temps" || item.Type == "cpuTemp");
            service.Save();
            using var json = JsonDocument.Parse(System.IO.File.ReadAllText(path));
            Assert.False(json.RootElement.TryGetProperty("thermalGuard", out _));
            Assert.False(json.RootElement.TryGetProperty("idlePowerGuard", out _));
            Assert.Equal("es", json.RootElement.GetProperty("language").GetString());
        }
        finally { System.IO.Directory.Delete(dir, true); }
    }

    [Fact]
    public void Legacy_widgets_do_not_reappear_or_change_other_widget_settings()
    {
        var settings = new WidgetSettings
        {
            Enabled = true,
            Items = [
                new WidgetItem { Type = "temps", Enabled = true },
                new WidgetItem { Type = "cpuTemp", Enabled = true },
                new WidgetItem { Type = "usage", Enabled = true, Pinned = true, Size = "large" },
            ],
        };
        settings.Normalize();
        var remaining = Assert.Single(settings.Items.Where(i => i.Enabled));
        Assert.Equal("usage", remaining.Type);
        Assert.True(remaining.Pinned);
        Assert.Equal("large", remaining.Size);
        Assert.DoesNotContain(settings.Items, i => i.Type is "temps" or "cpuTemp");
    }
}

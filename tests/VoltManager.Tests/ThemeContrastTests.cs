using System.IO;
using System.Windows.Media;
using VoltManager.Models;
using VoltManager.Services;

namespace VoltManager.Tests;

public class ThemeContrastTests
{
    private const double MinimumTextContrast = 4.5;

    [Fact]
    public void Tray_menu_uses_complete_native_style_instead_of_partial_theme_overrides()
    {
        string appXaml = LocateAppXaml();

        Assert.DoesNotContain("<Style TargetType=\"{x:Type ContextMenu}\">", appXaml);
        Assert.DoesNotContain("<Style TargetType=\"{x:Type MenuItem}\">", appXaml);
        Assert.DoesNotContain("<Style TargetType=\"{x:Type Separator}\">", appXaml);
    }

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Both_fixed_palettes_meet_AA_for_text_buttons_and_links(string mode)
    {
        var p = ThemeService.ForMode(mode).Palette;
        Color ColorOf(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        foreach (var surface in new[] { p.Background, p.Surface, p.SurfaceElevated })
            foreach (var ink in new[] { p.Text, p.MutedText, p.Secondary })
                AssertContrast(mode, "Surface/foreground", ColorOf(surface), ColorOf(ink));
        AssertContrast(mode, "Primary/button text", ColorOf(p.Primary), ColorOf(p.OnPrimary));
        AssertContrast(mode, "Hover/button text", ColorOf(p.Hover), ColorOf(p.OnPrimary));
        Assert.Equal("#3B82F6", p.Primary);
    }

    [Fact]
    public void Both_native_modes_notify_once_even_though_the_blue_accent_is_unchanged()
    {
        var theme = new ThemeService();
        int events = 0;
        theme.ThemeChanged += () => events++;
        theme.SetMode("light");
        theme.SetMode("light");
        Assert.Equal("#FFFFFF", theme.GetWebTheme().Palette.Background);
        theme.SetMode("dark");
        Assert.Equal("#080A0F", theme.GetWebTheme().Palette.Background);
        Assert.Equal(2, events);
    }

    [Theory]
    [InlineData("#abc", "#AABBCC")]
    [InlineData(" #123456 ", "#123456")]
    [InlineData("#F008", "#8D080F")]
    public void Custom_theme_color_is_normalized_to_opaque_rrggbb(string input, string expected)
    {
        Assert.True(ThemeService.TryNormalizeCustomColor(input, out string normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("#12")]
    [InlineData("#12345")]
    [InlineData("#GGG")]
    [InlineData("rgb(1,2,3)")]
    public void Invalid_custom_theme_color_is_rejected(string input)
    {
        Assert.False(ThemeService.TryNormalizeCustomColor(input, out _));
    }

    [Fact]
    public void Web_theme_bridges_legacy_material_tokens_to_the_active_palette()
    {
        string css = LocateWebAsset("css", "theme-colors.css");

        string[] expectedMappings =
        {
            "--md-sys-color-background: var(--vm-bg);",
            "--md-sys-color-surface: var(--vm-surface);",
            "--md-sys-color-surface-container-low: var(--vm-surface-low);",
            "--md-sys-color-surface-container-high: var(--vm-surface-high);",
            "--md-sys-color-on-surface: var(--vm-text);",
            "--md-sys-color-on-surface-variant: var(--vm-muted);",
            "--md-sys-color-outline: var(--vm-border);",
            "--md-sys-color-secondary-container: var(--vm-accent);",
            "--md-sys-color-on-secondary-container: var(--vm-on-accent);",
        };

        foreach (string mapping in expectedMappings)
            Assert.Contains(mapping, css);
    }

    [Fact]
    public void Theme_css_owns_every_known_legacy_blue_surface()
    {
        string css = LocateWebAsset("css", "theme-colors.css");

        // These selectors cover the reorganized navigation shown in the reported
        // regression plus legacy/dynamic surfaces that previously kept navy/cyan
        // fills after switching away from the Blue theme.
        string[] expectedSelectors =
        {
            ".segmented-control-bg {",
            ".toggle-label-large {",
            ".mini-toggle {",
            ".desktop-widget {",
            ".startup-summary-card {",
            ".startup-card {",
            ".app-profile-panel {",
            "#power-plan-conflict-toast {",
            ".adv-col-dc {",
            ".processes-card {",
            ".process-row {",
            ".process-rank {",
            ".process-meter {",
            "#update-status.ok {",
            "#lang-select,",
            "#appearance-mode,",
            "#welcome-lang-select {",
        };

        foreach (string selector in expectedSelectors)
            Assert.Contains(selector, css);
    }

    [Fact]
    public void Sub_navigation_surfaces_resolve_through_theme_owned_variables()
    {
        string theme = LocateWebAsset("css", "theme-colors.css");
        string redesign = LocateWebAsset("css", "redesign.css");
        string reorganization = LocateWebAsset("css", "ui-reorganization.css");

        // The sub-navigations read palette-derived variables defined by the theme
        // instead of being re-coloured by !important overrides.
        foreach (string variable in new[]
                 {
                     "--vm-control-shell-bg:", "--vm-control-shell-border:",
                     "--vm-pm-subnav-bg:", "--vm-pm-subnav-border:",
                     "--vm-control-active-bg:", "--vm-control-active-border:",
                 })
            Assert.Contains(variable, theme);

        Assert.Matches(@"\.vm-subnav \{[^}]*background: var\(--vm-control-shell-bg\)", reorganization);
        Assert.Matches(@"\.pm-subnav\{[^}]*background: var\(--vm-pm-subnav-bg\)", redesign);
        Assert.Matches(@"\.pm-seg\.active\{[^}]*background: var\(--vm-control-active-bg\)", redesign);
    }

    [Fact]
    public void Widget_power_plan_override_does_not_use_prototype_navy_surfaces()
    {
        string css = LocateWebAsset("css", "widget-plan-override.css");

        Assert.Contains("var(--vm-bg)", css);
        Assert.Contains("var(--vm-surface-high)", css);
        Assert.Contains("var(--vm-surface)", css);
        Assert.DoesNotContain("rgba(34, 50, 86", css);
        Assert.DoesNotContain("rgba(14, 26, 46", css);
        Assert.DoesNotContain("rgba(5, 12, 24", css);
    }

    private static void AssertContrast(
        string theme,
        string pair,
        Color background,
        Color foreground)
    {
        double ratio = ContrastRatio(background, foreground);
        Assert.True(
            ratio >= MinimumTextContrast,
            $"{theme}: contrasto {ratio:F2}:1 per {pair}; minimo richiesto {MinimumTextContrast:F1}:1");
    }

    private static string LocateAppXaml()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null)
        {
            string candidate = Path.Combine(directory, "src", "VoltManager", "App.xaml");
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new FileNotFoundException("Could not locate src/VoltManager/App.xaml");
    }

    private static string LocateWebAsset(params string[] pathParts)
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null)
        {
            string candidate = Path.Combine(
                new[] { directory, "src", "VoltManager", "wwwroot" }.Concat(pathParts).ToArray());
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new FileNotFoundException(
            "Could not locate src/VoltManager/wwwroot/" + string.Join('/', pathParts));
    }

    private static double ContrastRatio(Color first, Color second)
    {
        double lighter = Math.Max(Luminance(first), Luminance(second));
        double darker = Math.Min(Luminance(first), Luminance(second));
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double Luminance(Color color)
        => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

    private static double Linear(byte channel)
    {
        double value = channel / 255d;
        return value <= 0.04045
            ? value / 12.92
            : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}

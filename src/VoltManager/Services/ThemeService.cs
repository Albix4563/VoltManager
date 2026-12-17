using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace VoltManager.Services;

public sealed record ThemeWebPalette(
    [property: JsonPropertyName("background")] string Background,
    [property: JsonPropertyName("surface")] string Surface,
    [property: JsonPropertyName("surfaceElevated")] string SurfaceElevated,
    [property: JsonPropertyName("primary")] string Primary,
    [property: JsonPropertyName("secondary")] string Secondary,
    [property: JsonPropertyName("hover")] string Hover,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("mutedText")] string MutedText,
    [property: JsonPropertyName("border")] string Border,
    [property: JsonPropertyName("onPrimary")] string OnPrimary);

public sealed record ThemeWebState(
    [property: JsonPropertyName("appearanceMode")] string AppearanceMode,
    [property: JsonPropertyName("palette")] ThemeWebPalette Palette);

/// The updater and WPF use the same fixed colors as the WebView's CSS tokens.
public sealed class ThemeService
{
    private static readonly ThemeWebState Dark = new("dark", new(
        "#080A0F", "#11151B", "#1C222B", "#3B82F6", "#93C5FD",
        "#60A5FA", "#F4F7FB", "#B6C0CF", "#38424F", "#08111E"));
    private static readonly ThemeWebState Light = new("light", new(
        "#FFFFFF", "#FFFFFF", "#F1F4F8", "#3B82F6", "#174EAF",
        "#60A5FA", "#151C26", "#475568", "#C4CEDA", "#08111E"));

    public ThemeService(string? mode = null)
    {
        State = ForMode(mode);
        ApplyResources(State.Palette);
    }

    private ThemeWebState State { get; set; }
    public string Mode => State.AppearanceMode;
    public ThemeWebState GetWebTheme() => State;
    public static ThemeWebState ForMode(string? mode) => mode == "light" ? Light : Dark;
    public Color Background => ParseHexColor(State.Palette.Background);
    public event Action? ThemeChanged;

    public void SetMode(string? mode)
    {
        var next = ForMode(mode);
        if (ReferenceEquals(State, next)) return;
        State = next;
        ApplyResources(next.Palette);
        ThemeChanged?.Invoke();
    }

    // Only for reading old exported settings. Never used to render a surface.
    public static bool TryNormalizeCustomColor(string? value, out string normalized)
    {
        normalized = string.Empty;
        string input = (value ?? string.Empty).Trim();
        if (input.Length is not (4 or 5 or 7) || input[0] != '#')
            return false;

        ReadOnlySpan<char> hex = input.AsSpan(1);
        foreach (char c in hex)
        {
            if (!Uri.IsHexDigit(c))
                return false;
        }

        byte r;
        byte g;
        byte b;
        byte a = 255;
        if (hex.Length is 3 or 4)
        {
            r = ExpandNibble(hex[0]);
            g = ExpandNibble(hex[1]);
            b = ExpandNibble(hex[2]);
            if (hex.Length == 4)
                a = ExpandNibble(hex[3]);
        }
        else
        {
            r = Convert.ToByte(input.Substring(1, 2), 16);
            g = Convert.ToByte(input.Substring(3, 2), 16);
            b = Convert.ToByte(input.Substring(5, 2), 16);
        }

        if (a < 255)
        {
            // Preserve the legacy export codec (#0B1120), not the active palette.
            r = CompositeChannel(r, 11, a);
            g = CompositeChannel(g, 17, a);
            b = CompositeChannel(b, 32, a);
        }

        normalized = $"#{r:X2}{g:X2}{b:X2}";
        return true;
    }

    private static byte ExpandNibble(char value)
    {
        int nibble = value <= '9'
            ? value - '0'
            : char.ToUpperInvariant(value) - 'A' + 10;
        return (byte)(nibble * 17);
    }

    private static byte CompositeChannel(byte foreground, byte background, byte alpha)
    {
        double weight = alpha / 255d;
        return (byte)Math.Round(
            foreground * weight + background * (1d - weight),
            MidpointRounding.AwayFromZero);
    }

    private static Color ParseHexColor(string hex) => Color.FromRgb(
        Convert.ToByte(hex.Substring(1, 2), 16),
        Convert.ToByte(hex.Substring(3, 2), 16),
        Convert.ToByte(hex.Substring(5, 2), 16));

    private static void ApplyResources(ThemeWebPalette p)
    {
        if (Application.Current?.Resources is not { } resources) return;
        void Set(string name, string hex) => resources[name] = CreateBrush(ParseHexColor(hex));
        Set("ThemeBackgroundBrush", p.Background);
        Set("ThemeSurfaceBrush", p.Surface);
        Set("ThemeSurfaceElevatedBrush", p.SurfaceElevated);
        Set("ThemePrimaryBrush", p.Primary);
        Set("ThemeSecondaryBrush", p.Secondary);
        Set("ThemeHoverBrush", p.Hover);
        Set("ThemeTextBrush", p.Text);
        Set("ThemeMutedTextBrush", p.MutedText);
        Set("ThemeBorderBrush", p.Border);
        Set("ThemeOnPrimaryBrush", p.OnPrimary);
    }

    private static SolidColorBrush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

}

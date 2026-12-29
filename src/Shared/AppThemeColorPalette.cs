namespace VoltManager.Models
{
    public sealed class AppThemeColorPaletteDefinition
    {
        internal AppThemeColorPaletteDefinition(
            AppThemeColor themeColor,
            string key,
            string background,
            string surface,
            string surfaceElevated,
            string primary,
            string secondary,
            string hover,
            string text,
            string mutedText,
            string border,
            string onPrimary,
            bool isLight)
        {
            ThemeColor = themeColor;
            Key = key;
            Background = background;
            Surface = surface;
            SurfaceElevated = surfaceElevated;
            Primary = primary;
            Secondary = secondary;
            Hover = hover;
            Text = text;
            MutedText = mutedText;
            Border = border;
            OnPrimary = onPrimary;
            IsLight = isLight;
        }

        public AppThemeColor ThemeColor { get; }
        public string Key { get; }
        public string Background { get; }
        public string Surface { get; }
        public string SurfaceElevated { get; }
        public string Primary { get; }
        public string Secondary { get; }
        public string Hover { get; }
        public string Text { get; }
        public string MutedText { get; }
        public string Border { get; }
        public string OnPrimary { get; }
        public bool IsLight { get; }
    }

    public static class AppThemeColorPalette
    {
        private static readonly AppThemeColorPaletteDefinition Blue =
            new AppThemeColorPaletteDefinition(
                AppThemeColor.Blue,
                "blue",
                background: "#0B1220",
                surface: "#111B2E",
                surfaceElevated: "#1A2742",
                primary: "#2563EB",
                secondary: "#60A5FA",
                hover: "#1D4ED8",
                text: "#F2F5FA",
                mutedText: "#B0C0D8",
                border: "#253759",
                onPrimary: "#FFFFFF",
                isLight: false);

        private static readonly AppThemeColorPaletteDefinition Black =
            new AppThemeColorPaletteDefinition(
                AppThemeColor.Black,
                "black",
                background: "#0A0B0E",
                surface: "#121418",
                surfaceElevated: "#1B1E24",
                primary: "#2563EB",
                secondary: "#60A5FA",
                hover: "#1D4ED8",
                text: "#F4F5F7",
                mutedText: "#B0B6C2",
                border: "#2A2E37",
                onPrimary: "#FFFFFF",
                isLight: false);

        private static readonly AppThemeColorPaletteDefinition White =
            new AppThemeColorPaletteDefinition(
                AppThemeColor.White,
                "white",
                background: "#F4F6F9",
                surface: "#FFFFFF",
                surfaceElevated: "#EBF0F6",
                primary: "#2563EB",
                secondary: "#1D4ED8",
                hover: "#1D4ED8",
                text: "#0F172A",
                mutedText: "#475569",
                border: "#CBD5E1",
                onPrimary: "#FFFFFF",
                isLight: true);

        public static bool TryParseKey(string value, out AppThemeColor themeColor)
        {
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "blue":
                    themeColor = AppThemeColor.Blue;
                    return true;
                case "black":
                    themeColor = AppThemeColor.Black;
                    return true;
                case "white":
                    themeColor = AppThemeColor.White;
                    return true;
                default:
                    themeColor = AppThemeColor.Blue;
                    return false;
            }
        }

        public static AppThemeColorPaletteDefinition Get(AppThemeColor themeColor)
        {
            switch (themeColor)
            {
                case AppThemeColor.Black:
                    return Black;
                case AppThemeColor.White:
                    return White;
                default:
                    return Blue;
            }
        }
    }
}

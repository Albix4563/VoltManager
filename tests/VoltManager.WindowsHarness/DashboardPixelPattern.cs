namespace VoltManager.WindowsHarness;

// Only registered, non-personal fixture landmarks: the first two topbar nav items (and 2px underline)
// and the visible view title on Overview and Monitoring. The DOM gate separately requires a real active plan.
// CSS coordinates relative to the hosted WebView client; one layout is pinned throughout a case.
internal readonly record struct DashboardPixelRect(int X, int Y, int Width, int Height);
internal readonly record struct DashboardPixelLayout(DashboardPixelRect Nav, DashboardPixelRect Title, int SlotMax)
{
    internal const int BarBandDip = 5;

    internal static DashboardPixelLayout For(double clientDipWidth)
    {
        // The route strip is centred in the window, so the nav crop is anchored to the client centre.
        // Its width absorbs localized label lengths and excludes the status chips at both edges.
        // SlotMax bounds the first item's underline so the second item's cannot pass for Overview.
        int centre = (int)Math.Round(clientDipWidth / 2);
        if (clientDipWidth <= 720)
            return new(new(centre - 170, 6, 340, 34), new(12, 75, 266, 27), 64);
        return clientDipWidth <= 1120
            ? new(new(centre - 210, 8, 420, 36), new(24, 81, 266, 26), 85)
            : new(new(centre - 380, 8, 420, 36), new(24, 81, 266, 26), 110);
    }
}

internal readonly record struct DashboardRouteLandmarks(double BarLeft, double BarRight, double TitleLeft, double TitleRight);

// Per-cell weighted foreground, not mere presence of an edge. Geometry and colors are reduced in
// memory; no text, captured pixels or images survive scoring or enter diagnostics.
internal sealed class DashboardPixelPattern
{
    private const int Columns = 24, Rows = 12;
    private readonly byte[] _ink = new byte[Columns * Rows];
    internal int Count { get; private set; }
    internal bool Structured { get; private set; }
    internal double InkLeft { get; private set; }
    internal double InkRight { get; private set; }
    internal double BarLeft { get; private set; }
    internal double BarRight { get; private set; }
    internal double BarTop { get; private set; }
    internal double BarBottom { get; private set; }

    internal bool Matches(DashboardPixelPattern other)
    {
        if (!Structured || !other.Structured) return false;
        int common = 0, union = 0;
        for (int i = 0; i < _ink.Length; ++i)
        {
            common += Math.Min(_ink[i], other._ink[i]);
            union += Math.Max(_ink[i], other._ink[i]);
        }
        // Bidirectional registration: excessive or displaced texture is a mismatch too.
        return union != 0 && common * 100 >= 80 * union;
    }

    internal static DashboardPixelPattern Read(ReadOnlySpan<int> pixels, int width, int height, int barBand = 0)
    {
        var result = new DashboardPixelPattern();
        if (width < Columns || height < Rows || pixels.Length != checked(width * height) || (uint)barBand > height) return result;
        Span<int> weight = stackalloc int[Columns * Rows], sizes = stackalloc int[Columns * Rows];
        weight.Clear(); sizes.Clear();
        int bright = 0, edges = 0, xMin = width, xMax = -1;
        int bandStart = barBand > 0 ? height - barBand : height;
        int barFirstRow = height, barLastRow = -1, barRowCount = 0;
        int barWidestFirst = width, barWidestLast = -1, barWidestCount = 0, barMinCount = int.MaxValue;
        bool barValid = true;
        static int Light(int rgb) => (((rgb >> 16) & 255) + 2 * ((rgb >> 8) & 255) + (rgb & 255)) / 4;
        for (int y = 0; y < height; y++)
        {
            int row = y * Rows / height * Columns;
            int blueFirst = width, blueLast = -1, blueCount = 0;
            for (int x = 0, i = y * width; x < width; x++, i++)
            {
                int rgb = pixels[i], light = Light(rgb), cell = row + x * Columns / width;
                sizes[cell]++;
                weight[cell] += Math.Clamp((light - 80) * 2, 0, 255);
                if (light >= 110) { bright++; xMin = Math.Min(xMin, x); xMax = Math.Max(xMax, x); }
                if ((x > 0 && Math.Abs(light - Light(pixels[i - 1])) >= 28) ||
                    (y > 0 && Math.Abs(light - Light(pixels[i - width])) >= 28)) edges++;
                if (y < bandStart) continue;
                int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
                if (b < 135 || b - r < 55 || b - g < 22) continue; // Fresh profile's blue active-tab underline.
                blueFirst = Math.Min(blueFirst, x); blueLast = x; blueCount++;
            }
            if (y < bandStart || blueCount == 0) continue;
            // A second blue underline, speckled wallpaper, or clipped thick block cannot pass as one solid bar.
            if (y == bandStart || blueCount < 22 || blueLast - blueFirst + 1 > blueCount + 2)
                barValid = false;
            barFirstRow = Math.Min(barFirstRow, y);
            barLastRow = y;
            barRowCount++;
            barMinCount = Math.Min(barMinCount, blueCount);
            if (blueCount > barWidestCount)
            {
                barWidestCount = blueCount;
                barWidestFirst = blueFirst;
                barWidestLast = blueLast;
            }
        }
        int rows = 0, cols = 0;
        for (int i = 0; i < weight.Length; i++)
        {
            result._ink[i] = (byte)(weight[i] / sizes[i]);
            if (result._ink[i] < 5) continue;
            rows |= 1 << (i / Columns); cols |= 1 << (i % Columns); result.Count++;
        }
        int n = pixels.Length;
        result.Structured = result.Count >= 7 && System.Numerics.BitOperations.PopCount((uint)rows) >= 3 &&
            System.Numerics.BitOperations.PopCount((uint)cols) >= 3 && bright >= n / 240 && bright < n * 35 / 100 &&
            edges >= n / 450 && edges < n * 32 / 100;
        result.InkLeft = xMin / (double)width;
        result.InkRight = (xMax + 1) / (double)width;
        if (barValid && barRowCount > 0 && barLastRow - barFirstRow + 1 == barRowCount && barWidestCount - barMinCount <= 12)
        {
            result.BarLeft = barWidestFirst / (double)width;
            result.BarRight = (barWidestLast + 1) / (double)width;
            result.BarTop = barFirstRow / (double)height;
            result.BarBottom = (barLastRow + 1) / (double)height;
        }
        return result;
    }
}

internal sealed record DashboardClientPattern(DashboardPixelPattern Sidebar, DashboardPixelPattern Content, DashboardPixelLayout Layout)
{
    // Geometry already used for this GDI sample. A differently registered preview is not comparable.
    internal (int Width, int Height, double ScaleX, double ScaleY)? GdiRegistration { get; init; }
    private double BarLeft => Layout.Nav.X + Layout.Nav.Width * Sidebar.BarLeft;
    private double BarRight => Layout.Nav.X + Layout.Nav.Width * Sidebar.BarRight;
    private double BarHeight => Layout.Nav.Height * (Sidebar.BarBottom - Sidebar.BarTop);
    private double Left => Layout.Title.X + Layout.Title.Width * Content.InkLeft;
    private double Right => Layout.Title.X + Layout.Title.Width * Content.InkRight;
    internal bool Structured => Sidebar.Structured && Content.Structured &&
        BarHeight is >= 1.5 and <= 2.6 && BarRight - BarLeft is >= 24 and <= 160 &&
        Left - Layout.Title.X is >= 2 and <= 33 &&
        Right - Left >= 22 && Right < Layout.Title.X + Layout.Title.Width - 2;
    internal bool OverviewSlot => Structured && BarLeft - Layout.Nav.X >= 4 && BarLeft - Layout.Nav.X <= Layout.SlotMax;
    internal bool Matches(DashboardClientPattern other) => Layout == other.Layout && Structured && other.Structured &&
        Math.Abs(BarLeft - other.BarLeft) <= 3 && Math.Abs(BarRight - other.BarRight) <= 3 &&
        Sidebar.Matches(other.Sidebar) && Content.Matches(other.Content);
    // Compare physical ink to layout geometry independently obtained for the geometrically hit-tested
    // selected link underline and its actual visible heading text, not the much wider container.
    internal bool At(DashboardRouteLandmarks target) => Structured &&
        Math.Abs(BarLeft - target.BarLeft) <= 4 && Math.Abs(BarRight - target.BarRight) <= 4 &&
        Math.Abs(Left - target.TitleLeft) <= 6 && Math.Abs(Right - target.TitleRight) <= 6;
    internal bool HardwareChangeFrom(DashboardClientPattern overview, DashboardRouteLandmarks hardware) =>
        Layout == overview.Layout && overview.OverviewSlot && At(hardware) &&
        BarLeft - overview.BarRight is >= 4 and <= 38 && // Includes the centred strip re-flow in every locale.
        !Content.Matches(overview.Content);
    internal string Describe() => FormattableString.Invariant(
        $"nav={Sidebar.Count}/{(Sidebar.Structured ? 1 : 0)} title={Content.Count}/{(Content.Structured ? 1 : 0)} bar=[{BarLeft:F1},{BarRight:F1}] h={BarHeight:F1} ink=[{Left:F1},{Right:F1}] struct={(Structured ? 1 : 0)} ov={(OverviewSlot ? 1 : 0)}");
}

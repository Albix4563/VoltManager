namespace VoltManager.WindowsHarness;

// Only registered, non-personal fixture landmarks: the first two nav rows and the heading text.
// CSS coordinates relative to the hosted WebView client; one layout is pinned throughout a case.
internal readonly record struct DashboardPixelRect(int X, int Y, int Width, int Height);
internal readonly record struct DashboardPixelLayout(DashboardPixelRect Nav, DashboardPixelRect Title)
{
    internal static DashboardPixelLayout For(double clientDipWidth) => clientDipWidth > 900
        ? new(new(1, 122, 143, 123), new(294, 62, 266, 38))
        : new(new(1, 92, 58, 123), new(78, 62, 266, 38));
}

internal readonly record struct DashboardRouteLandmarks(double RowTop, double RowBottom, double TitleLeft, double TitleRight);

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
    internal double RailTop { get; private set; }
    internal double RailBottom { get; private set; }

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

    internal static DashboardPixelPattern Read(ReadOnlySpan<int> pixels, int width, int height, int railColumn = 0)
    {
        var result = new DashboardPixelPattern();
        if (width < Columns || height < Rows || pixels.Length != checked(width * height) || (uint)railColumn >= width) return result;
        Span<int> weight = stackalloc int[Columns * Rows], sizes = stackalloc int[Columns * Rows];
        weight.Clear(); sizes.Clear();
        int bright = 0, edges = 0, xMin = width, xMax = -1;
        int railFirst = height, railLast = -1, railCount = 0;
        static int Light(int rgb) => (((rgb >> 16) & 255) + 2 * ((rgb >> 8) & 255) + (rgb & 255)) / 4;
        for (int y = 0; y < height; y++)
        {
            int row = y * Rows / height * Columns;
            for (int x = 0, i = y * width; x < width; x++, i++)
            {
                int rgb = pixels[i], light = Light(rgb), cell = row + x * Columns / width;
                sizes[cell]++;
                weight[cell] += Math.Clamp((light - 80) * 2, 0, 255);
                if (light >= 110) { bright++; xMin = Math.Min(xMin, x); xMax = Math.Max(xMax, x); }
                if ((x > 0 && Math.Abs(light - Light(pixels[i - 1])) >= 28) ||
                    (y > 0 && Math.Abs(light - Light(pixels[i - width])) >= 28)) edges++;
                if (x != railColumn) continue;
                int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
                if (b < 135 || b-r < 55 || b-g < 22) continue; // Fresh profile's blue selected-row indicator.
                railFirst = Math.Min(railFirst, y); railLast = y; railCount++;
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
        // A second blue stripe or a speckled wallpaper cannot masquerade as one solid selection bar.
        if (railCount >= 10 && railLast - railFirst + 1 <= railCount + 2)
        {
            result.RailTop = railFirst / (double)height;
            result.RailBottom = (railLast + 1) / (double)height;
        }
        return result;
    }
}

internal sealed record DashboardClientPattern(DashboardPixelPattern Sidebar, DashboardPixelPattern Content, DashboardPixelLayout Layout)
{
    // Geometry already used for this GDI sample. A differently registered preview is not comparable.
    internal (int Width, int Height, double ScaleX, double ScaleY)? GdiRegistration { get; init; }
    private double Top => Layout.Nav.Y + Layout.Nav.Height * Sidebar.RailTop;
    private double Bottom => Layout.Nav.Y + Layout.Nav.Height * Sidebar.RailBottom;
    private double Left => Layout.Title.X + Layout.Title.Width * Content.InkLeft;
    private double Right => Layout.Title.X + Layout.Title.Width * Content.InkRight;
    internal bool Structured => Sidebar.Structured && Content.Structured &&
        Bottom - Top is >= 39 and <= 57 && Left - Layout.Title.X is >= 2 and <= 33 &&
        Right - Left >= 22 && Right < Layout.Title.X + Layout.Title.Width - 2;
    internal bool OverviewSlot => Structured && Top - Layout.Nav.Y is >= 4 and <= 28;
    internal bool Matches(DashboardClientPattern other) => Layout == other.Layout && Structured && other.Structured &&
        Math.Abs(Top-other.Top) <= 3 && Math.Abs(Bottom-other.Bottom) <= 3 &&
        Sidebar.Matches(other.Sidebar) && Content.Matches(other.Content);
    // Compare physical ink to layout geometry independently obtained for the geometrically hit-tested
    // selected link and its actual title text, not the much wider H2 container.
    internal bool At(DashboardRouteLandmarks target) => Structured &&
        Math.Abs(Top-target.RowTop) <= 4 && Math.Abs(Bottom-target.RowBottom) <= 4 &&
        Math.Abs(Left-target.TitleLeft) <= 6 && Math.Abs(Right-target.TitleRight) <= 6;
    internal bool HardwareChangeFrom(DashboardClientPattern overview, DashboardRouteLandmarks hardware) =>
        Layout == overview.Layout && overview.OverviewSlot && At(hardware) && Top - overview.Top is >= 42 and <= 65 &&
        !Content.Matches(overview.Content);
}

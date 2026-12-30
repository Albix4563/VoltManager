namespace VoltManager.WindowsHarness;

internal static class DashboardPixelControls
{
    internal static bool Pass()
    {
        var layout = DashboardPixelLayout.For(884);
        static int[] Background(DashboardPixelRect r) => Enumerable.Repeat(0x21252E, r.Width * r.Height).ToArray();
        static void Rect(int[] p, DashboardPixelRect area, int x, int y, int w, int h, int color)
        {
            for (int dy = 0; dy < h; dy++) Array.Fill(p, color, (y + dy) * area.Width + x, w);
        }
        DashboardClientPattern Read(int[] nav, int[] title) => new(
            DashboardPixelPattern.Read(nav, layout.Nav.Width, layout.Nav.Height, DashboardPixelLayout.BarBandDip),
            DashboardPixelPattern.Read(title, layout.Title.Width, layout.Title.Height), layout);
        int[] Nav(bool hardware, int barHeight = 2, int barY = 33, bool split = false)
        {
            var p = Background(layout.Nav);
            Rect(p, layout.Nav, 0, layout.Nav.Height - 1, layout.Nav.Width, 1, 0x2E394B); // Topbar bottom border.
            if (barHeight > 0)
            {
                Rect(p, layout.Nav, hardware ? 54 : 12, barY, 26, barHeight, 0x3B82F6);
                if (split) Rect(p, layout.Nav, 54, barY, 26, barHeight, 0x3B82F6);
            }
            foreach (int x in new[] { 15, 92 })
                for (int dx = 0; dx < 80; dx += 8) Rect(p, layout.Nav, x + dx, 8, 3, 13, 0xD4DBE3);
            return p;
        }
        int[] Title(bool hardware)
        {
            var p = Background(layout.Title);
            int start = hardware ? 11 : 29, end = hardware ? 128 : 153;
            for (int x = start; x < end; x += hardware ? 7 : 10)
            {
                Rect(p, layout.Title, x, 7, 3, 19, 0xF8FAFC);
                Rect(p, layout.Title, x, 6, 5, 3, 0xF8FAFC);
            }
            return p;
        }
        static int[] Texture(DashboardPixelRect r, int tile) => Enumerable.Range(0, r.Width * r.Height)
            .Select(i => ((i % r.Width / tile + i / r.Width / tile) & 1) != 0 ? 0xFFFFFF : 0).ToArray();
        var nav = Nav(false); var title = Title(false);
        var hn = Nav(true); var ht = Title(true);
        var original = Read(nav, title); var changed = Read(hn, ht);
        var hardware = new DashboardRouteLandmarks(layout.Nav.X + 54, layout.Nav.X + 80, 35, 152);
        if (!original.OverviewSlot || !original.Matches(Read(Nav(false), Title(false))) || !changed.HardwareChangeFrom(original, hardware) ||
            original.HardwareChangeFrom(original, hardware) || changed.Matches(original) ||
            Read(hn, title).HardwareChangeFrom(original, hardware) || Read(nav, ht).HardwareChangeFrom(original, hardware) ||
            changed.HardwareChangeFrom(original, hardware with { TitleRight = 130 }) ||
            changed.HardwareChangeFrom(original, hardware with { BarLeft = layout.Nav.X + 64 })) return false;
        // 1px line, 3px+ block, split double underline or bar touching the band edge cannot qualify.
        if (Read(Nav(false, barHeight: 1, barY: 34), title).Structured ||
            Read(Nav(false, barHeight: 3, barY: 32), title).Structured ||
            Read(Nav(false, barHeight: 2, barY: 31), title).Structured ||
            Read(Nav(false, split: true), title).Structured) return false;
        // Both dense checkerboards and broader tiles previously looked just like a populated real window.
        foreach (int tile in new[] { 1, 7, 22 })
            if (Read(Texture(layout.Nav, tile), Texture(layout.Title, tile)).Matches(original) ||
                Read(Texture(layout.Nav, tile), title).Structured || Read(nav, Texture(layout.Title, tile)).Structured) return false;
        var flatNav = Background(layout.Nav); var flatTitle = Background(layout.Title);
        if (Read(flatNav, flatTitle).Structured || Read(nav, flatTitle).Matches(original) ||
            Read(flatNav, title).Matches(original)) return false;
        Rect(flatTitle, layout.Title, 31, 15, 10, 3, 0xD4DBE3); // An unpopulated "--" placeholder.
        Rect(flatTitle, layout.Title, 49, 15, 10, 3, 0xD4DBE3);
        if (Read(nav, flatTitle).Structured) return false;
        flatTitle = Background(layout.Title);
        Rect(flatTitle, layout.Title, 115, 14, 28, 8, 0xD4DBE3); // A lone centered wait label.
        return !Read(nav, flatTitle).Structured && SingleTrayEntry.ControlsPass();
    }
}

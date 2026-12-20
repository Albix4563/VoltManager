namespace VoltManager.WindowsHarness;

internal static class DashboardPixelControls
{
    internal static bool Pass()
    {
        var layout = DashboardPixelLayout.For(1008);
        static int[] Background(DashboardPixelRect r) => Enumerable.Repeat(0x0B1423, r.Width * r.Height).ToArray();
        static void Rect(int[] p, DashboardPixelRect area, int x, int y, int w, int h, int color)
        {
            for (int dy = 0; dy < h; dy++) Array.Fill(p, color, (y + dy) * area.Width + x, w);
        }
        DashboardClientPattern Read(int[] nav, int[] title) => new(
            DashboardPixelPattern.Read(nav, layout.Nav.Width, layout.Nav.Height, 1),
            DashboardPixelPattern.Read(title, layout.Title.Width, layout.Title.Height), layout);
        int[] Nav(bool hardware)
        {
            var p = Background(layout.Nav);
            Rect(p, layout.Nav, 0, hardware ? 67 : 13, 3, 50, 0x3B82F6);
            foreach (int y in new[] {32, 86})
                for (int x = 25; x < 111; x += 8) Rect(p, layout.Nav, x, y, 3, 12, 0xD4DBE3);
            return p;
        }
        int[] Title(bool hardware)
        {
            var p = Background(layout.Title);
            for (int x = 18; x < (hardware ? 162 : 142); x += hardware ? 7 : 10)
            {
                Rect(p, layout.Title, x, hardware ? 12 : 7, 3, 19, 0xF8FAFC);
                Rect(p, layout.Title, x, hardware ? 11 : 6, 5, 3, 0xF8FAFC);
            }
            return p;
        }
        static int[] Texture(DashboardPixelRect r, int tile) => Enumerable.Range(0, r.Width * r.Height)
            .Select(i => ((i % r.Width / tile + i / r.Width / tile) & 1) != 0 ? 0xFFFFFF : 0).ToArray();
        var nav = Nav(false); var title = Title(false);
        var hn = Nav(true); var ht = Title(true);
        var original = Read(nav, title); var changed = Read(hn, ht);
        var hardware = new DashboardRouteLandmarks(189, 239, 312, 457);
        if (!original.OverviewSlot || !original.Matches(Read(Nav(false), Title(false))) || !changed.HardwareChangeFrom(original, hardware) ||
            original.HardwareChangeFrom(original, hardware) || changed.Matches(original) ||
            Read(hn, title).HardwareChangeFrom(original, hardware) || Read(nav, ht).HardwareChangeFrom(original, hardware) ||
            changed.HardwareChangeFrom(original, hardware with { TitleRight = 435 })) return false;
        // Both dense checkerboards and broader tiles previously looked just like a populated real window.
        foreach (int tile in new[] {1, 7, 22})
            if (Read(Texture(layout.Nav, tile), Texture(layout.Title, tile)).Matches(original) ||
                Read(Texture(layout.Nav, tile), title).Structured || Read(nav, Texture(layout.Title, tile)).Structured) return false;
        var flatNav = Background(layout.Nav); var flatTitle = Background(layout.Title);
        if (Read(flatNav, flatTitle).Structured || Read(nav, flatTitle).Matches(original) ||
            Read(flatNav, title).Matches(original)) return false;
        Rect(flatTitle, layout.Title, 115, 16, 28, 8, 0xD4DBE3); // A lone centered wait label.
        return !Read(nav, flatTitle).Structured && SingleTrayEntry.ControlsPass();
    }
}

using System.IO;
using VoltManager.WindowsHarness;

namespace VoltManager.Tests;

public sealed class BoundaryRulesTests
{
    [Theory]
    [InlineData("eligible-mismatch", 4, 4, 0, 0, false)]   // A passive red alone cannot authorize a preview.
    [InlineData("eligible-mismatch", 19, 19, 0, 0, false)]
    [InlineData("eligible-mismatch", 20, 20, 0, 0, true)]
    [InlineData("eligible-mismatch", 21, 21, 0, 0, true)]
    [InlineData("eligible-mismatch", 20, 19, 0, 0, false)]
    [InlineData("eligible-mismatch", 20, 20, 1, 0, false)]
    [InlineData("eligible-mismatch", 20, 20, 0, 1, false)]
    [InlineData("eligible-mismatch", 20, 20, 0, null, false)]
    [InlineData("not-verified", 20, 20, 0, 0, false)]
    [InlineData("match", 20, 20, 0, 0, false)]
    public void ReopenPreviewRequiresAtLeastTwentyEligibleAllZeroMismatchSamples(
        string verdict, int samples, int zeros, int? sidebarMax, int? contentMax, bool expected) =>
        Assert.Equal(expected, BoundaryRules.LatchedZero(verdict, samples, zeros, sidebarMax, contentMax));

    [Fact]
    public void ReopenRequiresItsOwnLoadedGeneration()
    {
        Assert.True(BoundaryRules.SameDocument(7, 7));
        Assert.False(BoundaryRules.SameDocument(7, 8)); // Same URI, same core, different navigation.
        Assert.False(BoundaryRules.SameDocument(null, null));
        Assert.False(BoundaryRules.SameDocument(7, null));
    }

    [Fact]
    public void UsesTheSameRoundingAsScreenAndSubtractsPhysicalViewOriginOnce()
    {
        var g = new BoundaryGeometry(1600, 1200, 0, 5, 1600, 1195, 120, 120, 1000);
        var layout = DashboardPixelLayout.For(1280);
        Assert.True(g.TryMap(layout, out var nav, out var title, out int barBand));
        Assert.Equal(new DashboardPixelRect(195, 5, 335, 45), nav);
        Assert.Equal(new DashboardPixelRect(88, 96, 332, 37), title);
        Assert.Equal(6, barBand);
        Assert.False((g with { ViewY = 25, ViewHeight = 1175 }).TryMap(layout, out _, out _, out _));
        Assert.False((g with { ViewX = 89, ViewWidth = 1511 }).TryMap(layout, out _, out _, out _));
        Assert.False((g with { ZoomMilli = 1100 }).TryMap(layout, out _, out _, out _));
        Assert.False((g with { DpiX = 0 }).TryMap(layout, out _, out _, out _));
        Assert.False(g.TryMap(DashboardPixelLayout.For(500), out _, out _, out _));
        Assert.False((g with { ClientWidth = 5000, ViewWidth = 5000 }).TryMap(layout, out _, out _, out _));
    }

    [Fact]
    public void HeaderRejectsWrongViewSizeUnsupportedMetadataAndTrailingDataBeforeDecode()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMQVDL+DwACFAFmBODefwAAAABJRU5ErkJggg==");
        Assert.True(BoundaryRules.ValidPng(png, 1, 1));
        Assert.False(BoundaryRules.ValidPng(png, 1, 2));
        Assert.False(BoundaryRules.ValidPng(png.AsSpan(0, 40), 1, 1));
        Assert.False(BoundaryRules.ValidPng([..png, (byte)0], 1, 1));
        var metadata = (byte[])png.Clone();
        "iCCP"u8.CopyTo(metadata.AsSpan(37, 4));
        Assert.False(BoundaryRules.ValidPng(metadata, 1, 1));
    }

    [Fact]
    public void TransparentPatchIsUnavailableNotEvenBlankAndOnlyOpaqueFixtureInkCanMatch()
    {
        var layout = DashboardPixelLayout.For(884);
        static int[] Background(DashboardPixelRect r) => Enumerable.Repeat(unchecked((int)0xff21252e), r.Width * r.Height).ToArray();
        var nav = Background(layout.Nav); var title = Background(layout.Title);
        for (int y = 33; y < 35; y++)
            for (int x = 14; x < 112; x++) nav[y * layout.Nav.Width + x] = unchecked((int)0xff3b82f6);
        static void Glyphs(int[] p, DashboardPixelRect r, int x0, int y0)
        {
            for (int y = y0; y < y0 + 19; y++)
                for (int x = x0; x < x0 + 70; x++) if ((x - x0) % 9 < 3) p[y * r.Width + x] = -1;
        }
        Glyphs(nav, layout.Nav, 15, 7); Glyphs(title, layout.Title, 29, 7);
        DashboardClientPattern Read(int[] a, int[] b) => new(
            BoundaryRules.ReadOpaque(a, layout.Nav.Width, layout.Nav.Height, DashboardPixelLayout.BarBandDip)!,
            BoundaryRules.ReadOpaque(b, layout.Title.Width, layout.Title.Height, 0)!, layout);
        var reference = Read(nav, title);
        Assert.True(reference.OverviewSlot);
        Assert.Equal("match", BoundaryRules.Classify(Read(nav, title), reference));
        Assert.Equal("partial", BoundaryRules.Classify(Read(nav, Background(layout.Title)), reference));
        Assert.Equal("zero", BoundaryRules.Classify(Read(Background(layout.Nav), Background(layout.Title)), reference));
        title[0] = 0x00ffffff; // RGB leftovers in a transparent sample certify neither paint nor blankness.
        Assert.Null(BoundaryRules.ReadOpaque(title, layout.Title.Width, layout.Title.Height, 0));
    }

    [Fact]
    public void RejectsNonUnderlineBarsAndAcceptsHorizontalTransitionAcrossBreakpointsAndDpi()
    {
        static int[] Bg(DashboardPixelRect r) => Enumerable.Repeat(unchecked((int)0xff21252e), r.Width * r.Height).ToArray();
        static void Rect(int[] p, int stride, int x, int y, int w, int h, int color)
        {
            for (int dy = 0; dy < h; dy++) Array.Fill(p, color, (y + dy) * stride + x, w);
        }
        static int[] Title(DashboardPixelRect r, int start, int end, int step)
        {
            var p = Bg(r);
            for (int x = start; x < end; x += step)
            {
                Rect(p, r.Width, x, 7, 3, Math.Min(19, r.Height - 9), unchecked((int)0xfff8fafc));
                Rect(p, r.Width, x, 6, 5, 3, unchecked((int)0xfff8fafc));
            }
            return p;
        }
        static int[] Nav(DashboardPixelRect r, bool second, int barH = 2, int barY = -1, bool split = false, double scale = 1.0)
        {
            var p = Bg(r);
            int y = barY >= 0 ? barY : r.Height - (int)Math.Round(1 * scale) - barH;
            int bx = (int)Math.Round((second ? (r.Width <= 250 ? 106 : 134) : (r.Width <= 250 ? 8 : 14)) * scale);
            int bw = (int)Math.Round((second ? (r.Width <= 250 ? 90 : 108) : (r.Width <= 250 ? 80 : 98)) * scale);
            Rect(p, r.Width, 0, r.Height - 1, r.Width, 1, unchecked((int)0xff2e394b));
            Rect(p, r.Width, bx, y, bw, barH, unchecked((int)0xff3b82f6));
            if (split) Rect(p, r.Width, (int)Math.Round(134 * scale), y, (int)Math.Round(40 * scale), barH, unchecked((int)0xff3b82f6));
            foreach (int tx in new[] { 15, 135 })
                for (int dx = 0; dx < 90; dx += 8)
                    Rect(p, r.Width, (int)Math.Round(tx * scale) + dx, (int)Math.Round(8 * scale), 3, (int)Math.Round(13 * scale), unchecked((int)0xffd4dbe3));
            return p;
        }

        // Standard 884x560 layout: accept real 2px underline + transition, reject 1px, 3px, split, clipped.
        var l884 = DashboardPixelLayout.For(884);
        DashboardClientPattern Read884(int[] n, int[] t) => new(
            DashboardPixelPattern.Read(n, l884.Nav.Width, l884.Nav.Height, DashboardPixelLayout.BarBandDip),
            DashboardPixelPattern.Read(t, l884.Title.Width, l884.Title.Height), l884);
        var ov = Read884(Nav(l884.Nav, false), Title(l884.Title, 29, 153, 10));
        var hw = Read884(Nav(l884.Nav, true), Title(l884.Title, 11, 128, 7));
        var target = new DashboardRouteLandmarks(286, 394, 27, 144);
        Assert.True(ov.OverviewSlot);
        Assert.True(hw.HardwareChangeFrom(ov, target));
        Assert.False(ov.HardwareChangeFrom(ov, target));
        Assert.False(Read884(Nav(l884.Nav, false, barH: 1), Title(l884.Title, 29, 153, 10)).Structured);
        Assert.False(Read884(Nav(l884.Nav, false, barH: 3), Title(l884.Title, 29, 153, 10)).Structured);
        Assert.False(Read884(Nav(l884.Nav, false, barH: 2, barY: l884.Nav.Height - DashboardPixelLayout.BarBandDip), Title(l884.Title, 29, 153, 10)).Structured);
        Assert.False(Read884(Nav(l884.Nav, false, split: true), Title(l884.Title, 29, 153, 10)).Structured);

        // Regression: subtitle ascenders at y=113 sit below Title (81..109) and must not widen ink bounds,
        // while real stray ink inside Title still fails At(hardware)/HardwareChangeFrom.
        Assert.True(l884.Title.Y + l884.Title.Height <= 110);
        var strayTitle = Title(l884.Title, 11, 106, 7);
        strayTitle[(l884.Title.Height - 1) * l884.Title.Width + 177] = unchecked((int)0xfff8fafc); // x=193 inside Title
        Assert.False(Read884(Nav(l884.Nav, true), strayTitle).HardwareChangeFrom(ov, new DashboardRouteLandmarks(286, 394, 27, 122)));

        // Compact 680x460 layout (<=720px).
        var l680 = DashboardPixelLayout.For(680);
        var ov680 = new DashboardClientPattern(
            DashboardPixelPattern.Read(Nav(l680.Nav, false), l680.Nav.Width, l680.Nav.Height, DashboardPixelLayout.BarBandDip),
            DashboardPixelPattern.Read(Title(l680.Title, 24, 126, 10), l680.Title.Width, l680.Title.Height), l680);
        var hw680 = new DashboardClientPattern(
            DashboardPixelPattern.Read(Nav(l680.Nav, true), l680.Nav.Width, l680.Nav.Height, DashboardPixelLayout.BarBandDip),
            DashboardPixelPattern.Read(Title(l680.Title, 11, 128, 7), l680.Title.Width, l680.Title.Height), l680);
        Assert.True(ov680.OverviewSlot);
        Assert.True(hw680.HardwareChangeFrom(ov680, new DashboardRouteLandmarks(146, 236, 19, 136)));

        // Fractional & HiDPI scaling: 125% (3px underline), 150% (3px), 200% (4px).
        foreach (var (dpi, barPx) in new[] { (120, 3), (144, 3), (192, 4) })
        {
            double s = dpi / 96d;
            int cw = (int)Math.Round(884 * s), ch = (int)Math.Round(560 * s);
            var g = new BoundaryGeometry(cw, ch, 0, 0, cw, ch, dpi, dpi, 1000);
            Assert.True(g.TryMap(l884, out var nr, out var tr, out int band));
            var n = Bg(nr);
            int y = nr.Height - (int)Math.Round(1 * s) - barPx;
            Rect(n, nr.Width, (int)Math.Round(14 * s), y, (int)Math.Round(98 * s), barPx, unchecked((int)0xff3b82f6));
            Rect(n, nr.Width, (int)Math.Round(15 * s), (int)Math.Round(8 * s), (int)Math.Round(90 * s), (int)Math.Round(12 * s), unchecked((int)0xffd4dbe3));
            var t = Title(tr, (int)Math.Round(29 * s), (int)Math.Round(153 * s), Math.Max(4, (int)Math.Round(10 * s)));
            var scaled = new DashboardClientPattern(
                DashboardPixelPattern.Read(n, nr.Width, nr.Height, band),
                DashboardPixelPattern.Read(t, tr.Width, tr.Height), l884);
            Assert.True(scaled.OverviewSlot);
        }
    }

    [Fact]
    public async Task OversizeIsNotAValidPrefixEvenIfWriterReportsSuccess()
    {
        var result = await BoundaryRules.AcquireAsync(s =>
        {
            s.WriteByte(7);
            Assert.Throws<IOException>(() => s.SetLength(8 * 1024 * 1024 + 1));
            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(1));
        Assert.Equal("limit", result.State);
        Assert.Null(result.Image);
    }

    [Fact]
    public async Task TimedOutUncancellableWriterKeepsItsSinkUntilNativeCompletion()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Stream? held = null;
        int n = 0;
        var result = await BoundaryRules.AcquireAsync(s => { n++; held = s; return done.Task; }, TimeSpan.FromMilliseconds(20));
        try
        {
            Assert.Equal("timeout", result.State);
            Assert.Equal("pending-at-deadline", result.NativeCompletion);
            Assert.Null(result.Image);
            held!.WriteByte(1); // Native still owns it; no retry or disposal on wrapper timeout.
            Assert.Equal(1, n);
        }
        finally { done.TrySetResult(); }
        Assert.True(SpinWait.SpinUntil(() => held?.CanWrite == false, TimeSpan.FromSeconds(2)));
    }
}

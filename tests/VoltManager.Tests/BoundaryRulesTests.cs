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
        var g = new BoundaryGeometry(1600, 1200, 0, 25, 1600, 1175, 120, 120, 1000);
        var layout = DashboardPixelLayout.For(1280);
        Assert.True(g.TryMap(layout, out var nav, out var title, out int rail));
        Assert.Equal(new DashboardPixelRect(1, 127, 179, 154), nav);
        Assert.Equal(new DashboardPixelRect(368, 53, 332, 47), title);
        Assert.Equal(1, rail);
        Assert.False((g with { ViewX = 3, ViewWidth = 1597 }).TryMap(layout, out _, out _, out _));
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
        var layout = DashboardPixelLayout.For(1100);
        static int[] Background(DashboardPixelRect r) => Enumerable.Repeat(unchecked((int)0xff000000), r.Width*r.Height).ToArray();
        var nav = Background(layout.Nav); var title = Background(layout.Title);
        for (int y=14; y<60; y++) nav[y*layout.Nav.Width+1] = unchecked((int)0xff3078ff);
        static void Glyphs(int[] p, DashboardPixelRect r, int x0, int y0)
        {
            for (int y=y0; y<y0+19; y++)
                for (int x=x0; x<x0+70; x++) if ((x-x0)%9<3) p[y*r.Width+x] = -1;
        }
        Glyphs(nav,layout.Nav,21,24); Glyphs(title,layout.Title,12,7);
        DashboardClientPattern Read(int[] a, int[] b) => new(
            BoundaryRules.ReadOpaque(a,layout.Nav.Width,layout.Nav.Height,1)!,
            BoundaryRules.ReadOpaque(b,layout.Title.Width,layout.Title.Height,0)!,layout);
        var reference = Read(nav,title);
        Assert.True(reference.OverviewSlot);
        Assert.Equal("match", BoundaryRules.Classify(Read(nav,title),reference));
        Assert.Equal("partial", BoundaryRules.Classify(Read(nav,Background(layout.Title)),reference));
        Assert.Equal("zero", BoundaryRules.Classify(Read(Background(layout.Nav),Background(layout.Title)),reference));
        title[0] = 0x00ffffff; // RGB leftovers in a transparent sample certify neither paint nor blankness.
        Assert.Null(BoundaryRules.ReadOpaque(title,layout.Title.Width,layout.Title.Height,0));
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


using VoltManager.Features.Gaming;
using VoltManager.Features.SystemTools;

namespace VoltManager.Tests;

public sealed class ProtectedFullscreenCoverageTests
{
    private static readonly IntPtr MonitorA = new(1);
    private static readonly IntPtr MonitorB = new(2);
    private static readonly PixelRect BoundsA = new(0, 0, 1920, 1080);
    private static readonly PixelRect BoundsB = new(1920, 0, 1920, 1080);

    [Fact]
    public void Surface_spanning_monitors_is_not_suspended_when_part_is_still_visible()
    {
        IntPtr surface = new(100);
        var windows = new[]
        {
            Window(new IntPtr(200), 1, 42, MonitorA, BoundsA, BoundsA),
            Window(surface, 4, Environment.ProcessId, MonitorA, new PixelRect(1600, 100, 600, 700), BoundsA),
        };
        Assert.False(ProtectedFullscreenCoverageService.IsSurfaceCovered(surface, windows, new HashSet<int> { 42 }, static _ => false));
    }

    [Fact]
    public void Queued_notifications_can_race_disposal_without_touching_disposed_timer()
    {
        using var service = new ProtectedFullscreenCoverageService(() => new HashSet<int>());
        Exception? failure = Record.Exception(() =>
        {
            Parallel.Invoke(() => { for (int i = 0; i < 1000; i++) service.QueueScan(); }, service.Dispose);
            service.QueueScan();
        });
        Assert.Null(failure);
    }

    [Fact]
    public void Protected_fullscreen_above_surface_on_same_monitor_covers_it()
    {
        IntPtr surface = new(100);
        var windows = new[]
        {
            Window(new IntPtr(200), 1, 42, MonitorA, BoundsA, BoundsA),
            Window(surface, 4, Environment.ProcessId, MonitorA, new PixelRect(200, 100, 1000, 700), BoundsA),
        };

        Assert.True(ProtectedFullscreenCoverageService.IsSurfaceCovered(
            surface, windows, new HashSet<int> { 42 }, static _ => false));
    }

    [Fact]
    public void Fullscreen_behind_surface_does_not_count_as_coverage()
    {
        IntPtr surface = new(100);
        var windows = new[]
        {
            Window(surface, 1, Environment.ProcessId, MonitorA, new PixelRect(200, 100, 1000, 700), BoundsA),
            Window(new IntPtr(200), 4, 42, MonitorA, BoundsA, BoundsA),
        };

        Assert.False(ProtectedFullscreenCoverageService.IsSurfaceCovered(
            surface, windows, new HashSet<int> { 42 }, static _ => false));
    }

    [Fact]
    public void Fullscreen_on_other_monitor_does_not_suspend_surface()
    {
        IntPtr surface = new(100);
        var windows = new[]
        {
            Window(new IntPtr(200), 1, 42, MonitorB, BoundsB, BoundsB),
            Window(surface, 4, Environment.ProcessId, MonitorA, new PixelRect(200, 100, 1000, 700), BoundsA),
        };

        Assert.False(ProtectedFullscreenCoverageService.IsSurfaceCovered(
            surface, windows, new HashSet<int> { 42 }, static _ => false));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Minimized_or_cloaked_fullscreen_is_ignored(bool minimized, bool cloaked)
    {
        IntPtr surface = new(100);
        var windows = new[]
        {
            Window(new IntPtr(200), 1, 42, MonitorA, BoundsA, BoundsA, minimized, cloaked),
            Window(surface, 4, Environment.ProcessId, MonitorA, new PixelRect(200, 100, 1000, 700), BoundsA),
        };

        Assert.False(ProtectedFullscreenCoverageService.IsSurfaceCovered(
            surface, windows, new HashSet<int> { 42 }, static _ => false));
    }

    [Fact]
    public void Uncertain_or_non_fullscreen_geometry_fails_open()
    {
        IntPtr surface = new(100);
        var windows = new[]
        {
            Window(new IntPtr(200), 1, 42, MonitorA, new PixelRect(0, 0, 1200, 900), BoundsA),
            Window(surface, 4, Environment.ProcessId, MonitorA, new PixelRect(200, 100, 1000, 700), BoundsA),
        };

        Assert.False(ProtectedFullscreenCoverageService.IsSurfaceCovered(
            surface, windows, new HashSet<int> { 42 }, static _ => false));
        Assert.False(ProtectedFullscreenCoverageService.IsSurfaceCovered(
            new IntPtr(999), windows, new HashSet<int> { 42 }, static _ => false));
    }

    [Theory]
    [InlineData(0, 0, 0, false, false)]
    [InlineData(0x20, 0, 0, false, false)]
    [InlineData(0x08000088, 0, 0, false, false)]
    [InlineData(0x80020, 0, 0, true, false)]
    [InlineData(0x80000, 0, 2, true, true)]
    [InlineData(0x80000, 254, 2, true, true)]
    [InlineData(0x80000, 255, 2, false, true)]
    [InlineData(0x80000, 127, 3, true, true)]
    [InlineData(0x80000, 0, 1, false, true)]
    [InlineData(0x80000, 0, 0, false, true)]
    [InlineData(0x80000, 0, 0x22, false, true)]
    [InlineData(0x80000, 0, -1, false, true)]
    public void Only_documented_layered_transparency_excludes_window(
        int extendedStyle, int alpha, int flags, bool expected, bool shouldReadLayeredAttributes)
    {
        int reads = 0;
        bool excluded = ProtectedFullscreenCoverageService.HasTransparencyEvidence(extendedStyle, () =>
        {
            reads++;
            return flags < 0 ? null : ((byte)alpha, (uint)flags);
        });
        Assert.Equal(expected, excluded);
        Assert.Equal(shouldReadLayeredAttributes ? 1 : 0, reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Transparent_top_candidate_does_not_cover_or_mask_lower_opaque_candidate(bool lowerIsProtected)
    {
        IntPtr surface = new(100);
        IntPtr transparent = new(200);
        IntPtr eligibleLower = new(300);
        var windows = new[]
        {
            Window(transparent, 1, 42, MonitorA, BoundsA, BoundsA),
            Window(eligibleLower, 2, lowerIsProtected ? 42 : 999, MonitorA, BoundsA, BoundsA),
            Window(surface, 3, Environment.ProcessId, MonitorA, new PixelRect(200, 100, 1000, 700), BoundsA),
        };
        var inspected = new List<IntPtr>();
        bool covered = ProtectedFullscreenCoverageService.IsSurfaceCovered(surface, windows, new HashSet<int> { 42 }, hwnd =>
        {
            inspected.Add(hwnd);
            return hwnd == transparent;
        });

        Assert.Equal(lowerIsProtected, covered);
        Assert.Equal(lowerIsProtected ? new[] { transparent, eligibleLower } : [transparent], inspected);
    }

    [Fact]
    public void Only_eligible_protected_windows_above_the_tracked_surface_are_inspected()
    {
        IntPtr surface = new(100);
        IntPtr eligible = new(300);
        var windows = new[]
        {
            Window(new IntPtr(200), 0, 43, MonitorA, BoundsA, BoundsA),
            Window(new IntPtr(201), 1, 42, MonitorB, BoundsB, BoundsB),
            Window(new IntPtr(202), 2, 42, MonitorA, new PixelRect(0, 0, 1000, 800), BoundsA),
            Window(new IntPtr(203), 3, 42, MonitorA, BoundsA, BoundsA, cloaked: true),
            Window(eligible, 4, 42, MonitorA, BoundsA, BoundsA),
            Window(surface, 5, 42, MonitorA, new PixelRect(200, 100, 1000, 700), BoundsA),
            Window(new IntPtr(400), 6, 42, MonitorA, BoundsA, BoundsA),
        };
        var inspected = new List<IntPtr>();
        Assert.False(ProtectedFullscreenCoverageService.IsSurfaceCovered(surface, windows, new HashSet<int> { 42 }, hwnd =>
        {
            inspected.Add(hwnd);
            return true;
        }));
        Assert.Equal(eligible, Assert.Single(inspected));
    }

    private static ProtectedFullscreenCoverageService.CoverageWindow Window(
        IntPtr hwnd,
        int z,
        int pid,
        IntPtr monitor,
        PixelRect bounds,
        PixelRect monitorBounds,
        bool minimized = false,
        bool cloaked = false)
        => new(hwnd, z, pid, monitor, bounds, monitorBounds, true, minimized, cloaked);
}

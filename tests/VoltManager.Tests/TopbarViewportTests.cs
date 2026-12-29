using VoltManager.WindowsHarness;

namespace VoltManager.Tests;

public sealed class TopbarViewportTests
{
    [Theory]
    [InlineData(961, 962, 1.25, true)]
    [InlineData(1121, 1122, 1.25, true)]
    [InlineData(1281, 1282, 1.25, true)]
    [InlineData(1441, 1442, 1.25, true)]
    [InlineData(961, 961, 1.25, true)]  // A renderer may also honour the request exactly.
    [InlineData(961, 961, 1.0, true)]
    [InlineData(961, 962, 1.0, false)]
    [InlineData(961, 962, 1.5, false)]
    [InlineData(961, 962, 1.75, false)]
    [InlineData(961, 962, 2.0, false)]
    [InlineData(961, 960, 1.25, false)]  // Never back across the boundary.
    [InlineData(961, 963, 1.25, false)]
    [InlineData(1120, 1121, 1.25, false)] // Never advance a boundary probe to another band.
    [InlineData(1440, 1441, 1.25, false)]
    [InlineData(975, 976, 1.25, false)]  // Ordinary non-boundary cases still require exact sizes.
    public void OnlyKnownPhysicalRoundingIsAccepted(int requested, int measured, double hostScale, bool expected) =>
        Assert.Equal(expected, TopbarViewport.WidthMatches(requested, measured, hostScale));
}

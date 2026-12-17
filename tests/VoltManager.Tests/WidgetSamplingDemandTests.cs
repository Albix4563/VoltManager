using VoltManager.Models;
using VoltManager.Services;
using Xunit;

namespace VoltManager.Tests;

public sealed class WidgetSamplingDemandTests
{
    [Fact]
    public void VisibleWidgetRequestsDetailedHardwareOnlyWhenItConsumesLiveMetrics()
    {
        foreach (string type in WidgetSettings.Types)
        {
            bool rendersMetrics = WidgetWindow.MetricsPayload(type, new MetricsSnapshot()) != null;
            Assert.Equal(rendersMetrics, WidgetManager.RequiresDetailedHardwareSampling(type, surfaceVisible: true));
        }
    }

    [Theory]
    [InlineData("usage")]
    [InlineData("temps")]
    [InlineData("cpuTemp")]
    public void HiddenMetricsWidgetDoesNotRequestDetailedHardware(string type)
        => Assert.False(WidgetManager.RequiresDetailedHardwareSampling(type, surfaceVisible: false));
}

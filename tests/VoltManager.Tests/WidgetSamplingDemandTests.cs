using VoltManager.Models;
using Xunit;
using VoltManager.Features.Widgets;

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

    [Fact]
    public void HiddenUsageWidgetDoesNotRequestDetailedHardware()
        => Assert.False(WidgetManager.RequiresDetailedHardwareSampling("usage", surfaceVisible: false));
}

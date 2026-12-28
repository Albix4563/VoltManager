using VoltManager.Models;
using VoltManager.Features.Power;

namespace VoltManager.Tests;

public sealed class BrightnessServiceTests
{
    [Fact]
    public void GetBrightness_returns_unsupported_when_reader_throws()
    {
        var service = new BrightnessService(
            reader: () => throw new InvalidOperationException("WMI unavailable"),
            writer: _ => true);

        DisplayBrightnessState state = service.GetBrightness();

        Assert.False(state.Supported);
        Assert.Null(state.Percent);
    }

    [Fact]
    public void SetBrightness_does_not_query_brightness_when_no_display_accepts_the_write()
    {
        int reads = 0;
        var service = new BrightnessService(
            reader: () =>
            {
                reads++;
                return new DisplayBrightnessState { Supported = false, Percent = null };
            },
            writer: _ => false);

        DisplayBrightnessState state = service.SetBrightness(55);

        Assert.False(state.Supported);
        Assert.Null(state.Percent);
        Assert.Equal(0, reads);
    }

    [Fact]
    public void SetBrightness_writes_then_rereads_current_brightness()
    {
        int reads = 0;
        byte? written = null;
        var service = new BrightnessService(
            reader: () =>
            {
                reads++;
                return new DisplayBrightnessState { Supported = true, Percent = written };
            },
            writer: value =>
            {
                written = value;
                return true;
            });

        DisplayBrightnessState state = service.SetBrightness(73);

        Assert.Equal((byte)73, written);
        Assert.Equal(1, reads);
        Assert.True(state.Supported);
        Assert.Equal(73, state.Percent);
    }
}

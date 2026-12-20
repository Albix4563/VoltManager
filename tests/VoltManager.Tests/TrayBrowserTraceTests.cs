using VoltManager.WindowsHarness;

namespace VoltManager.Tests;

public sealed class TrayBrowserTraceTests
{
    [Fact]
    public void OnlyTheOriginalNormalExitAfterCloseAndBeforeEntryQualifies()
    {
        var t = new TrayBrowserTrace(10);
        t.Close(5);
        t.Exit(11, normal: true, 6);
        Assert.Equal("unobserved", t.MatchingExit);
        Assert.Equal(1, t.OtherProcessEvents);
        Assert.False(t.ConfirmsExitBeforeEntry);
        t.Hidden(7);
        t.Exit(10, normal: true, 8);
        t.Entry(12);
        Assert.True(t.ConfirmsExitBeforeEntry);
        Assert.Equal(7, t.CloseToEntryMs);
        Assert.Equal(5, t.HiddenToEntryMs);
        Assert.Equal(4, t.MatchingExitToEntryMs);
        Assert.Equal("same", t.Compare(10));
        Assert.Equal("different", t.Compare(11));
    }

    [Theory]
    [InlineData(true, false, false, "before-close")]
    [InlineData(false, true, false, "after-entry")]
    [InlineData(false, false, false, "after-close-before-entry")]
    public void EarlyLateOrFailedEventsCannotCertifyExit(bool early, bool late, bool normal, string phase)
    {
        var t = new TrayBrowserTrace(10);
        if (!early) t.Close(0);
        if (late) t.Entry(2);
        t.Exit(10, normal, 3);
        if (early) t.Close(4);
        Assert.False(t.ConfirmsExitBeforeEntry);
        Assert.Equal(phase,t.MatchingExitOrder);
        Assert.Equal("failed",t.MatchingExit);
    }

    [Fact]
    public void NormalButOutOfOrderAbsentOrDuplicateIsNotAValidTreatment()
    {
        var early = new TrayBrowserTrace(10); early.Exit(10,true,1); early.Close(2);
        var late = new TrayBrowserTrace(10); late.Close(1); late.Entry(2); late.Exit(10,true,3);
        var absent = new TrayBrowserTrace(0); absent.Close(1); absent.Exit(0,true,2);
        var duplicate = new TrayBrowserTrace(3); duplicate.Close(1); duplicate.Exit(3,true,2); duplicate.Exit(3,true,3);
        Assert.All(new[] {early,late,absent,duplicate}, t => Assert.False(t.ConfirmsExitBeforeEntry));
        Assert.Equal("unknown",absent.Compare(0));
        Assert.Null(absent.MatchingExitToEntryMs);
    }
}

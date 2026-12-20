using System.Text.Json;
using VoltManager.WindowsHarness;

namespace VoltManager.Tests;

public sealed class RestoreInterruptionTests
{
    // At this point passive Overview succeeded, but the live challenge has not returned.
    private static TrayLifecycleSmoke.RestoreEvidence LiveRow()
    {
        object first = new();
        var sequence = new RestoreSequence(first, new(), false);
        sequence.Observe("disposed", first, null);
        sequence.Close(true);
        sequence.Start();
        return new("diag-restore-modern") { Sequence = sequence, Eligible = true, CurrentOverview = true, Outcome = "live-failed" };
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task ProcessFaultDuringThrowingLiveAwaitSurvivesNormalExit(bool fallback)
    {
        var row = LiveRow();
        var live = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Challenge()
        {
            await live.Task;
            row.Outcome = "live-match"; // The continuation (including its normal health check) is skipped on failure.
        }
        var challenge = Challenge();
        row.Interrupt("app-error"); // The passive callback must not throw into the app.
        var original = new InvalidOperationException("lost WebView");
        live.SetException(original);
        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => challenge));
        row.Finish(0, null, fallback);
        var report = JsonSerializer.SerializeToElement(row);
        Assert.Equal("app-error", report.GetProperty("Outcome").GetString());
        Assert.False(report.GetProperty("AppClean").GetBoolean());
        Assert.False(report.GetProperty("Eligible").GetBoolean());
    }

    [Theory, InlineData(false), InlineData(true)]
    public void TimeoutFollowedByErrorDisplayStaysTimeout(bool fallback)
    {
        var row = LiveRow();
        row.Interrupt("timeout");
        row.Interrupt("app-error"); // The mount deadline calls ShowDashboardErrorState.
        row.Finish(0, null, fallback);
        Assert.Equal("timeout", row.Outcome);
        Assert.False(row.Eligible || row.AppClean);
    }

    [Theory]
    [InlineData(0, false, "live-failed", true)]
    [InlineData(null, false, "live-failed", false)]
    [InlineData(0, true, "ineligible", false)]
    [InlineData(7, false, "app-error", false)]
    public void WithoutAnObservedInterruptionExitAndFallbackKeepTheirOwnMeaning(int? exitCode, bool fallback, string outcome, bool clean)
    {
        var row = LiveRow();
        row.Finish(exitCode, null, fallback);
        Assert.Equal(outcome, row.Outcome);
        Assert.Equal(clean, row.AppClean);
    }

    [Fact]
    public void IndependentDispatcherFailureIsNotMerelyTheTimeoutDisplay()
    {
        var row = LiveRow();
        row.Interrupt("timeout");
        row.Finish(0, new InvalidOperationException(), true);
        Assert.Equal("app-error", row.Outcome);
        Assert.False(row.Eligible || row.AppClean);
    }
}

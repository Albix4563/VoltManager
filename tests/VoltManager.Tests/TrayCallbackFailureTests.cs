using System.IO;
using VoltManager.Shell;

namespace VoltManager.Tests;

public sealed class TrayCallbackFailureTests
{
    [Theory]
    [InlineData("false")]
    [InlineData("inline-io")]
    [InlineData("async-access")]
    public async Task Tray_reports_one_failure_and_accepts_the_next_successful_request(string mode)
    {
        var warnings = new List<Exception?>();
        Task Warn(Exception? failure) { warnings.Add(failure); return Task.CompletedTask; }

        Assert.False(await TrayActionBoundary.TryAsync(() => mode switch
        {
            "false" => Task.FromResult(false),
            "inline-io" => throw new IOException("Synthetic store unavailable"),
            _ => Task.FromException<bool>(new UnauthorizedAccessException("Synthetic access failure")),
        }, Warn));

        Exception? error = Assert.Single(warnings);
        switch (mode)
        {
            case "false": Assert.Null(error); break;
            case "inline-io": Assert.IsType<IOException>(error); break;
            default: Assert.IsType<UnauthorizedAccessException>(error); break;
        }
        Assert.True(await TrayActionBoundary.TryAsync(() => Task.FromResult(true), Warn));
        Assert.Single(warnings);
    }
}

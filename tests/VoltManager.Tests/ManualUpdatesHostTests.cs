using VoltManager.Localization;
using VoltManager.Features.Updates;

namespace VoltManager.Tests;

public sealed class ManualUpdatesHostTests
{
    [Fact]
    public void Handler_is_created_lazily_reused_and_cancelled_once_on_dispose()
    {
        int creates = 0;
        CancellationToken captured = default;
        int cancellations = 0;

        var host = new ManualUpdatesHost(token =>
        {
            creates++;
            captured = token;
            token.Register(() => cancellations++);
            return new UpdateRpcHandler(
                new LocalizationService(),
                new UpdateRpcActions(
                    () => throw new NotSupportedException(),
                    () => throw new NotSupportedException(),
                    _ => false,
                    (_, _) => throw new NotSupportedException(),
                    () => false,
                    () => [],
                    _ => { },
                    (_, _, _) => Task.CompletedTask,
                    () => { }));
        });

        Assert.Equal(0, creates);
        UpdateRpcHandler first = host.Handler;
        UpdateRpcHandler second = host.Handler;
        Assert.Same(first, second);
        Assert.Equal(1, creates);
        Assert.False(captured.IsCancellationRequested);

        host.Dispose();
        host.Dispose();

        Assert.True(captured.IsCancellationRequested);
        Assert.Equal(1, cancellations);
    }
}

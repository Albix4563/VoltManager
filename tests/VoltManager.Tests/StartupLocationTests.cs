using VoltManager.Features.SystemTools;

namespace VoltManager.Tests;

public sealed class StartupLocationTests
{
    [Fact]
    public void Unverified_installation_does_not_prepare_a_registration()
    {
        int registrations = 0;
        var service = new StartupService(_ => { registrations++; return 0; },
            () => "unverified", accountProvider: () => @"FIXTURE\Account");
        // A declined request may report its reason to the UI; the scheduler is never contacted.
        try { service.SetStartWithWindows(true); } catch (InvalidOperationException) { }
        Assert.Equal(0, registrations);
    }
}

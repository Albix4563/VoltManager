using VoltManager.Bridge;

namespace VoltManager.Tests;

public sealed class DashboardLauncherNoticeTests
{
    [Fact]
    public void Hidden_changes_do_not_publish_until_presented_then_only_one_is_owed()
    {
        var notice = new DashboardLauncherNotice();
        Assert.False(notice.Present()); // a pristine restore needs no second launcher read
        notice.Hide();
        Assert.True(notice.DeferIfHidden());
        Assert.True(notice.DeferIfHidden());
        notice.Hide(); // duplicate hide must not clear a real change
        Assert.True(notice.Present());
        Assert.False(notice.Present());
        Assert.False(notice.DeferIfHidden()); // a normal visible change still posts immediately
    }

    [Fact]
    public async Task Service_change_racing_with_presentation_has_exactly_one_publisher()
    {
        for (int i = 0; i < 100; ++i)
        {
            var notice = new DashboardLauncherNotice();
            Task<bool> publishFromService = Task.Run(() => !notice.DeferIfHidden());
            bool publishFromPresentation = notice.Present();
            Assert.NotEqual(publishFromPresentation, await publishFromService);
            Assert.False(notice.Present());
        }
    }
}

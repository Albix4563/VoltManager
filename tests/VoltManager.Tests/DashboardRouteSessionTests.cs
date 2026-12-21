using VoltManager.Services;

namespace VoltManager.Tests;

public sealed class DashboardRouteSessionTests
{
    private const string Shell = "https://app.local/index.html?v=1.0.524";
    private const string Memory = Shell + "&resume=settings%2Fmaintenance%2Fdiagnostics";
    private const string Schedule = Shell + "&resume=automations%2Fscheduled";

    private static string Wire(string route, bool mount = false) =>
        "\"volt:dashboard-route:" + (mount ? "mounted:" : "") + route + "\"";

    [Fact]
    public void OnlyTheMountedLiveDocumentCommitsAndColdSessionsStartAtOverview()
    {
        var session = new DashboardRouteSession();
        object oldCore = new(), current = new();
        Assert.Equal(Shell, session.DocumentUri("1.0.524"));
        Assert.False(session.Accept(oldCore, oldCore, Shell, Shell, Wire("settings/appearance")));
        Assert.True(session.Accept(oldCore, oldCore, Shell, Shell, Wire("overview", true)));
        Assert.True(session.Accept(oldCore, oldCore, Shell + "#settings", Shell, Wire("settings/maintenance/diagnostics")));
        session.ResetDocument();
        Assert.False(session.Mounted);
        Assert.Equal(Memory, session.DocumentUri("1.0.524"));
        Assert.False(session.Accept(oldCore, null, Shell, Shell, Wire("overview", true)));
        Assert.False(session.Accept(oldCore, current, Shell, Shell, Wire("overview", true)));
        Assert.False(session.Accept(current, current, Shell, Shell, Wire("overview")));
        Assert.Equal(Memory, session.DocumentUri("1.0.524"));
        Assert.True(session.Accept(current, current, Memory, Shell, Wire("settings/maintenance/diagnostics", true)));
        Assert.False(session.Accept(current, current, Memory, Shell, Wire("overview", true)));
        Assert.Equal(Memory, session.DocumentUri("1.0.524"));
        Assert.Equal(Shell, new DashboardRouteSession().DocumentUri("1.0.524"));
    }

    [Theory]
    [InlineData("power-plans/advanced")]
    [InlineData("power-plans/advanced/devices")]
    [InlineData("power-plans/advanced/cleanup")]
    [InlineData("power-plans/source")]
    [InlineData("power-plans/source/battery")]
    [InlineData("automations/gaming")]
    [InlineData("automations/gaming/rules")]
    [InlineData("automations/gaming/idle")]
    [InlineData("settings/general")]
    [InlineData("settings/general/interface")]
    [InlineData("settings/general/shortcuts")]
    public void LocalDetailSurvivesDocumentDisposalButNeverOutranksScheduler(string route)
    {
        var session = new DashboardRouteSession();
        object previous = new(), replacement = new();
        Assert.True(session.Accept(previous, previous, Shell, Shell, Wire("overview", true)));
        Assert.True(session.Accept(previous, previous, Shell, Shell, Wire(route)));
        session.ResetDocument();
        string resume = Shell + "&resume=" + Uri.EscapeDataString(route);
        Assert.Equal(resume, session.DocumentUri("1.0.524"));
        session.RequestScheduler();
        Assert.True(session.Accept(replacement, replacement, resume, resume, Wire(route, true)));
        Assert.Equal(Schedule, session.DocumentUri("1.0.524"));
        session.MarkSchedulerPosted();
        Assert.True(session.Accept(replacement, replacement, resume, resume, Wire("automations/scheduled")));
        Assert.False(session.SchedulerPending);
    }

    [Fact]
    public void An_unsolicited_scheduler_checkpoint_cannot_consume_a_new_warm_request()
    {
        var session = new DashboardRouteSession();
        object core = new();
        Assert.True(session.Accept(core, core, Shell, Shell, Wire("overview", true)));
        session.RequestScheduler();
        Assert.True(session.Accept(core, core, Shell, Shell, Wire("automations/scheduled")));
        Assert.True(session.SchedulerPending); // The new explicit request has not been posted.
        session.MarkSchedulerPosted();
        Assert.True(session.Accept(core, core, Shell, Shell, Wire("settings/appearance")));
        Assert.True(session.SchedulerPending);
        Assert.True(session.Accept(core, core, Shell, Shell, Wire("automations/scheduled")));
        Assert.False(session.SchedulerPending);
    }

    [Fact]
    public void QueuedMessageFromTrustedPageDoesNotPromoteANavigatedAwayLiveCore()
    {
        var session = new DashboardRouteSession();
        object core = new();
        Assert.False(session.Accept(core, core, Shell, "https://app.local/widgets.html", Wire("overview", true)));
        Assert.False(session.Mounted);
    }

    [Theory]
    [InlineData("http://app.local/index.html", "overview")]
    [InlineData("https://app.local:8443/index.html", "overview")]
    [InlineData("https://name@app.local/index.html", "overview")]
    [InlineData("https://app.local/widgets.html", "overview")]
    [InlineData("https://app.local/index.html.more", "overview")]
    [InlineData("https://site.test/index.html", "overview")]
    [InlineData(Shell, "power-plans/advanced/cpu")]
    [InlineData(Shell, "power-plans/advanced/battery")]
    [InlineData(Shell, "power-plans/source/screen")]
    [InlineData(Shell, "power-plans/source/devices")]
    [InlineData(Shell, "automations/gaming/detection")]
    [InlineData(Shell, "automations/gaming/shortcuts")]
    [InlineData(Shell, "settings/general/window")]
    [InlineData(Shell, "settings/general/devices")]
    [InlineData(Shell, "settings/general/interface/extra")]
    [InlineData(Shell, "settings/info")]
    [InlineData(Shell, "settings/updates/diagnostics")]
    [InlineData(Shell, "automations/scheduled/other")]
    [InlineData(Shell, "overview#changelog")]
    [InlineData(Shell, "https://app.local/index.html")]
    public void RejectsOtherDocumentsAndNoncanonicalState(string source, string route)
    {
        var session = new DashboardRouteSession();
        object core = new();
        Assert.False(session.Accept(core, core, source, Shell, Wire(route, true)));
        Assert.False(session.Mounted);
        Assert.Equal(Shell, session.DocumentUri("1.0.524"));
    }

    [Fact]
    public void SchedulerHasPriorityEvenIfRequestedDuringCreationOrAnotherCoreReportsLate()
    {
        var session = new DashboardRouteSession();
        object oldCore = new(), replacement = new();
        Assert.True(session.Accept(oldCore, oldCore, Shell, Shell, Wire("settings/updates/history", true)));
        session.ResetDocument();
        session.RequestScheduler();
        Assert.Equal(Schedule, session.DocumentUri("1.0.524"));
        Assert.False(session.Accept(oldCore, replacement, Shell, Shell, Wire("automations/scheduled")));
        Assert.True(session.SchedulerPending);
        // The new document was already loading the earlier target when the Jump List request arrived.
        Assert.True(session.Accept(replacement, replacement, Shell, Shell, Wire("settings/updates/history", true)));
        Assert.True(session.SchedulerPending);
        Assert.Equal(Schedule, session.DocumentUri("1.0.524"));
        session.MarkSchedulerPosted();
        Assert.True(session.Accept(replacement, replacement, Shell, Shell, Wire("automations/scheduled")));
        Assert.False(session.SchedulerPending);
        Assert.True(session.Accept(replacement, replacement, Shell, Shell, Wire("settings/appearance")));
        Assert.EndsWith("&resume=settings%2Fappearance", session.DocumentUri("1.0.524"));
    }
}

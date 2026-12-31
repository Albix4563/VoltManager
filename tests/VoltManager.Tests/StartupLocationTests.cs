using System.IO;
using System.Security.AccessControl;
using VoltManager.Features.SystemTools;
using VoltManager.Startup;

namespace VoltManager.Tests;

public sealed class StartupLocationTests
{
    private const string Image = @"C:\Fixture\VoltManager.exe";
    private const string Other = @"C:\Other\VoltManager.exe";
    private const string Account = @"FIXTURE\User";
    private static readonly StartupService.TaskSnapshot App = new(StartupTaskDefinition.ForApp(Image, Account), true);
    private static StartupService Service(Func<string, StartupLocation> inspect, Func<StartupService.TaskSnapshot?> read,
        Func<string, int>? run = null, string image = Image) => new(run ?? (_ => throw new InvalidOperationException()),
        () => image, accountProvider: () => Account, inspect: inspect, readTask: read);

    [Theory]
    [InlineData("relative")]
    [InlineData(@"C:relative\VoltManager.exe")]
    [InlineData(@"C:\Fixture.\VoltManager.exe")]
    [InlineData(@"C:\..\VoltManager.exe")]
    [InlineData(@"C:\Fixture\Different.exe")]
    public void Unsupported_paths_are_not_sent_to_the_filesystem(string path)
        => Assert.Equal(StartupLocation.Unsuitable, StartupLocationPolicy.Inspect(path, (_, _) => throw new IOException(), _ => throw new IOException()));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Each_existing_component_must_pass(int denied)
    {
        var paths = new List<string>();
        var result = StartupLocationPolicy.Inspect(Image, (path, _) => {
            paths.Add(path);
            return paths.Count - 1 == denied ? StartupLocation.Unsuitable : StartupLocation.Protected;
        }, _ => true);
        Assert.Equal(StartupLocation.Unsuitable, result);
        Assert.Equal(new[]{ @"C:\", @"C:\Fixture", Image }.Take(denied + 1), paths);
    }

    [Fact]
    public void An_unavailable_entry_is_not_a_known_rejection()
        => Assert.Equal(StartupLocation.Unknown, StartupLocationPolicy.Inspect(Image, (_, _) => throw new UnauthorizedAccessException(), _ => true));

    [Theory]
    [InlineData("S-1-5-32-544", 0x1F01FF, false, false)]
    [InlineData("S-1-5-32-545", 0x1200a9, false, false)]
    [InlineData("S-1-5-32-545", 0x2, false, true)]
    [InlineData("S-1-5-32-545", 0x4, true, false)]
    [InlineData("S-1-5-32-545", 0x40, true, true)]
    [InlineData("S-1-5-32-545", 0x40000000, false, true)]
    [InlineData("S-1-5-32-545", 0x10000000, false, true)]
    public void Permission_masks_distinguish_readers_and_changes(string sid, int mask, bool ancestor, bool changes)
        => Assert.Equal(changes, StartupLocationPolicy.GrantChangesEntry(sid, mask,
            ancestor ? StartupLocationPolicy.Entry.Ancestor : StartupLocationPolicy.Entry.Image));

    [Theory]
    [InlineData(0, 0, (int)StartupLocation.Protected)]
    [InlineData(2, 0, (int)StartupLocation.Unsuitable)]
    [InlineData(2, 2, (int)StartupLocation.Unknown)]
    [InlineData(2, 4, (int)StartupLocation.Unsuitable)]
    public void Ambiguous_effective_permissions_never_authorize_cleanup(int allow, int deny, int result)
        => Assert.Equal((StartupLocation)result, StartupLocationPolicy.ClassifyGrants(allow, deny));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Known_folder_acl_descriptors_on_windows(bool protectedOwner)
    {
        // Evaluate an in-memory descriptor only; never change a real ACL.
        if (!OperatingSystem.IsWindows()) return;
        string owner = protectedOwner ? "BA" : "BU";
        var sd = new RawSecurityDescriptor($"O:{owner}G:BAD:(A;;FA;;;BA)(A;OICIIO;FA;;;CO)(A;;FRFX;;;BU)");
        Assert.Equal(protectedOwner ? StartupLocation.Protected : StartupLocation.Unsuitable,
            StartupLocationPolicy.Evaluate(sd, StartupLocationPolicy.Entry.Directory));
        Assert.Equal(StartupLocation.Unsuitable, StartupLocationPolicy.Evaluate(new RawSecurityDescriptor("O:BAG:BA"), StartupLocationPolicy.Entry.Directory));
        var ambiguous = new RawSecurityDescriptor("O:BAG:BAD:(D;;FW;;;BU)(A;;FA;;;BA)(A;;FW;;;BU)");
        Assert.Equal(StartupLocation.Unknown, StartupLocationPolicy.Evaluate(ambiguous, StartupLocationPolicy.Entry.Directory));
    }

    [Fact]
    public void Final_location_check_after_read_prevents_registration()
    {
        bool verified = true;
        var service = Service(_ => verified ? StartupLocation.Protected : StartupLocation.Unknown,
            () => { verified = false; return new(null); });
        Assert.Throws<StartupService.LocationRefusedException>(() => service.SetStartWithWindows(true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Other_installed_copy_keeps_its_registration_even_from_portable(int version)
    {
        var service = Service(path => path == Image ? StartupLocation.Protected : StartupLocation.Unsuitable, () => App, image: Other);
        Assert.True(service.MigrateTaskIfNeeded(version));
        Assert.True(service.ReadEnabled());
        Assert.Throws<StartupService.LocationRefusedException>(() => service.SetStartWithWindows(true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Current_and_setup_definitions_are_preserved(bool setup)
    {
        var xml = setup ? StartupTaskDefinition.ForSetup(Image, Account) : App.Xml;
        var service = Service(_ => StartupLocation.Protected, () => new(xml,true));
        Assert.True(service.MigrateTaskIfNeeded(setup ? 0 : 2));
        Assert.True(service.ReadEnabled());
    }

    [Fact]
    public void Confirmed_unsuitable_task_can_be_removed_after_a_failed_attempt()
    {
        StartupService.TaskSnapshot task = App;
        bool allow = false;
        int changes = 0;
        var service = Service(_ => StartupLocation.Unsuitable, () => task, _ => { changes++; if (!allow) return 1; task = new(null); return 0; });
        Assert.False(service.MigrateTaskIfNeeded(2));
        Assert.Null(service.ReadEnabled());
        allow = true;
        Assert.True(service.MigrateTaskIfNeeded(2));
        Assert.False(service.ReadEnabled());
        Assert.Equal(2, changes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Disabled_entry_is_audited_but_never_enabled_by_migration(bool valid)
    {
        var task = App with { Enabled = false };
        int removals = 0;
        var service = Service(_ => valid ? StartupLocation.Protected : StartupLocation.Unsuitable, () => task,
            args => { Assert.StartsWith("/delete", args); removals++; task = new(null); return 0; });
        Assert.True(service.MigrateTaskIfNeeded(0));
        Assert.Equal(valid ? 0 : 1, removals);
        Assert.False(service.ReadEnabled());
    }

    [Fact]
    public void Unavailable_or_changed_registration_is_never_removed_by_name()
    {
        var unknown = Service(_ => StartupLocation.Unknown, () => App);
        Assert.False(unknown.MigrateTaskIfNeeded(2));
        Assert.Null(unknown.ReadEnabled());
        int reads = 0;
        var changed = Service(_ => StartupLocation.Unsuitable, () => ++reads == 1 ? App : new(StartupTaskDefinition.ForSetup(Other, Account), true));
        Assert.False(changed.MigrateTaskIfNeeded(2));
        var unrecognized = Service(_ => StartupLocation.Unsuitable, () => new("<unrecognized/>", true));
        Assert.False(unrecognized.SetStartWithWindows(false));
        Assert.False(unrecognized.MigrateTaskIfNeeded(2));
        Assert.Null(unrecognized.ReadEnabled());
    }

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

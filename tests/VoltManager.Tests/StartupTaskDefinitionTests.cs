using System.IO;
using System.Xml.Linq;
using VoltManager.Features.SystemTools;
using VoltManager.Startup;

namespace VoltManager.Tests;

public sealed class StartupTaskDefinitionTests
{
    [Fact]
    public void Application_registration_keeps_its_trigger_and_adopts_no_new_schema()
    {
        const string executable = @"C:\Program Files\VoltManager\VoltManager.exe";
        const string fakeAccount = @"FIXTURE\User";
        const string prefix = "/create /f /tn \"VoltManagerAutostart\" /xml \"";
        string? seenTaskPath = null;
        var app = new StartupService(arguments =>
        {
            Assert.StartsWith(prefix, arguments);
            Assert.EndsWith("\"", arguments);
            seenTaskPath = arguments[prefix.Length..^1];
            var actual = XDocument.Load(seenTaskPath);
            var expected = XDocument.Parse(StartupTaskDefinition.ForApp(executable, fakeAccount));
            Assert.True(XNode.DeepEquals(expected.Root, actual.Root));
            return 0;
        }, () => executable, accountProvider: () => fakeAccount, inspect: _ => StartupLocation.Protected,
            readTask: () => new(null));

        Assert.True(app.SetStartWithWindows(true));
        Assert.NotNull(seenTaskPath);
        Assert.False(File.Exists(seenTaskPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(seenTaskPath)));
        Assert.False(StartupService.NeedsMigration(2)); // Setup no longer relies on app migration for the correct conditions.
    }
}

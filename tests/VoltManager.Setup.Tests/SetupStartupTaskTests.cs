using System.IO;
using System.Text;
using System.Xml.Linq;
using VoltManager.Setup.Engine;
using VoltManager.Startup;

namespace VoltManager.Setup.Tests;

public sealed class SetupStartupTaskTests
{
    private const string FixtureAccount = @"FIXTURE\User";
    private static readonly XNamespace TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Startup_registration_has_app_conditions_even_on_reinstall_with_schema_two(bool reinstall)
    {
        using var fixture = new Fixture();
        string? preservedSettings = null;
        if (reinstall)
        {
            preservedSettings = """{"autostartTaskSchemaVersion":2,"untouched":true}""";
            File.WriteAllText(fixture.SettingsPath, preservedSettings);
        }

        SchtasksResult result = fixture.Register(new SchtasksResult(0, false, ""));
        Assert.True(result.Success);
        Assert.Equal(1, fixture.RegistrationAttempts);
        var setup = fixture.Definition!;
        var app = XDocument.Parse(StartupTaskDefinition.ForApp(fixture.AppPath, FixtureAccount));
        XElement setupSettings = setup.Root!.Element(TaskNamespace + "Settings")!;
        XElement appSettings = app.Root!.Element(TaskNamespace + "Settings")!;
        Assert.Equal("false", setupSettings.Element(TaskNamespace + "DisallowStartIfOnBatteries")?.Value);
        Assert.Equal("false", setupSettings.Element(TaskNamespace + "StopIfGoingOnBatteries")?.Value);
        Assert.Equal("PT0S", setupSettings.Element(TaskNamespace + "ExecutionTimeLimit")?.Value);
        Assert.Null(setupSettings.Element(TaskNamespace + "Priority")); // Preserve the Setup's existing default.
        Assert.Equal("5", appSettings.Element(TaskNamespace + "Priority")?.Value);
        Assert.Equal(CommonSettings(appSettings), CommonSettings(setupSettings));

        XElement setupTrigger = setup.Descendants(TaskNamespace + "LogonTrigger").Single();
        XElement appTrigger = app.Descendants(TaskNamespace + "LogonTrigger").Single();
        Assert.Null(setupTrigger.Element(TaskNamespace + "UserId"));
        Assert.Equal("PT30S", setupTrigger.Element(TaskNamespace + "Delay")?.Value);
        Assert.Equal(FixtureAccount, appTrigger.Element(TaskNamespace + "UserId")?.Value);
        Assert.Equal("PT15S", appTrigger.Element(TaskNamespace + "Delay")?.Value);
        Assert.Equal(fixture.AppPath, setup.Descendants(TaskNamespace + "Command").Single().Value);
        Assert.Equal("--minimized", setup.Descendants(TaskNamespace + "Arguments").Single().Value);
        Assert.False(Directory.Exists(fixture.CreatedTempPath));
        if (reinstall)
            Assert.Equal(preservedSettings, File.ReadAllText(fixture.SettingsPath));
        else
            Assert.False(File.Exists(fixture.SettingsPath));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(-1, true)]
    public void Failed_registration_keeps_settings_and_removes_the_task_xml(int exitCode, bool timeout)
    {
        using var fixture = new Fixture();
        const string previousSettings = """{"autostartTaskSchemaVersion":2,"startWithWindows":true}""";
        File.WriteAllText(fixture.SettingsPath, previousSettings);

        var result = fixture.Register(new SchtasksResult(exitCode, timeout, "fake scheduler response"));

        Assert.False(result.Success);
        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(timeout, result.TimedOut);
        Assert.Equal("fake scheduler response", result.Output);
        Assert.Equal(previousSettings, File.ReadAllText(fixture.SettingsPath));
        Assert.False(Directory.Exists(fixture.CreatedTempPath));
    }

    [Fact]
    public void A_blocked_temporary_file_does_not_invoke_the_scheduler()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.TempPath);
        string task = Path.Combine(fixture.TempPath, "task.xml");
        File.WriteAllText(task, "existing-synthetic-file");

        var result = fixture.Register(new SchtasksResult(0, false, ""), useFixedTemp: true);

        Assert.False(result.Success);
        Assert.Equal(0, fixture.RegistrationAttempts);
        Assert.Equal("existing-synthetic-file", File.ReadAllText(task));
    }

    [Fact]
    public void Unverified_location_leaves_the_opt_in_unregistered()
    {
        using var fixture = new Fixture();
        var result = fixture.Register(new SchtasksResult(0, false, ""), location: StartupLocation.Unknown);
        Assert.False(result.Success);
        Assert.Equal(0, fixture.RegistrationAttempts);
        Assert.Null(fixture.CreatedTempPath);
    }

    private static string[] CommonSettings(XElement root)
        => root.Elements().Where(e => e.Name != TaskNamespace + "Priority")
            .Select(e => e.Name.LocalName + "=" + e.Value).ToArray();

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "VoltManagerSetupStart.Tests", Guid.NewGuid().ToString("N"));
        private string InstallFolder => Path.Combine(_root, "VoltManager & Tests");
        public string AppPath => Path.Combine(InstallFolder, "VoltManager.exe");
        public string TempPath => Path.Combine(InstallFolder, "xml temp");
        public string? CreatedTempPath;
        public string SettingsPath => Path.Combine(_root, "settings.json");
        public int RegistrationAttempts;
        public XDocument? Definition;

        public Fixture() => Directory.CreateDirectory(InstallFolder);

        public SchtasksResult Register(SchtasksResult result, bool useFixedTemp = false, StartupLocation location = StartupLocation.Protected)
            => SetupStartupTask.Register(AppPath, () => FixtureAccount, arguments =>
            {
                RegistrationAttempts++;
                const string prefix = "/create /f /tn \"VoltManagerAutostart\" /xml \"";
                Assert.StartsWith(prefix, arguments);
                Assert.EndsWith("\"", arguments);
                string xmlPath = arguments.Substring(prefix.Length, arguments.Length - prefix.Length - 1);
                CreatedTempPath = Path.GetDirectoryName(xmlPath);
                Assert.Equal(InstallFolder, Directory.GetParent(CreatedTempPath!)!.FullName);
                Assert.Equal("task.xml", Path.GetFileName(xmlPath));
                byte[] xml = File.ReadAllBytes(xmlPath);
                Assert.True(xml.Take(2).SequenceEqual(Encoding.Unicode.GetPreamble()));
                Definition = XDocument.Load(xmlPath);
                return result;
            }, _ => { }, useFixedTemp ? () => Directory.CreateDirectory(TempPath) : null, _ => location);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}

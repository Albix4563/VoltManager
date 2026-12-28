using System.IO;
using System.Text;
using VoltManager.Features.SystemTools;

namespace VoltManager.Tests;

public sealed class StartupServiceTests
{
    [Fact]
    public void IsEnabled_caches_queries_until_expiry_or_a_write()
    {
        long timestamp = 0;
        int queries = 0;
        bool enabled = true;
        var service = new StartupService(args =>
        {
            if (args.StartsWith("/delete", StringComparison.Ordinal))
            {
                enabled = false;
                return 0;
            }
            queries++;
            return enabled ? 0 : 1;
        }, clock: new TestTimeProvider(() => timestamp));

        Assert.True(service.IsEnabled());
        timestamp = TimeSpan.FromSeconds(29).Ticks;
        Assert.True(service.IsEnabled());
        Assert.Equal(1, queries);
        timestamp = TimeSpan.FromSeconds(30).Ticks;
        Assert.True(service.IsEnabled());
        Assert.Equal(2, queries);
        Assert.True(service.SetStartWithWindows(false));
        Assert.False(service.IsEnabled());
        Assert.Equal(3, queries);
    }

    private sealed class TestTimeProvider(Func<long> timestamp) : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => timestamp();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(-1, false)]
    public void IsEnabled_returns_true_only_when_query_exits_zero(int exitCode, bool expected)
    {
        string? observedArgs = null;
        var service = new StartupService(args =>
        {
            observedArgs = args;
            return exitCode;
        });

        bool actual = service.IsEnabled();

        Assert.Equal(expected, actual);
        Assert.Equal("/query /tn \"VoltManagerAutostart\"", observedArgs);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void SetStartWithWindows_enable_passes_utf16_xml_and_removes_its_temp_directory(int exitCode, bool expected)
    {
        const string prefix = "/create /f /tn \"VoltManagerAutostart\" /xml \"";
        const string exe = @"C:\Program Files\VoltManager\VoltManager.exe";
        string? xmlPath = null;
        var service = new StartupService(args =>
        {
            Assert.StartsWith(prefix, args);
            Assert.EndsWith("\"", args);
            xmlPath = args[prefix.Length..^1];
            Assert.NotEqual(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), Path.GetDirectoryName(xmlPath));
            byte[] xml = File.ReadAllBytes(xmlPath);
            Assert.True(xml.AsSpan().StartsWith(Encoding.Unicode.Preamble));
            string content = Encoding.Unicode.GetString(xml);
            Assert.Contains($"<Command>{exe}</Command>", content);
            Assert.Contains($"<Delay>{StartupService.LogonTriggerDelay}</Delay>", content);
            return exitCode;
        }, () => exe);

        Assert.Equal(expected, service.SetStartWithWindows(true));
        Assert.NotNull(xmlPath);
        Assert.False(File.Exists(xmlPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(xmlPath)));
    }

    [Fact]
    public void SetStartWithWindows_enable_returns_false_when_process_path_is_empty()
    {
        int calls = 0;
        var service = new StartupService(
            _ =>
            {
                calls++;
                return 0;
            },
            () => "");

        Assert.False(service.SetStartWithWindows(true));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void SetStartWithWindows_disable_returns_true_when_delete_exits_zero()
    {
        var calls = new List<string>();
        var service = new StartupService(args =>
        {
            calls.Add(args);
            return 0;
        });

        Assert.True(service.SetStartWithWindows(false));
        Assert.Equal(["/delete /f /tn \"VoltManagerAutostart\""], calls);
    }

    [Fact]
    public void SetStartWithWindows_disable_returns_true_when_task_is_already_absent()
    {
        var calls = new List<string>();
        var service = new StartupService(args =>
        {
            calls.Add(args);
            return args.StartsWith("/delete", StringComparison.Ordinal) ? 1 : 1;
        });

        Assert.True(service.SetStartWithWindows(false));
        Assert.Equal(
        [
            "/delete /f /tn \"VoltManagerAutostart\"",
            "/query /tn \"VoltManagerAutostart\"",
        ], calls);
    }

    [Fact]
    public void SetStartWithWindows_disable_returns_false_when_task_remains_active_after_delete_failure()
    {
        var calls = new List<string>();
        var service = new StartupService(args =>
        {
            calls.Add(args);
            return args.StartsWith("/delete", StringComparison.Ordinal) ? 1 : 0;
        });

        Assert.False(service.SetStartWithWindows(false));
        Assert.Equal(
        [
            "/delete /f /tn \"VoltManagerAutostart\"",
            "/query /tn \"VoltManagerAutostart\"",
        ], calls);
    }

    [Fact]
    public void SetStartWithWindows_disable_returns_false_when_schtasks_cannot_run_or_times_out()
    {
        var deleteTimedOut = new StartupService(_ => -1);
        Assert.False(deleteTimedOut.SetStartWithWindows(false));

        var queryTimedOut = new StartupService(args =>
            args.StartsWith("/delete", StringComparison.Ordinal) ? 1 : -1);
        Assert.False(queryTimedOut.SetStartWithWindows(false));
    }

    [Fact]
    public void BuildTaskXml_includes_fifteen_second_delay_inside_logon_trigger()
    {
        string xml = StartupService.BuildTaskXml(@"C:\Program Files\VoltManager\VoltManager.exe");

        Assert.Equal("PT15S", StartupService.LogonTriggerDelay);
        Assert.True(StartupService.CurrentTaskSchemaVersion >= 2);
        Assert.Contains("<Delay>PT15S</Delay>", xml);
        Assert.False(StartupService.TaskXmlNeedsMigration(xml));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("<not-valid-xml", true)]
    [InlineData("""<Task><Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers></Task>""", true)]
    [InlineData("""<Task><Triggers><LogonTrigger><Enabled>true</Enabled><Delay>PT0S</Delay></LogonTrigger></Triggers></Task>""", true)]
    [InlineData("""<Task><Triggers><LogonTrigger><Enabled>true</Enabled><Delay>PT15S</Delay></LogonTrigger></Triggers></Task>""", false)]
    public void TaskXmlNeedsMigration_detects_missing_or_outdated_logon_delay(string? xml, bool expected)
    {
        Assert.Equal(expected, StartupService.TaskXmlNeedsMigration(xml));
    }

    [Fact]
    public void NeedsMigration_compares_against_current_schema_version()
    {
        Assert.True(StartupService.NeedsMigration(0));
        Assert.True(StartupService.NeedsMigration(1));
        Assert.False(StartupService.NeedsMigration(StartupService.CurrentTaskSchemaVersion));
        Assert.False(StartupService.NeedsMigration(StartupService.CurrentTaskSchemaVersion + 1));
    }

    [Fact]
    public void MigrateTaskIfNeeded_reregisters_only_when_stale_and_enabled()
    {
        var upToDateCalls = new List<string>();
        var upToDate = new StartupService(args =>
        {
            upToDateCalls.Add(args);
            return 0;
        });
        Assert.True(upToDate.MigrateTaskIfNeeded(StartupService.CurrentTaskSchemaVersion));
        Assert.Empty(upToDateCalls);

        var disabledCalls = new List<string>();
        var disabled = new StartupService(args =>
        {
            disabledCalls.Add(args);
            return 1;
        });
        Assert.True(disabled.MigrateTaskIfNeeded(1));
        Assert.Equal(["/query /tn \"VoltManagerAutostart\""], disabledCalls);

        var enabledCalls = new List<string>();
        var enabled = new StartupService(args =>
        {
            enabledCalls.Add(args);
            return 0;
        }, () => @"C:\Program Files\VoltManager\VoltManager.exe");
        Assert.True(enabled.MigrateTaskIfNeeded(1));
        Assert.Equal(2, enabledCalls.Count);
        Assert.Equal("/query /tn \"VoltManagerAutostart\"", enabledCalls[0]);
        Assert.StartsWith("/create /f /tn \"VoltManagerAutostart\" /xml \"", enabledCalls[1]);

        var failing = new StartupService(args =>
            args.StartsWith("/query", StringComparison.Ordinal) ? 0 : 1,
            () => @"C:\Program Files\VoltManager\VoltManager.exe");
        Assert.False(failing.MigrateTaskIfNeeded(1));
    }

    [Fact]
    public void Failed_write_invalidates_cached_enabled_state()
    {
        bool taskExists = true;
        bool failDelete = true;
        int queries = 0;
        var service = new StartupService(args =>
        {
            if (args.StartsWith("/delete", StringComparison.Ordinal))
                return failDelete ? -1 : 0;
            queries++;
            return taskExists ? 0 : 1;
        });

        Assert.True(service.IsEnabled());
        Assert.Equal(1, queries);

        Assert.False(service.SetStartWithWindows(false));
        taskExists = false;
        Assert.False(service.IsEnabled());
        Assert.Equal(2, queries);
    }

    [Fact]
    public async Task Concurrent_query_and_write_do_not_leave_stale_cache()
    {
        bool taskExists = true;
        using var queryEntered = new ManualResetEventSlim();
        using var releaseQuery = new ManualResetEventSlim();
        int queries = 0;
        var service = new StartupService(args =>
        {
            if (args.StartsWith("/delete", StringComparison.Ordinal))
            {
                taskExists = false;
                return 0;
            }
            int q = Interlocked.Increment(ref queries);
            if (q == 1)
            {
                queryEntered.Set();
                releaseQuery.Wait(TimeSpan.FromSeconds(5));
            }
            return taskExists ? 0 : 1;
        });

        var queryTask = Task.Run(() => service.IsEnabled());
        Assert.True(queryEntered.Wait(TimeSpan.FromSeconds(5)));

        var writeTask = Task.Run(() => service.SetStartWithWindows(false));
        Assert.False(writeTask.IsCompleted);

        releaseQuery.Set();
        Assert.True(await queryTask);
        Assert.True(await writeTask);
        Assert.False(service.IsEnabled());
        Assert.Equal(2, queries);
    }

    [Fact]
    public void MigrateTaskIfNeeded_returns_false_when_query_fails_instead_of_claiming_success()
    {
        var calls = new List<string>();
        var service = new StartupService(args =>
        {
            calls.Add(args);
            return -1;
        }, () => @"C:\Program Files\VoltManager\VoltManager.exe");

        Assert.False(service.MigrateTaskIfNeeded(1));
        Assert.Equal(["/query /tn \"VoltManagerAutostart\""], calls);
    }
}

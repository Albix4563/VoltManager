using System.IO;
using System.Text.Json;
using VoltManager.Bridge;
using VoltManager.Bridge.Handlers;
using VoltManager.Bridge.Rpc;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Services;

namespace VoltManager.Tests;

public class SettingsRpcHandlerTests
{
    private static readonly string[] ExpectedDismissedExtraPlanGuids = ["dismissed-guid"];
    private static readonly string[] ExpectedHiddenLauncherIds = ["steam"];

    private sealed class FakeDialogs : IBridgeFileDialogService
    {
        public string? SavePath { get; set; }
        public string? OpenPath { get; set; }
        public Task<string?> SaveFileAsync(BridgeSaveFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult(SavePath);
        public Task<string?> OpenFileAsync(BridgeOpenFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult(OpenPath);
    }

    private static JsonElement Payload(object value)
        => JsonSerializer.SerializeToElement(value, BridgeRpc.JsonOpts);

    private static SettingsRpcHandler CreateHandler(
        SettingsService settings,
        FakeDialogs? dialogs = null,
        Action? refreshProfiles = null,
        Action? refreshHeavy = null,
        Func<bool, bool>? setStartup = null,
        Func<bool>? isStartupEnabled = null)
    {
        var loc = new LocalizationService();
        var actions = new SettingsRpcActions(
            RefreshAppPowerProfiles: refreshProfiles ?? (() => { }),
            RefreshHeavyAppDetection: refreshHeavy ?? (() => { }),
            RebuildJumpList: () => { },
            IsStartWithWindowsEnabled: isStartupEnabled ?? (() => false),
            SetStartWithWindows: setStartup ?? (enabled => enabled),
            UtcNow: () => new DateTime(2026, 9, 20, 12, 0, 0, DateTimeKind.Utc));
        return new SettingsRpcHandler(settings, loc, actions, dialogs ?? new FakeDialogs());
    }

    [Fact]
    public void Methods_match_settings_contract()
    {
        var handler = CreateHandler(TestSettings.Create());
        string[] expected =
        [
            "getSettings", "setAppearanceMode", "saveSettings", "setLanguage",
            "setStartWithWindows", "setStartMaximized", "setCloseToTray", "setAutoUpdateChecks",
            "setSilentAutoUpdates", "setUpdateChannel", "snoozeUpdate",
            "skipUpdateVersion", "exportSettings", "importSettings",
        ];

        Assert.Equal(expected.OrderBy(x => x), handler.Methods.OrderBy(x => x));
    }

    [Theory]
    [InlineData("{}","dark")]
    [InlineData("{\"appearanceMode\":\"light\"}","light")]
    [InlineData("{\"appearanceMode\":[\"blue\"]}","dark")]
    [InlineData("{\"appearanceMode\":true}","dark")]
    public void Read_legacy_and_invalid_mode_never_discards_unrelated_preferences(string json, string expected)
    {
        _ = TestSettings.Create(out string path);
        var fixture = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        fixture["startMaximized"] = Payload(true);
        File.WriteAllText(path, JsonSerializer.Serialize(fixture));
        var settings = new SettingsService(path);
        Assert.Equal(expected, settings.Current.AppearanceMode);
        Assert.True(settings.Current.StartMaximized);
    }

    [Fact]
    public async Task Appearance_mode_is_explicit_and_stale_general_saves_cannot_revert_it()
    {
        SettingsService settings = TestSettings.Create(out string path);
        var handler = CreateHandler(settings);
        var stale = Payload(settings.Current);
        await handler.HandleAsync("setAppearanceMode", Payload(new { appearanceMode = "light" }), default);
        await handler.HandleAsync("saveSettings", stale, default);
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal("light", saved.RootElement.GetProperty("appearanceMode").GetString());
        await Assert.ThrowsAsync<ArgumentException>(() => handler.HandleAsync("setAppearanceMode", Payload(new { appearanceMode = "orange" }), default));
        Assert.DoesNotContain("setThemeColor", handler.Methods);
    }

    [Fact]
    public async Task Concurrent_stale_saves_cannot_overwrite_an_explicit_mode_change()
    {
        var settings = TestSettings.Create(out string path);
        var handler = CreateHandler(settings);
        var stale = Payload(settings.Current);
        using var start = new ManualResetEventSlim(false);
        var requests = Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            start.Wait();
            if (i == 3) await handler.HandleAsync("setAppearanceMode", Payload(new { appearanceMode = "light" }), default);
            else await handler.HandleAsync("saveSettings", stale, default);
        })).ToArray();
        start.Set();
        await Task.WhenAll(requests);
        Assert.Equal("light", new SettingsService(path).Current.AppearanceMode);
    }

    [Theory]
    [InlineData("{}", "light")]
    [InlineData("{\"appearanceMode\":null}", "light")]
    [InlineData("{\"appearanceMode\":{\"bad\":2}}", "light")]
    [InlineData("{\"appearanceMode\":17}", "light")]
    [InlineData("{\"appearanceMode\":\"purple\"}", "light")]
    [InlineData("{\"appearanceMode\":\"dark\"}", "dark")]
    public async Task Import_restores_only_valid_explicit_modes_and_imports_other_preferences(string json, string expected)
    {
        SettingsService settings = TestSettings.Create(out string path);
        string backup = Path.Combine(Path.GetDirectoryName(path)!, "mode-import.json");
        using var source = JsonDocument.Parse(json);
        var body = source.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        body["startMaximized"] = Payload(true);
        await File.WriteAllTextAsync(backup, JsonSerializer.Serialize(body));
        var handler = CreateHandler(settings, new FakeDialogs { OpenPath = backup });
        await handler.HandleAsync("setAppearanceMode", Payload(new { appearanceMode = "light" }), default);
        var result = await handler.HandleAsync("importSettings", default, default);
        Assert.Equal(expected, Payload(result!).GetProperty("appearanceMode").GetString());
        Assert.True(settings.Current.StartMaximized);
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(expected, saved.RootElement.GetProperty("appearanceMode").GetString());
    }

    [Fact]
    public async Task SaveSettings_preserves_runtime_owned_state_and_refreshes_profiles()
    {
        SettingsService settings = TestSettings.Create();
        string localLauncherPath = Path.Combine(Path.GetTempPath(), "Games", "tool.exe");
        settings.Update(s =>
        {
            s.PlanGuidMap["Balanced"] = "machine-guid";
            s.DismissedExtraPlanGuids.Add("dismissed-guid");
            s.AutostartTaskSchemaVersion = 7;
            s.Language = "it";
            s.Widgets.Enabled = false;
            s.AutoUpdates.SnoozedUntilUtc = new DateTime(2026, 9, 21, 0, 0, 0, DateTimeKind.Utc);
            s.Launcher.CustomApps.Add(new CustomLauncherApp { Path = localLauncherPath });
            s.Launcher.HiddenIds.Add("steam");
        });
        int profiles = 0, heavy = 0;
        var handler = CreateHandler(settings, refreshProfiles: () => profiles++, refreshHeavy: () => heavy++);
        var incoming = new AppSettings
        {
            CloseToTray = false,
            Language = "",
            PlanGuidMap = new Dictionary<string, string> { ["Balanced"] = "foreign-guid" },
            AutostartTaskSchemaVersion = 0,
            Launcher = new LauncherSettings
            {
                CustomApps = [new CustomLauncherApp { Path = @"C:\Users\x\Downloads\evil.exe" }],
            },
        };

        object? result = await handler.HandleAsync("saveSettings", Payload(incoming), CancellationToken.None);

        Assert.False(settings.Current.CloseToTray);
        Assert.Equal("machine-guid", settings.Current.PlanGuidMap["Balanced"]);
        Assert.Equal(ExpectedDismissedExtraPlanGuids, settings.Current.DismissedExtraPlanGuids);
        Assert.Equal(7, settings.Current.AutostartTaskSchemaVersion);
        Assert.Equal("it", settings.Current.Language);
        Assert.False(settings.Current.Widgets.Enabled);
        Assert.Equal(localLauncherPath, Assert.Single(settings.Current.Launcher.CustomApps).Path);
        Assert.Equal(ExpectedHiddenLauncherIds, settings.Current.Launcher.HiddenIds);
        Assert.Equal(new DateTime(2026, 9, 21, 0, 0, 0, DateTimeKind.Utc),
            settings.Current.AutoUpdates.SnoozedUntilUtc);
        Assert.Equal(1, profiles);
        Assert.Equal(1, heavy);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task SetStartWithWindows_uses_injected_action_and_persists_effective_state()
    {
        SettingsService settings = TestSettings.Create();
        bool? requested = null;
        var handler = CreateHandler(settings, setStartup: enabled =>
        {
            requested = enabled;
            return false;
        });

        object? result = await handler.HandleAsync("setStartWithWindows", Payload(new { enabled = true }), CancellationToken.None);

        Assert.True(requested);
        Assert.False(settings.Current.StartWithWindows);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task SetStartWithWindows_disable_failure_keeps_real_enabled_state_and_returns_it()
    {
        SettingsService settings = TestSettings.Create();
        settings.Update(state => state.StartWithWindows = true);
        var handler = CreateHandler(
            settings,
            setStartup: _ => false,
            isStartupEnabled: () => true);

        object? result = await handler.HandleAsync("setStartWithWindows", Payload(new { enabled = false }), CancellationToken.None);

        Assert.True(settings.Current.StartWithWindows);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task SetStartWithWindows_disable_success_updates_settings_and_returns_disabled()
    {
        SettingsService settings = TestSettings.Create();
        settings.Update(state => state.StartWithWindows = true);
        var handler = CreateHandler(
            settings,
            setStartup: _ => true,
            isStartupEnabled: () => false);

        object? result = await handler.HandleAsync("setStartWithWindows", Payload(new { enabled = false }), CancellationToken.None);

        Assert.False(settings.Current.StartWithWindows);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task SetStartMaximized_updates_settings_and_returns_success()
    {
        SettingsService settings = TestSettings.Create();
        var handler = CreateHandler(settings);

        object? enabledResult = await handler.HandleAsync(
            "setStartMaximized",
            Payload(new { enabled = true }),
            CancellationToken.None);
        Assert.True(settings.Current.StartMaximized);
        using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(enabledResult, BridgeRpc.JsonOpts)))
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());

        object? disabledResult = await handler.HandleAsync(
            "setStartMaximized",
            Payload(new { enabled = false }),
            CancellationToken.None);
        Assert.False(settings.Current.StartMaximized);
        using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(disabledResult, BridgeRpc.JsonOpts)))
            Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task SetStartMaximized_rejects_missing_enabled()
    {
        var handler = CreateHandler(TestSettings.Create());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            handler.HandleAsync("setStartMaximized", Payload(new { }), CancellationToken.None));
    }

    [Fact]
    public async Task GetSettings_waits_asynchronously_for_slow_startup_query_and_returns_its_value()
    {
        SettingsService settings = TestSettings.Create();
        settings.Update(state => state.AutostartTaskSchemaVersion = 7);
        var queryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseQuery = new ManualResetEventSlim(false);
        var invocationReturned = new TaskCompletionSource<Task<object?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = CreateHandler(settings, isStartupEnabled: () =>
        {
            queryStarted.TrySetResult();
            releaseQuery.Wait();
            return true;
        });

        try
        {
            _ = Task.Run(() =>
                invocationReturned.TrySetResult(handler.HandleAsync("getSettings", default, CancellationToken.None)));

            await queryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task<object?> responseTask = await invocationReturned.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(responseTask.IsCompleted);

            releaseQuery.Set();
            object? response = await responseTask.WaitAsync(TimeSpan.FromSeconds(5));
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(response, BridgeRpc.JsonOpts));
            Assert.True(doc.RootElement.GetProperty("startWithWindows").GetBoolean());
            Assert.Equal("dark", doc.RootElement.GetProperty("theme").GetProperty("appearanceMode").GetString());
            Assert.False(settings.Current.StartWithWindows);
            Assert.Equal(7, settings.Current.AutostartTaskSchemaVersion);
        }
        finally
        {
            releaseQuery.Set();
        }
    }

    [Fact]
    public async Task GetSettings_propagates_startup_query_error_without_changing_settings()
    {
        SettingsService settings = TestSettings.Create();
        settings.Update(state => state.AutostartTaskSchemaVersion = 7);
        var handler = CreateHandler(settings, isStartupEnabled: () =>
            throw new InvalidOperationException("Startup query failed"));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.HandleAsync("getSettings", default, CancellationToken.None));

        Assert.Equal("Startup query failed", exception.Message);
        Assert.False(settings.Current.StartWithWindows);
        Assert.Equal(7, settings.Current.AutostartTaskSchemaVersion);
    }

    [Fact]
    public async Task GetSettings_pre_cancelled_request_does_not_run_startup_query()
    {
        int queryCalls = 0;
        var handler = CreateHandler(TestSettings.Create(), isStartupEnabled: () =>
        {
            Interlocked.Increment(ref queryCalls);
            return true;
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            handler.HandleAsync("getSettings", default, cancellation.Token));

        Assert.Equal(0, Volatile.Read(ref queryCalls));
    }

    [Fact]
    public async Task SkipUpdateVersion_rejects_empty_version()
    {
        var handler = CreateHandler(TestSettings.Create());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            handler.HandleAsync("skipUpdateVersion", Payload(new { version = "  v  " }), CancellationToken.None));
    }

    [Fact]
    public async Task ExportSettings_cancelled_keeps_filesystem_untouched()
    {
        var handler = CreateHandler(TestSettings.Create(), new FakeDialogs { SavePath = null });
        object? result = await handler.HandleAsync("exportSettings", default, CancellationToken.None);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("cancelled").GetBoolean());
    }
}


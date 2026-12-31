using System.Text.Json;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Features.Settings;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Tests;

public class SettingsRpcHandlerTests
{
    private static readonly string[] DefaultWebThemeCatalog = ["blue"];
    private static readonly string[] ExpectedDismissedExtraPlanGuids = ["dismissed-guid"];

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
        Func<bool?>? isStartupEnabled = null)
    {
        var loc = new LocalizationService();
        var actions = new SettingsRpcActions(
            GetWebTheme: () => new { color = "blue" },
            GetWebThemeCatalog: () => DefaultWebThemeCatalog,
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
            "getSettings", "setThemeColor", "saveSettings", "setLanguage",
            "setStartWithWindows", "setStartMaximized", "setCloseToTray", "exportSettings", "importSettings",
        ];

        Assert.Equal(expected.OrderBy(x => x), handler.Methods.OrderBy(x => x));
    }

    [Fact]
    public async Task SetThemeColor_persists_supported_themes_and_falls_back_to_blue_for_removed_colors()
    {
        SettingsService settings = TestSettings.Create();
        var handler = CreateHandler(settings);

        object? blackResult = await handler.HandleAsync(
            "setThemeColor",
            Payload(new { themeColor = "black" }),
            CancellationToken.None);
        Assert.Equal(AppThemeColor.Black, settings.Current.ThemeColor);
        using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(blackResult, BridgeRpc.JsonOpts)))
            Assert.Equal("black", doc.RootElement.GetProperty("themeColor").GetString());

        object? whiteResult = await handler.HandleAsync(
            "setThemeColor",
            Payload(new { themeColor = "white" }),
            CancellationToken.None);
        Assert.Equal(AppThemeColor.White, settings.Current.ThemeColor);
        using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(whiteResult, BridgeRpc.JsonOpts)))
            Assert.Equal("white", doc.RootElement.GetProperty("themeColor").GetString());

        object? legacyFallback = await handler.HandleAsync(
            "setThemeColor",
            Payload(new { themeColor = "custom", customColor = "#F008" }),
            CancellationToken.None);
        Assert.Equal(AppThemeColor.Blue, settings.Current.ThemeColor);
        using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(legacyFallback, BridgeRpc.JsonOpts)))
            Assert.Equal("blue", doc.RootElement.GetProperty("themeColor").GetString());
    }

    [Fact]
    public async Task SaveSettings_preserves_runtime_owned_state_and_refreshes_profiles()
    {
        SettingsService settings = TestSettings.Create();
        settings.Update(s =>
        {
            s.PlanGuidMap["Balanced"] = "machine-guid";
            s.CreatedPlanGuids.Add("aaaaaaaa-1111-2222-3333-444444444444");
            s.DismissedExtraPlanGuids.Add("dismissed-guid");
            s.AutostartTaskSchemaVersion = 7;
            s.Language = "it";
            s.AutoUpdates.SnoozedUntilUtc = new DateTime(2026, 9, 21, 0, 0, 0, DateTimeKind.Utc);
        });
        int profiles = 0, heavy = 0;
        var handler = CreateHandler(settings, refreshProfiles: () => profiles++, refreshHeavy: () => heavy++);
        var incoming = new AppSettings
        {
            CloseToTray = false,
            Language = "",
            PlanGuidMap = new Dictionary<string, string> { ["Balanced"] = "foreign-guid" },
            CreatedPlanGuids = new List<string> { "bbbbbbbb-1111-2222-3333-444444444444" },
            AutostartTaskSchemaVersion = 0,
        };

        object? result = await handler.HandleAsync("saveSettings", Payload(incoming), CancellationToken.None);

        Assert.False(settings.Current.CloseToTray);
        Assert.Equal("machine-guid", settings.Current.PlanGuidMap["Balanced"]);
        Assert.Equal("aaaaaaaa-1111-2222-3333-444444444444", Assert.Single(settings.Current.CreatedPlanGuids));
        Assert.Equal(ExpectedDismissedExtraPlanGuids, settings.Current.DismissedExtraPlanGuids);
        Assert.Equal(7, settings.Current.AutostartTaskSchemaVersion);
        Assert.Equal("it", settings.Current.Language);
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
    public async Task Installation_refusal_returns_actionable_localized_guidance_and_preserves_observed_state()
    {
        var settings = TestSettings.Create();
        var handler = CreateHandler(settings, setStartup: _ => throw new VoltManager.Features.SystemTools.StartupService.LocationRefusedException(),
            isStartupEnabled: () => true);
        var result = await handler.HandleAsync("setStartWithWindows", Payload(new { enabled = true }), CancellationToken.None);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("enabled").GetBoolean());
        Assert.Equal("useInstaller", doc.RootElement.GetProperty("noticeCode").GetString());
        Assert.Contains("programma di installazione", doc.RootElement.GetProperty("message").GetString());
        Assert.True(settings.Current.StartWithWindows);
    }

    [Fact]
    public async Task Unavailable_readback_keeps_saved_preference_and_returns_unknown()
    {
        var settings = TestSettings.Create();
        settings.Update(state => state.StartWithWindows = true);
        var handler = CreateHandler(settings, setStartup: _ => false, isStartupEnabled: () => null);
        var result = await handler.HandleAsync("setStartWithWindows", Payload(new { enabled = false }), CancellationToken.None);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("enabled").ValueKind);
        Assert.Equal("statusUnknown", doc.RootElement.GetProperty("noticeCode").GetString());
        Assert.Contains("verificare", doc.RootElement.GetProperty("message").GetString());
        Assert.True(settings.Current.StartWithWindows);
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
            Assert.Equal("blue", doc.RootElement.GetProperty("theme").GetProperty("color").GetString());
            Assert.False(settings.Current.StartWithWindows);
            Assert.Equal(7, settings.Current.AutostartTaskSchemaVersion);
        }
        finally
        {
            releaseQuery.Set();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetSettings_serializes_the_dashboard_readiness_fields(bool masterAutomationEnabled)
    {
        SettingsService settings = TestSettings.Create();
        settings.Update(state => state.MasterAutomationEnabled = masterAutomationEnabled);
        object? response = await CreateHandler(settings).HandleAsync("getSettings", default, CancellationToken.None);

        using var doc = JsonDocument.Parse(BridgeRpc.FormatSuccess("settings-fixture", response));
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        var snapshot = doc.RootElement.GetProperty("result").GetProperty("settings");
        Assert.Equal(masterAutomationEnabled, snapshot.GetProperty("masterAutomationEnabled").GetBoolean());
        Assert.Equal(new[] { "saver", "balanced", "performance" },
            snapshot.GetProperty("rules").EnumerateArray().Select(rule => rule.GetProperty("id").GetString()).ToArray());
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


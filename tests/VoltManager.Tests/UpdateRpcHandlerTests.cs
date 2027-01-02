using System.Text.Json;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Features.Settings;
using VoltManager.Features.Updates;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Tests;

public class UpdateRpcHandlerTests
{
    private static readonly string[] ExpectedUpdateMethods =
    [
        "checkForUpdates", "downloadUpdate", "getReleaseHistory", "setAutoUpdateChecks",
        "setSilentAutoUpdates", "setUpdateChannel", "skipUpdateVersion", "snoozeUpdate",
    ];

    private static JsonElement Payload(object value)
        => JsonSerializer.SerializeToElement(value, BridgeRpc.JsonOpts);

    [Fact]
    public void Methods_match_update_contract()
    {
        var handler = Create(settings: TestSettings.Create());
        Assert.Equal(
            ExpectedUpdateMethods,
            handler.Methods.OrderBy(x => x));
    }

    [Fact]
    public async Task Update_preferences_use_persisted_settings_without_network_requests()
    {
        var settings = TestSettings.Create();
        var handler = Create(settings: settings);
        await handler.HandleAsync("setUpdateChannel", Payload(new { channel = "preview" }), CancellationToken.None);
        await handler.HandleAsync("setSilentAutoUpdates", Payload(new { enabled = false }), CancellationToken.None);
        await handler.HandleAsync("snoozeUpdate", Payload(new { minutes = 60 }), CancellationToken.None);
        Assert.NotNull(settings.Current.AutoUpdates.SnoozedUntilUtc);

        await handler.HandleAsync("skipUpdateVersion", Payload(new { version = " v2.0.0 " }), CancellationToken.None);
        await handler.HandleAsync("setAutoUpdateChecks", Payload(new { enabled = false }), CancellationToken.None);

        AutoUpdateSettings saved = settings.Current.AutoUpdates;
        Assert.Equal("preview", saved.UpdateChannel);
        Assert.False(saved.SilentInstallEnabled);
        Assert.False(saved.Enabled);
        Assert.Equal("2.0.0", saved.SkippedVersion);
        Assert.Null(saved.SnoozedUntilUtc);
    }

    [Fact]
    public async Task DownloadUpdate_defers_before_network_when_heavy_app_active()
    {
        int downloads = 0, defers = 0;
        var handler = Create(
            heavy: () => true,
            download: (_, _) => { downloads++; return Task.FromResult(UpdateTestHelpers.CreateVerifiedDownload()); },
            defer: _ => defers++);

        object? result = await handler.HandleAsync(
            "downloadUpdate", Payload(new { url = "https://example/update.exe" }), CancellationToken.None);

        Assert.Equal(0, downloads);
        Assert.Equal(1, defers);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.True(doc.RootElement.GetProperty("deferred").GetBoolean());
        Assert.Equal("Strata", Assert.Single(doc.RootElement.GetProperty("apps").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task DownloadUpdate_rejects_url_not_approved_by_update_service()
    {
        int downloads = 0;
        var handler = Create(
            allowed: _ => false,
            download: (_, _) => { downloads++; return Task.FromResult(UpdateTestHelpers.CreateVerifiedDownload()); });

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(
            "downloadUpdate", Payload(new { url = "https://evil.example/update.exe" }), CancellationToken.None));

        Assert.Equal(0, downloads);
    }

    [Fact]
    public async Task DownloadUpdate_passes_rpc_cancellation_token_to_download()
    {
        using var cts = new CancellationTokenSource();
        CancellationToken observed = default;
        var handler = Create(download: (_, token) =>
        {
            observed = token;
            return Task.FromResult(UpdateTestHelpers.CreateVerifiedDownload());
        });

        await handler.HandleAsync(
            "downloadUpdate", Payload(new { url = "https://example/update.exe" }), cts.Token);

        Assert.Equal(cts.Token, observed);
    }

    [Fact]
    public async Task DownloadUpdate_launches_downloaded_installer_and_requests_exit()
    {
        string? launchedPath = null, launchedArgs = null;
        int exits = 0;
        var handler = Create(
            launch: (download, args, _) =>
            {
                launchedPath = download.Path;
                launchedArgs = args;
                return Task.CompletedTask;
            },
            exit: () => exits++);

        object? result = await handler.HandleAsync(
            "downloadUpdate", Payload(new { url = "https://example/update.exe" }), CancellationToken.None);

        Assert.EndsWith(".exe", launchedPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/update --pid ", launchedArgs);
        Assert.Contains("--lang it", launchedArgs);
        Assert.Equal(1, exits);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task DownloadUpdate_waits_for_setup_readiness_before_exit()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int exits = 0;
        var handler = Create(
            launch: (_, _, _) => ready.Task,
            exit: () => exits++);

        Task<object?> update = handler.HandleAsync(
            "downloadUpdate", Payload(new { url = "https://example/update.exe" }), CancellationToken.None);

        Assert.False(update.IsCompleted);
        Assert.Equal(0, exits);
        ready.SetResult();
        await update;
        Assert.Equal(1, exits);
    }

    [Fact]
    public async Task DownloadUpdate_failed_or_cancelled_setup_does_not_exit()
    {
        int exits = 0;
        var handler = Create(
            launch: (_, _, _) => Task.FromException(new TimeoutException("Setup not ready")),
            exit: () => exits++);

        await Assert.ThrowsAsync<TimeoutException>(() => handler.HandleAsync(
            "downloadUpdate", Payload(new { url = "https://example/update.exe" }), CancellationToken.None));
        Assert.Equal(0, exits);
    }

    [Fact]
    public async Task DownloadUpdate_committed_handoff_exits_even_if_rpc_is_cancelled()
    {
        using var cts = new CancellationTokenSource();
        int exits = 0;
        var handler = Create(
            launch: (_, _, _) =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            },
            exit: () => exits++);

        await handler.HandleAsync("downloadUpdate",
            Payload(new { url = "https://example/update.exe" }), cts.Token);
        Assert.Equal(1, exits);
    }

    [Fact]
    public async Task DownloadUpdate_rejects_parallel_install_attempt()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int downloads = 0;
        var handler = Create(
            download: (_, _) =>
            {
                downloads++;
                return Task.FromResult(UpdateTestHelpers.CreateVerifiedDownload());
            },
            launch: (_, _, _) => ready.Task);

        Task<object?> first = handler.HandleAsync(
            "downloadUpdate", Payload(new { url = "https://example/update.exe" }), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.HandleAsync(
            "downloadUpdate", Payload(new { url = "https://example/update.exe" }), CancellationToken.None));
        Assert.Equal(1, downloads);

        ready.SetResult();
        await first;
    }

    private const string DownloadRequest = """{"id":"manual","method":"downloadUpdate","payload":{"url":"https://example/update.exe"}}""";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Dashboard_retirement_detaches_reply_without_cancelling_the_one_install()
    {
        using var shutdown = new CancellationTokenSource();
        using var departed = new BridgeLifetime();
        using var reopened = new BridgeLifetime();
        var releaseDownload = Signal();
        var launcherEntered = Signal();
        var accepted = Signal();
        var exited = Signal();
        var tokens = new List<CancellationToken>();
        int downloads = 0, launches = 0, exits = 0;
        var handler = Create(shutdown: shutdown.Token,
            download: async (_, token) =>
            {
                downloads++;
                tokens.Add(token);
                await releaseDownload.Task.WaitAsync(token);
                return UpdateTestHelpers.CreateVerifiedDownload();
            },
            launch: async (_, _, token) =>
            {
                launches++;
                tokens.Add(token);
                launcherEntered.SetResult();
                await accepted.Task.WaitAsync(token);
            },
            exit: () => { exits++; exited.SetResult(); });
        var beforeHide = new BridgeRpcDispatcher([handler], method => method);
        var afterReopen = new BridgeRpcDispatcher([handler], method => method);

        Task<BridgeRpcDispatchResult> departing = beforeHide.DispatchAsync(DownloadRequest, departed.Token);
        departed.Dispose();
        // Detach the original call now, not when network/Setup eventually completes.
        Assert.Null((await departing.WaitAsync(Deadline)).ReplyJson);
        Assert.Equal(shutdown.Token, Assert.Single(tokens));
        async Task AssertBusy()
        {
            var duplicate = await afterReopen.DispatchAsync(DownloadRequest, reopened.Token).WaitAsync(Deadline);
            Assert.NotNull(duplicate.ReplyJson);
            using var reply = JsonDocument.Parse(duplicate.ReplyJson);
            Assert.False(reply.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("updateBusy", reply.RootElement.GetProperty("code").GetString());
        }
        await AssertBusy();
        releaseDownload.SetResult();
        await launcherEntered.Task.WaitAsync(Deadline);
        await AssertBusy();
        Assert.Equal(0, exits);
        accepted.SetResult();
        await exited.Task.WaitAsync(Deadline);
        // The native exit is queued. A click before that dispatcher callback must not re-launch.
        await AssertBusy();
        Assert.Equal((1, 1, 1), (downloads, launches, exits));
        Assert.All(tokens, token => Assert.Equal(shutdown.Token, token));
    }

    [Fact]
    public async Task Retiring_before_validation_finishes_cannot_start_background_work()
    {
        using var shutdown = new CancellationTokenSource();
        using var sender = new BridgeLifetime();
        int downloads = 0;
        var handler = Create(shutdown: shutdown.Token,
            allowed: _ => { sender.Dispose(); return true; },
            download: (_, _) => { downloads++; return Task.FromResult(UpdateTestHelpers.CreateVerifiedDownload()); });

        var result = await new BridgeRpcDispatcher([handler], method => method)
            .DispatchAsync(DownloadRequest, sender.Token);
        Assert.Null(result.ReplyJson);
        Assert.Equal(0, downloads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Actual_shutdown_cancels_the_download_or_pending_setup(bool duringDownload)
    {
        using var shutdown = new CancellationTokenSource();
        var blocked = Signal();
        var release = Signal();
        int launches = 0, exits = 0;
        var handler = Create(shutdown: shutdown.Token,
            download: async (_, token) =>
            {
                if (duringDownload)
                {
                    blocked.SetResult();
                    await release.Task.WaitAsync(token);
                }
                return UpdateTestHelpers.CreateVerifiedDownload();
            },
            launch: (_, _, token) =>
            {
                launches++;
                blocked.SetResult();
                return release.Task.WaitAsync(token);
            },
            exit: () => exits++);
        Task<object?> update = handler.HandleAsync("downloadUpdate", Payload(new { url = "https://example/update.exe" }), CancellationToken.None);
        await blocked.Task.WaitAsync(Deadline);
        shutdown.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => update.WaitAsync(Deadline));
        Assert.Equal(duringDownload ? 0 : 1, launches);
        Assert.Equal(0, exits);
    }

    [Fact]
    public async Task Shutdown_cannot_undo_an_already_committed_handoff()
    {
        using var shutdown = new CancellationTokenSource();
        int exits = 0;
        var handler = Create(shutdown: shutdown.Token,
            launch: (_, _, _) => { shutdown.Cancel(); return Task.CompletedTask; },
            exit: () => exits++);
        await handler.HandleAsync("downloadUpdate", Payload(new { url = "https://example/update.exe" }), CancellationToken.None);
        Assert.Equal(1, exits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Window_owner_releases_gate_on_post_download_deferral_or_launch_failure(bool deferFirst)
    {
        using var shutdown = new CancellationTokenSource();
        int downloads = 0, heavyChecks = 0, launches = 0, deferrals = 0, exits = 0;
        var fs = new TestUpdateFileSystem();
        var handler = Create(shutdown: shutdown.Token,
            download: (_, _) => { downloads++; return Task.FromResult(UpdateTestHelpers.CreateVerifiedDownload(fs)); },
            heavy: () => ++heavyChecks == 2 && deferFirst,
            defer: _ => deferrals++,
            launch: (_, _, _) => { launches++; return !deferFirst && launches == 1 ? Task.FromException(new TimeoutException()) : Task.CompletedTask; },
            exit: () => exits++);
        Task<object?> Run() => handler.HandleAsync("downloadUpdate", Payload(new { url = "https://example/update.exe" }), CancellationToken.None);
        if (deferFirst)
            await Run();
        else
            await Assert.ThrowsAsync<TimeoutException>(Run);
        Assert.Equal(0, exits);
        Assert.False(fs.FilePresent(fs.LastInstallerPath!));
        await Run();
        Assert.Equal((2, deferFirst ? 1 : 0, 1), (downloads, deferrals, exits));
    }

    [Fact]
    public async Task Legacy_setup_downgrade_presented_through_rpc_never_launches_or_exits()
    {
        const string url = "https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/VoltManagerSetup-2.0.0.exe";
        int downloads = 0, launches = 0, exits = 0;
        var handler = Create(download: (_, _) => { downloads++; throw new UpdateRequiresManualDownloadException(url); },
            launch: (_, _, _) => { launches++; return Task.CompletedTask; }, exit: () => exits++);
        object? response = await handler.HandleAsync("downloadUpdate", Payload(new { url }), CancellationToken.None);
        JsonElement json = JsonSerializer.SerializeToElement(response, BridgeRpc.JsonOpts);
        Assert.False(json.GetProperty("success").GetBoolean());
        Assert.True(json.GetProperty("manual").GetBoolean());
        Assert.Equal(url, json.GetProperty("url").GetString());
        Assert.Equal((1, 0, 0), (downloads, launches, exits));
    }

    [Theory]
    [InlineData("en", "Check for updates again.")]
    [InlineData("it", "Cerca di nuovo gli aggiornamenti.")]
    [InlineData("es", "Vuelve a buscar actualizaciones.")]
    [InlineData("zh", "重新检查更新")]
    public async Task Rejected_update_offer_returns_localized_guidance_without_diagnostics(
        string language, string expectation)
    {
        const string privateFixture = "FAKE-PRIVATE-OFFER";
        var loc = new LocalizationService();
        loc.SetLanguage(language);
        int downloads = 0;
        var handler = Create(loc: loc, allowed: _ => false,
            download: (_, _) => { downloads++; return Task.FromResult(UpdateTestHelpers.CreateVerifiedDownload()); });
        var dispatcher = new BridgeRpcDispatcher([handler], key => loc.T(key));
        var result = await dispatcher.DispatchAsync(
            """{"id":"private-id-fixture","method":"downloadUpdate","payload":{"url":"FAKE-PRIVATE-OFFER"}}""",
            CancellationToken.None);

        Assert.Equal(0, downloads);
        Assert.NotNull(result.ReplyJson);
        using var doc = JsonDocument.Parse(result.ReplyJson);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("updateOfferExpired", doc.RootElement.GetProperty("code").GetString());
        Assert.Contains(expectation, doc.RootElement.GetProperty("error").GetString());
        Assert.DoesNotContain(privateFixture, result.ReplyJson);
        Assert.NotNull(result.LogMessage);
        Assert.Contains("downloadUpdate", result.LogMessage);
        Assert.DoesNotContain("private-id-fixture", result.LogMessage);
        Assert.DoesNotContain(privateFixture, result.LogMessage);
    }

    [Fact]
    public async Task Update_read_replies_keep_typed_offers_and_release_content_but_not_status_prose()
    {
        const string hint = "FAKE-PRIVATE-CONTEXT";
        const string url = "https://example.invalid/releases/manual.exe";
        var offer = new UpdateInfo {
            Status = "ok", Message = hint, LatestVersion = "1.2.3-beta",
            DownloadKind = "manualInstaller", DownloadUrl = url, UpdateAvailable = true,
        };
        var history = new ReleaseHistory {
            Status = "norelease", Message = hint, Commits = [new CommitInfo { Message = "Authored commit" }],
        };
        var handler = Create(check: () => Task.FromResult(offer), history: () => Task.FromResult(history));
        var dispatcher = new BridgeRpcDispatcher([handler], key => key);

        var checkReply = await dispatcher.DispatchAsync("""{"id":"c","method":"checkForUpdates"}""", CancellationToken.None);
        Assert.NotNull(checkReply.ReplyJson);
        Assert.DoesNotContain(hint, checkReply.ReplyJson);
        using var check = JsonDocument.Parse(checkReply.ReplyJson);
        var offerResult = check.RootElement.GetProperty("result");
        Assert.Equal("ok", offerResult.GetProperty("status").GetString());
        Assert.Equal("manualInstaller", offerResult.GetProperty("downloadKind").GetString());
        Assert.Equal(url, offerResult.GetProperty("downloadUrl").GetString());
        Assert.Equal("1.2.3-beta", offerResult.GetProperty("latestVersion").GetString());

        var historyReply = await dispatcher.DispatchAsync("""{"id":"h","method":"getReleaseHistory"}""", CancellationToken.None);
        Assert.NotNull(historyReply.ReplyJson);
        Assert.DoesNotContain(hint, historyReply.ReplyJson);
        using var historyDoc = JsonDocument.Parse(historyReply.ReplyJson);
        var historyResult = historyDoc.RootElement.GetProperty("result");
        Assert.Equal("norelease", historyResult.GetProperty("status").GetString());
        Assert.Equal("Authored commit", historyResult.GetProperty("commits")[0].GetProperty("message").GetString());
        Assert.Equal(hint, offer.Message);
        Assert.Equal(hint, history.Message);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static UpdateRpcHandler Create(
        Func<bool>? heavy = null,
        Func<string, bool>? allowed = null,
        Func<string, CancellationToken, Task<VerifiedUpdateDownload>>? download = null,
        Action<string>? defer = null,
        Func<VerifiedUpdateDownload, string, CancellationToken, Task>? launch = null,
        Action? exit = null,
        CancellationToken? shutdown = null,
        SettingsService? settings = null,
        LocalizationService? loc = null,
        Func<Task<UpdateInfo>>? check = null,
        Func<Task<ReleaseHistory>>? history = null)
        => new(loc ?? new LocalizationService(), new UpdateRpcActions(
            CheckForUpdates: check ?? (() => Task.FromResult(new UpdateInfo())),
            GetReleaseHistory: history ?? (() => Task.FromResult(new ReleaseHistory())),
            IsDownloadUrlAllowed: allowed ?? (_ => true),
            DownloadUpdate: download ?? ((_, _) => Task.FromResult(UpdateTestHelpers.CreateVerifiedDownload())),
            IsHeavyAppSessionActive: heavy ?? (() => false),
            GetHeavyAppNames: () => ["Strata"],
            DeferUpdateUntilGameEnds: defer ?? (_ => { }),
            LaunchInstaller: launch ?? ((_, _, _) => Task.CompletedTask),
            RequestExit: exit ?? (() => { })), shutdown, settings);
}

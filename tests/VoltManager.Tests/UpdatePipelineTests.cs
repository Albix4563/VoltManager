using System.Net;
using System.Net.Http;
using System.IO;
using System.Text;
using VoltManager.Models;
using VoltManager.Features.Settings;
using VoltManager.Features.Updates;

namespace VoltManager.Tests;

public sealed class UpdatePipelineTests
{
    [Theory]
    [InlineData("stable", "v2.0.0", false, true)]
    [InlineData("preview", "v2.0.0-beta.1", true, true)]
    [InlineData("preview", "v2.0.0-alpha.1", true, false)]
    [InlineData("dev", "v2.0.0-alpha.1", true, true)]
    [InlineData("dev", "v2.0.0-beta.1", true, false)]
    public void Channel_policy_matches_expected_release(string channel, string tag, bool prerelease, bool expected)
    {
        UpdateChannelPolicy policy = UpdateChannelPolicy.Parse(channel);
        var release = new GitHubReleaseRecord(tag, null, null, null, null, prerelease, Array.Empty<GitHubReleaseAsset>());

        Assert.Equal(expected, policy.Matches(release));
    }

    [Theory]
    [InlineData("stable", "main")]
    [InlineData("preview", "Preview")]
    [InlineData("dev", "Dev")]
    public void Channel_policy_preserves_branch_mapping(string channel, string branch)
        => Assert.Equal(branch, UpdateChannelPolicy.Parse(channel).Branch);

    [Fact]
    public async Task Github_client_reports_rate_limit_and_disposes_response_content()
    {
        var content = new TrackingContent("{}");
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage((HttpStatusCode)429) { Content = content }));
        var client = new GitHubUpdateClient(http);

        UpdateRemoteResult<GitHubReleaseRecord?> result = await client.GetLatestReleaseAsync(
            "owner/repo", UpdateChannelPolicy.Parse("stable"), CancellationToken.None);

        Assert.Equal(UpdateRemoteStatus.RateLimited, result.Status);
        Assert.True(content.Disposed);
    }

    [Theory]
    [InlineData(403, "0", false, true)]
    [InlineData(403, null, true, true)]
    [InlineData(403, null, false, false)]
    [InlineData(403, "42", false, false)]
    [InlineData(429, null, false, true)]
    public async Task Github_client_classifies_rate_limits(
        int statusCode,
        string? rateLimitRemaining,
        bool retryAfter,
        bool expectedRateLimited)
    {
        using var http = new HttpClient(new StubHandler(_ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)statusCode)
            {
                Content = new StringContent("{}"),
            };
            if (rateLimitRemaining is not null)
                response.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", rateLimitRemaining);
            if (retryAfter)
                response.Headers.TryAddWithoutValidation("Retry-After", "60");
            return response;
        }));
        var client = new GitHubUpdateClient(http);

        UpdateRemoteResult<GitHubReleaseRecord?> result = await client.GetLatestReleaseAsync(
            "owner/repo", UpdateChannelPolicy.Parse("stable"), CancellationToken.None);

        Assert.Equal(expectedRateLimited ? UpdateRemoteStatus.RateLimited : UpdateRemoteStatus.Error, result.Status);
        Assert.Equal(statusCode, result.StatusCode);
    }

    [Fact]
    public async Task Github_client_reports_offline_without_throwing()
    {
        using var http = new HttpClient(new StubHandler(_ => throw new HttpRequestException("offline")));
        var client = new GitHubUpdateClient(http);

        UpdateRemoteResult<GitHubReleaseRecord?> result = await client.GetLatestReleaseAsync(
            "owner/repo", UpdateChannelPolicy.Parse("stable"), CancellationToken.None);

        Assert.Equal(UpdateRemoteStatus.Offline, result.Status);
    }

    [Fact]
    public async Task Service_requests_commits_only_for_a_newer_release()
    {
        int commitRequests = 0;
        using var http = new HttpClient(new StubHandler(request =>
        {
            bool isRelease = request.RequestUri!.AbsolutePath.EndsWith("/latest", StringComparison.Ordinal);
            if (!isRelease) commitRequests++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(isRelease
                    ? """{"tag_name":"v1.0.0","name":"Release","prerelease":false,"assets":[]}"""
                    : "[]", Encoding.UTF8, "application/json"),
            };
        }));
        using var current = CreateService(http, new MemoryUpdateFileSystem(), "1.0.0");
        using var older = CreateService(http, new MemoryUpdateFileSystem(), "0.9.0");

        Assert.False((await current.CheckForUpdatesAsync()).UpdateAvailable);
        Assert.Equal(0, commitRequests);
        Assert.True((await older.CheckForUpdatesAsync()).UpdateAvailable);
        Assert.Equal(1, commitRequests);
    }

    [Fact]
    public async Task Service_reports_available_release_without_installer_asset_explicitly()
    {
        const string releaseJson = """
        {"tag_name":"v99.0.0","name":"Release","body":"notes","published_at":"2026-09-21T00:00:00Z","html_url":"https://example/release","prerelease":false,"assets":[]}
        """;
        const string commitsJson = "[]";
        using var http = new HttpClient(new StubHandler(request =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/latest", StringComparison.Ordinal)
                    ? releaseJson
                    : commitsJson, Encoding.UTF8, "application/json"),
            }));
        var fs = new MemoryUpdateFileSystem();
        using UpdateService service = CreateService(http, fs, currentVersion: "1.0.0");

        UpdateInfo info = await service.CheckForUpdatesAsync();

        Assert.Equal("ok", info.Status);
        Assert.True(info.UpdateAvailable);
        Assert.Null(info.DownloadUrl);
        Assert.Contains("installer", info.Message!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Service_only_approves_installer_urls_from_its_own_release_checks()
    {
        const string installerUrl = "https://github.com/Albix4563/VoltManager/releases/download/v99.0.0/VoltManagerSetup.exe";
        const string checksumsUrl = "https://github.com/Albix4563/VoltManager/releases/download/v99.0.0/SHA256SUMS";
        bool offline = false;
        const string releaseJson = """
        {"tag_name":"v99.0.0","name":"Release","body":"notes","published_at":"2026-09-21T00:00:00Z","html_url":"https://github.com/Albix4563/VoltManager/releases/tag/v99.0.0","prerelease":false,"assets":[{"name":"VoltManagerSetup.exe","browser_download_url":"https://github.com/Albix4563/VoltManager/releases/download/v99.0.0/VoltManagerSetup.exe"},{"name":"SHA256SUMS","browser_download_url":"https://github.com/Albix4563/VoltManager/releases/download/v99.0.0/SHA256SUMS"}]}
        """;
        using var http = new HttpClient(new StubHandler(request =>
            offline
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/latest", StringComparison.Ordinal)
                        ? releaseJson
                        : "[]", Encoding.UTF8, "application/json"),
                }));
        using UpdateService service = CreateService(http, new MemoryUpdateFileSystem(), "1.0.0");

        Assert.False(service.IsKnownReleaseAssetUrl(installerUrl));
        UpdateInfo info = await service.CheckForUpdatesAsync();

        Assert.Equal(installerUrl, info.DownloadUrl);
        Assert.True(service.IsKnownReleaseAssetUrl(installerUrl));
        Assert.True(service.IsKnownReleaseAssetUrl(checksumsUrl));
        Assert.False(service.IsKnownReleaseAssetUrl("https://evil.example/VoltManagerSetup.exe"));

        // A later failing background check must not revoke the URL the UI already holds.
        offline = true;
        try { await service.CheckForUpdatesAsync(); } catch { }
        Assert.True(service.IsKnownReleaseAssetUrl(installerUrl));
    }

    [Fact]
    public async Task Portable_update_uses_the_matching_zip_from_the_selected_release()
    {
        const string prefix = "https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/";
        const string archive = "VoltManager-portable-2.0.0-win-x64.zip";
        const string release = """
            {"tag_name":"v2.0.0","prerelease":false,"assets":[
              {"name":"VoltManagerSetup-2.0.0.exe","browser_download_url":"https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/VoltManagerSetup-2.0.0.exe"},
              {"name":"VoltManager-portable-1.0.0-win-x64.zip","browser_download_url":"https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/VoltManager-portable-1.0.0-win-x64.zip"},
              {"name":"VoltManager-portable-2.0.0-win-x64.zip","browser_download_url":"https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/VoltManager-portable-2.0.0-win-x64.zip"}]}
            """;
        using var http = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/latest", StringComparison.Ordinal) ? release : "[]"),
        }));
        using var service = CreateService(http, new MemoryUpdateFileSystem(), "1.0.0", UpdateInstallKind.Portable);
        UpdateInfo info = await service.CheckForUpdatesAsync();
        Assert.True(info.UpdateAvailable);
        Assert.Equal(prefix + archive, info.DownloadUrl);
    }

    [Fact]
    public async Task Portable_offer_deferred_by_a_game_reappears_without_preparing_an_installer()
    {
        bool game = false;
        int checks = 0, assetTransfers = 0;
        const string zip = "https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/VoltManager-portable-2.0.0-win-x64.zip";
        using var http = new HttpClient(new StubHandler(request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/latest", StringComparison.Ordinal))
            {
                if (++checks == 1) game = true;
                return new(HttpStatusCode.OK) { Content = new StringContent("""
                    {"tag_name":"v2.0.0","assets":[{"name":"VoltManager-portable-2.0.0-win-x64.zip","browser_download_url":"https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/VoltManager-portable-2.0.0-win-x64.zip"}]}
                    """) };
            }
            if (!path.EndsWith("/commits", StringComparison.Ordinal)) assetTransfers++;
            return new(HttpStatusCode.OK) { Content = new StringContent("[]") };
        }));
        var settings = TestSettings.Create();
        using var updates = new UpdateService(settings, http, new MemoryUpdateFileSystem(), TimeSpan.FromSeconds(1), () => "1.0.0", false, () => UpdateInstallKind.Portable);
        using var coordinator = new UpdateCoordinator(updates, settings, () => game);
        var offers = new List<UpdateInfo>();
        int requests = 0;
        coordinator.UpdateAvailable += offers.Add;
        coordinator.InstallRequested += package => { requests++; package.Dispose(); };
        coordinator.Start();
        await coordinator.CheckNowAsync(automatic: true);
        Assert.Empty(offers);
        game = false;
        await coordinator.NotifyProtectedWorkloadChangedAsync(active: false);
        var offered = Assert.Single(offers);
        Assert.Equal("portableZip", offered.DownloadKind);
        Assert.Equal(zip, offered.DownloadUrl);
        Assert.Equal((2, 0, 0), (checks, assetTransfers, requests));
    }

    [Fact]
    public async Task Installer_with_v1_release_marker_but_no_pe_capability_is_cached_as_manual()
    {
        const string installer = "https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/VoltManagerSetup-2.0.0.exe";
        const string manifest = """
            {"tag_name":"v2.0.0","assets":[
              {"name":"VoltManagerSetup-2.0.0.exe","browser_download_url":"https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/VoltManagerSetup-2.0.0.exe"},
              {"name":"SHA256SUMS","browser_download_url":"https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/SHA256SUMS"},
              {"name":"VoltManagerUpdateUiProtocol-v1.txt","browser_download_url":"https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/VoltManagerUpdateUiProtocol-v1.txt"}]}
            """;
        byte[] harmless = Encoding.ASCII.GetBytes("This is not a PE");
        string checksums = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(harmless)) + "  VoltManagerSetup-2.0.0.exe\n";
        int transfers = 0;
        using var http = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.AbsoluteUri switch
            {
                installer => CountDownload(),
                var path when path.EndsWith("/SHA256SUMS", StringComparison.Ordinal) => new StringContent(checksums),
                var path when path.EndsWith("/latest", StringComparison.Ordinal) => new StringContent(manifest),
                _ => new StringContent("[]"),
            },
        }));
        ByteArrayContent CountDownload() { transfers++; return new(harmless); }
        using var service = CreateService(http, new TestUpdateFileSystem(), "1.0.0");
        Assert.Equal("inApp", (await service.CheckForUpdatesAsync()).DownloadKind);
        await Assert.ThrowsAsync<UpdateRequiresManualDownloadException>(() => service.DownloadUpdateAsync(installer));
        Assert.Equal("manualInstaller", (await service.CheckForUpdatesAsync()).DownloadKind);
        Assert.False(service.IsInAppUpdateUrl(installer));
        await Assert.ThrowsAsync<UpdateRequiresManualDownloadException>(() => service.DownloadUpdateAsync(installer));
        Assert.Equal(1, transfers);
    }

    [Fact]
    public async Task Downloader_timeout_removes_partial_file()
    {
        var fs = new MemoryUpdateFileSystem();
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingReadStream()),
        }));
        var downloader = new UpdateDownloadClient(http, fs, TimeSpan.FromMilliseconds(40));

        await Assert.ThrowsAsync<TimeoutException>(() => downloader.DownloadAsync(
            "https://example/update.exe",
            "VoltManagerSetup.exe",
            "https://example/SHA256SUMS",
            null,
            CancellationToken.None));

        Assert.True(fs.DeleteCalled);
        Assert.False(fs.HasInstaller);
    }

    [Fact]
    public async Task Downloader_cancellation_propagates_and_removes_partial_file()
    {
        var fs = new MemoryUpdateFileSystem();
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingReadStream()),
        }));
        var downloader = new UpdateDownloadClient(http, fs, TimeSpan.FromSeconds(5));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloader.DownloadAsync(
            "https://example/update.exe",
            "VoltManagerSetup.exe",
            "https://example/SHA256SUMS",
            null,
            cts.Token));

        Assert.True(fs.DeleteCalled);
        Assert.False(fs.HasInstaller);
    }

    private static UpdateService CreateService(HttpClient http, IUpdateFileSystem fs, string currentVersion, UpdateInstallKind installKind = UpdateInstallKind.Installed)
    {
        string settingsPath = Path.Combine(Path.GetTempPath(), $"voltmanager-update-pipeline-{Guid.NewGuid():N}.json");
        var settings = new SettingsService(settingsPath);
        return new UpdateService(settings, http, fs, TimeSpan.FromMilliseconds(100), () => currentVersion, ownsHttpClient: false, installKind: () => installKind);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _send;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> send) => _send = send;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_send(request));
    }

    private sealed class TrackingContent : StringContent
    {
        public TrackingContent(string content) : base(content) { }
        public bool Disposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class StallingReadStream : Stream
    {
        private bool _sentInitial;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentInitial)
            {
                _sentInitial = true;
                buffer.Span[0] = 1;
                return 1;
            }
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class MemoryUpdateFileSystem : IUpdateFileSystem
    {
        private MemoryStream? _stream;
        private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
        public string UpdatesBasePath => @"C:\ProgramData\VoltManager\Updates";
        public bool DeleteCalled { get; private set; }
        public bool HasInstaller => _stream != null;
        public bool DirectoryExists(string path) => _directories.Contains(path);
        public void CreateDirectory(string path) => _directories.Add(path);
        public void ApplyProtectedDirectoryAcl(string path) { }
        public bool HasProtectedDownloadPath(string runDirectory, string? installer) => true;
        public Stream CreateInstallerFile(string path) => _stream = new MemoryStream();
        public void DeleteInstallerFile(string path)
        {
            _stream?.Dispose();
            _stream = null;
        }
        public void DeleteEmptyDirectory(string path)
        {
            if (_stream != null) throw new IOException("Directory not empty.");
            DeleteCalled = true;
            _directories.Remove(path);
        }
    }
}

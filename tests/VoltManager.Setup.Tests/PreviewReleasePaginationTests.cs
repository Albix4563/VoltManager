using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using VoltManager.Setup.Engine;

namespace VoltManager.Setup.Tests;

public sealed class PreviewReleasePaginationTests
{
    [Fact]
    public async Task Setup_finds_first_beta_after_twenty_five_alpha_releases_before_touching_staging()
    {
        const string expectedChecksum = "https://example.test/first.sha";
        var found = new InvalidOperationException("Observed selection, no download");
        using var handler = new PagedHandler((uri, call, _) => call switch
        {
            1 => Releases(Alpha(1, 20), next: true),
            2 => Releases(Alpha(21, 5).Concat([Beta("v2.0.0-beta.2", expectedChecksum), Beta("v2.0.0-beta.1", "https://example.test/older.sha")])),
            3 when uri.AbsoluteUri == expectedChecksum => throw found,
            _ => throw new InvalidOperationException("Unexpected HTTP request"),
        });

        var observed = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CreateClient(handler).DownloadLatestAsync(_ => { }, CancellationToken.None));

        Assert.Same(found, observed);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("https://api.github.com/repos/Albix4563/VoltManager/releases?per_page=20&page=2", handler.Requests[1].AbsoluteUri);
    }

    [Fact]
    public async Task Setup_follows_next_after_short_page_and_uses_beta_even_if_quota_is_now_zero()
    {
        const string expectedChecksum = "https://example.test/preview.sha";
        var found = new InvalidOperationException("Observed selection, no download");
        using var handler = new PagedHandler((uri, call, _) => call switch
        {
            1 => Releases([Beta("v4.0.0-alpha-beta", "https://example.test/wrong.sha")], next: true),
            2 => Releases([Beta("v3.0.0-rc", "https://example.test/wrong.sha"), Beta("v2.0.0-beta", expectedChecksum)],
                next: true, exhausted: true),
            3 when uri.AbsoluteUri == expectedChecksum => throw found,
            _ => throw new InvalidOperationException("Unexpected HTTP request"),
        });

        var observed = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CreateClient(handler).DownloadLatestAsync(_ => { }, CancellationToken.None));
        Assert.Same(found, observed);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Theory]
    [InlineData(false, false, 1, false)]
    [InlineData(false, true, 1, false)]
    [InlineData(true, false, 10, false)]
    [InlineData(true, true, 1, true)]
    public async Task Setup_stops_at_end_of_list_cap_or_exhausted_quota(bool next, bool exhausted, int expectedCalls, bool rateLimited)
    {
        using var handler = new PagedHandler((_, _, _) => Releases(Alpha(1, 20), next, exhausted));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CreateClient(handler).DownloadLatestAsync(_ => { }, CancellationToken.None));

        Assert.Equal(expectedCalls, handler.Requests.Count);
        Assert.Equal(rateLimited, error.InnerException is HttpRequestException);
        if (!rateLimited) Assert.Equal(I18n.T("err_preview_norelease"), error.Message);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(403)]
    public async Task Setup_does_not_retry_later_http_errors(int code)
    {
        using var handler = new PagedHandler((_, call, _) => call == 1
            ? Releases(Alpha(1, 1), next: true)
            : new HttpResponseMessage((HttpStatusCode)code));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CreateClient(handler).DownloadLatestAsync(_ => { }, CancellationToken.None));

        Assert.Equal(2, handler.Requests.Count);
        Assert.True(error.InnerException is HttpRequestException);
    }

    [Fact]
    public async Task Setup_propagates_cancellation_without_requesting_another_page()
    {
        using var cancel = new CancellationTokenSource();
        using var handler = new PagedHandler((_, _, _) =>
        {
            cancel.Cancel();
            return Releases(Alpha(1, 1), next: true);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateClient(handler).DownloadLatestAsync(_ => { }, cancel.Token));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Setup_refuses_malformed_metadata_or_an_invalid_first_beta_without_falling_back(bool invalidJson)
    {
        using var handler = new PagedHandler((_, call, _) => call switch
        {
            1 => Releases(Alpha(1, 1), next: true),
            2 when invalidJson => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") },
            2 => Releases(["{\"tag_name\":\"v2.0.0-beta\"}"], next: true),
            _ => throw new InvalidOperationException("Unexpected HTTP request"),
        });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CreateClient(handler).DownloadLatestAsync(_ => { }, CancellationToken.None));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(invalidJson ? I18n.T("err_preview_download") + " JSON release non valido." : I18n.T("err_preview_noasset"),
            error.Message);
    }

    private static GitHubPreviewReleaseClient CreateClient(PagedHandler handler) =>
        new(() => new HttpClient(handler, disposeHandler: false), "unused-test-path",
            runDirectoryFactory: _ => throw new InvalidOperationException("No setup staging expected"));

    private static IEnumerable<string> Alpha(int start, int count) =>
        Enumerable.Range(start, count).Select(i => "{\"tag_name\":\"v3.0." + i + "-alpha\"}");

    private static string Beta(string tag, string checksum) =>
        "{\"tag_name\":\"" + tag + "\",\"assets\":[" +
        "{\"name\":\"setup.exe\",\"browser_download_url\":\"https://example.test/never.exe\"}," +
        "{\"name\":\"SHA256SUMS\",\"browser_download_url\":\"" + checksum + "\"}]}";

    private static HttpResponseMessage Releases(IEnumerable<string> releases, bool next = false, bool exhausted = false)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[" + string.Join(",", releases) + "]"),
        };
        response.Headers.TryAddWithoutValidation("Link", next
            ? "<https://unused.invalid/last>; rel=\"last\", <https://unused.invalid/ignored>; rel=\"next\""
            : "<https://unused.invalid/previous>; rel=\"prev\"");
        if (exhausted)
            response.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
        return response;
    }

    private sealed class PagedHandler(Func<Uri, int, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request.RequestUri!, Requests.Count, cancellationToken));
        }
    }
}

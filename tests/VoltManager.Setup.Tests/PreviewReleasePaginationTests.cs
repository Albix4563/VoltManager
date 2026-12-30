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

    private static GitHubPreviewReleaseClient CreateClient(PagedHandler handler) =>
        new(() => new HttpClient(handler, disposeHandler: false), "unused-test-path",
            runDirectoryFactory: _ => throw new InvalidOperationException("No setup staging expected"));

    private static IEnumerable<string> Alpha(int start, int count) =>
        Enumerable.Range(start, count).Select(i => "{\"tag_name\":\"v3.0." + i + "-alpha\"}");

    private static string Beta(string tag, string checksum) =>
        "{\"tag_name\":\"" + tag + "\",\"assets\":[" +
        "{\"name\":\"setup.exe\",\"browser_download_url\":\"https://example.test/never.exe\"}," +
        "{\"name\":\"SHA256SUMS\",\"browser_download_url\":\"" + checksum + "\"}]}";

    private static HttpResponseMessage Releases(IEnumerable<string> releases, bool next = false)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[" + string.Join(",", releases) + "]"),
        };
        if (next)
            response.Headers.TryAddWithoutValidation("Link", "<https://unused.invalid/ignored>; rel=\"next\"");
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

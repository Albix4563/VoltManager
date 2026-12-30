using System.Net;
using System.Net.Http;
using VoltManager.Features.Updates;

namespace VoltManager.Tests;

public sealed class GitHubReleasePaginationTests
{
    [Fact]
    public async Task App_finds_first_preview_release_after_twenty_five_alpha_releases()
    {
        using var handler = new PagedHandler((_, page, _) => page switch
        {
            1 => Releases(Alpha(1, 20), next: true),
            2 => Releases(Alpha(21, 5).Concat([("v2.0.0-beta.2", true), ("v2.0.0-beta.1", true)])),
            _ => throw new InvalidOperationException("Unexpected HTTP request"),
        });
        using var http = new HttpClient(handler);
        var client = new GitHubUpdateClient(http);
        var release = await client.GetLatestReleaseAsync("owner/repo", UpdateChannelPolicy.Parse("preview"), CancellationToken.None);

        Assert.Equal("v2.0.0-beta.2", release.Value?.TagName);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://api.github.com/repos/owner/repo/releases?per_page=20&page=2", handler.Requests[1].AbsoluteUri);
    }

    private static IEnumerable<(string Tag, bool Prerelease)> Alpha(int start, int count) =>
        Enumerable.Range(start, count).Select(i => ($"v3.0.{i}-alpha", true));

    private static HttpResponseMessage Releases(IEnumerable<(string Tag, bool Prerelease)> tags, bool next = false)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(
                tags.Select(release => new { tag_name = release.Tag, prerelease = release.Prerelease }))),
        };
        if (next)
            response.Headers.TryAddWithoutValidation("Link", "<https://unused.invalid/ignored>; rel=\"next\"");
        return response;
    }

    private sealed class PagedHandler(Func<HttpRequestMessage, int, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request, Requests.Count, cancellationToken));
        }
    }
}

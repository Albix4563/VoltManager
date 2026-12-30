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

    [Fact]
    public async Task App_follows_next_after_short_page_and_keeps_existing_preview_tag_policy()
    {
        using var handler = new PagedHandler((_, page, _) => page switch
        {
            1 => Releases([("v4.0.0-beta", false), ("v4.0.0-alpha", true)], next: true),
            2 => Releases([("v3.0.0-rc", true), ("v3.0.0-beta", true)], next: true, exhausted: true),
            _ => throw new InvalidOperationException("Unexpected HTTP request"),
        });
        using var http = new HttpClient(handler);
        var release = await new GitHubUpdateClient(http).GetLatestReleaseAsync(
            "owner/repo", UpdateChannelPolicy.Parse("preview"), CancellationToken.None);

        Assert.Equal("v3.0.0-rc", release.Value?.TagName);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(false, false, 1, false)]
    [InlineData(false, true, 1, false)]
    [InlineData(true, false, 10, false)]
    [InlineData(true, true, 1, true)]
    public async Task App_stops_at_end_of_list_cap_or_exhausted_quota(bool next, bool exhausted, int expectedCalls, bool rateLimited)
    {
        using var handler = new PagedHandler((_, _, _) => Releases(Alpha(1, 20), next, exhausted));
        using var http = new HttpClient(handler);
        var release = await new GitHubUpdateClient(http).GetLatestReleaseAsync(
            "owner/repo", UpdateChannelPolicy.Parse("preview"), CancellationToken.None);

        Assert.Equal(expectedCalls, handler.Requests.Count);
        Assert.Null(release.Value);
        Assert.Equal(rateLimited ? UpdateRemoteStatus.RateLimited : UpdateRemoteStatus.Ok, release.Status);
    }

    [Theory]
    [InlineData(429, false, true)]
    [InlineData(403, true, true)]
    [InlineData(403, false, false)]
    public async Task App_does_not_retry_later_http_errors(int code, bool retryAfter, bool rateLimited)
    {
        using var handler = new PagedHandler((_, page, _) =>
        {
            if (page == 1) return Releases(Alpha(1, 1), next: true);
            var error = new HttpResponseMessage((HttpStatusCode)code);
            error.Headers.TryAddWithoutValidation("Link", "<https://unused.invalid/ignored>; rel=\"next\"");
            if (retryAfter) error.Headers.TryAddWithoutValidation("Retry-After", "60");
            return error;
        });
        using var http = new HttpClient(handler);
        var release = await new GitHubUpdateClient(http).GetLatestReleaseAsync(
            "owner/repo", UpdateChannelPolicy.Parse("preview"), CancellationToken.None);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(code, release.StatusCode);
        Assert.Equal(rateLimited ? UpdateRemoteStatus.RateLimited : UpdateRemoteStatus.Error, release.Status);
    }

    [Fact]
    public async Task App_propagates_cancellation_without_requesting_another_page()
    {
        using var cancel = new CancellationTokenSource();
        using var handler = new PagedHandler((_, _, _) =>
        {
            cancel.Cancel();
            return Releases(Alpha(1, 1), next: true);
        });
        using var http = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new GitHubUpdateClient(http).GetLatestReleaseAsync(
            "owner/repo", UpdateChannelPolicy.Parse("preview"), cancel.Token));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("stable", "/repos/owner/repo/releases/latest")]
    [InlineData("dev", "/repos/owner/repo/releases?per_page=10")]
    [InlineData("history", "/repos/owner/repo/releases?per_page=100")]
    public async Task App_keeps_other_release_requests_single_page(string channel, string expectedPath)
    {
        using var handler = new PagedHandler((_, _, _) => channel == "stable"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"tag_name\":\"v3.0.0\"}") }
            : Releases(Alpha(1, 1), next: true));
        using var http = new HttpClient(handler);
        var client = new GitHubUpdateClient(http);
        if (channel == "history") await client.GetReleasesAsync("owner/repo", 100, CancellationToken.None);
        else await client.GetLatestReleaseAsync("owner/repo", UpdateChannelPolicy.Parse(channel), CancellationToken.None);
        Assert.Equal(expectedPath, Assert.Single(handler.Requests).PathAndQuery);
    }

    private static IEnumerable<(string Tag, bool Prerelease)> Alpha(int start, int count) =>
        Enumerable.Range(start, count).Select(i => ($"v3.0.{i}-alpha", true));

    private static HttpResponseMessage Releases(IEnumerable<(string Tag, bool Prerelease)> tags, bool next = false, bool exhausted = false)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(
                tags.Select(release => new { tag_name = release.Tag, prerelease = release.Prerelease }))),
        };
        response.Headers.TryAddWithoutValidation("Link", next
            ? "<https://unused.invalid/last>; rel=\"last\", <https://unused.invalid/ignored>; rel=\"next\""
            : "<https://unused.invalid/previous>; rel=\"prev\"");
        if (exhausted)
            response.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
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

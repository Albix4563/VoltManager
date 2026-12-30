using System.Net;
using System.Net.Http;
using System.Text.Json;
using VoltManager.Models;
using VoltManager.Updates;

namespace VoltManager.Features.Updates;

internal enum UpdateRemoteStatus
{
    Ok,
    NotFound,
    RateLimited,
    Offline,
    Error,
}

internal sealed record UpdateRemoteResult<T>(UpdateRemoteStatus Status, T? Value = default, int? StatusCode = null)
{
    internal static UpdateRemoteResult<T> Ok(T value) => new(UpdateRemoteStatus.Ok, value);
}

internal sealed record GitHubReleaseAsset(string Name, string? DownloadUrl);

internal sealed record GitHubReleaseRecord(
    string TagName,
    string? Name,
    string? Body,
    string? PublishedAt,
    string? HtmlUrl,
    bool Prerelease,
    IReadOnlyList<GitHubReleaseAsset> Assets)
{
    internal string? Sha256SumsAssetUrl => Assets
        .FirstOrDefault(asset => string.Equals(asset.Name, "SHA256SUMS", StringComparison.Ordinal))
        ?.DownloadUrl;
}

internal sealed class GitHubUpdateClient
{
    private sealed record ResponseText(string Json, GitHubReleaseNextPage NextPage);

    private readonly HttpClient _http;

    internal GitHubUpdateClient(HttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

    internal async Task<UpdateRemoteResult<GitHubReleaseRecord?>> GetLatestReleaseAsync(
        string repo,
        UpdateChannelPolicy policy,
        CancellationToken cancellationToken)
    {
        if (!policy.IsPrerelease)
        {
            UpdateRemoteResult<ResponseText> response = await GetStringAsync(
                $"https://api.github.com/repos/{repo}/releases/latest", cancellationToken);
            if (response.Status != UpdateRemoteStatus.Ok)
                return new(response.Status, null, response.StatusCode);
            return UpdateRemoteResult<GitHubReleaseRecord?>.Ok(ParseRelease(response.Value!.Json));
        }

        if (!policy.IsPreview)
        {
            var releases = await GetReleasesAsync(repo, 10, cancellationToken);
            if (releases.Status != UpdateRemoteStatus.Ok)
                return new(releases.Status, null, releases.StatusCode);
            return UpdateRemoteResult<GitHubReleaseRecord?>.Ok(releases.Value!.FirstOrDefault(policy.Matches));
        }

        for (int page = 1; page <= GitHubReleasePaging.MaxPages; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await GetStringAsync(
                $"https://api.github.com/repos/{repo}" + GitHubReleasePaging.PagePath(page),
                cancellationToken, readPagination: true);
            if (response.Status != UpdateRemoteStatus.Ok)
                return new(response.Status, null, response.StatusCode);

            var body = response.Value!;
            var match = ParseReleases(body.Json).FirstOrDefault(policy.Matches);
            if (match != null) return UpdateRemoteResult<GitHubReleaseRecord?>.Ok(match);
            if (body.NextPage == GitHubReleaseNextPage.End) break;
            if (body.NextPage == GitHubReleaseNextPage.RateLimited && page < GitHubReleasePaging.MaxPages)
                return new(UpdateRemoteStatus.RateLimited);
        }

        return UpdateRemoteResult<GitHubReleaseRecord?>.Ok(null);
    }

    internal async Task<UpdateRemoteResult<IReadOnlyList<GitHubReleaseRecord>>> GetReleasesAsync(
        string repo,
        int perPage,
        CancellationToken cancellationToken)
    {
        UpdateRemoteResult<ResponseText> response = await GetStringAsync(
            $"https://api.github.com/repos/{repo}/releases?per_page={perPage}", cancellationToken);
        if (response.Status != UpdateRemoteStatus.Ok)
            return new(response.Status, Array.Empty<GitHubReleaseRecord>(), response.StatusCode);

        return UpdateRemoteResult<IReadOnlyList<GitHubReleaseRecord>>.Ok(ParseReleases(response.Value!.Json));
    }

    private static IReadOnlyList<GitHubReleaseRecord> ParseReleases(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        var releases = new List<GitHubReleaseRecord>();
        foreach (JsonElement element in doc.RootElement.EnumerateArray())
            releases.Add(ParseRelease(element));
        return releases;
    }

    internal async Task<UpdateRemoteResult<List<CommitInfo>>> GetCommitsAsync(
        string repo,
        string branch,
        CancellationToken cancellationToken)
    {
        UpdateRemoteResult<ResponseText> response = await GetStringAsync(
            $"https://api.github.com/repos/{repo}/commits?sha={branch}&per_page=20", cancellationToken);
        if (response.Status != UpdateRemoteStatus.Ok)
            return new(response.Status, new List<CommitInfo>(), response.StatusCode);

        using JsonDocument doc = JsonDocument.Parse(response.Value!.Json);
        var commits = new List<CommitInfo>();
        foreach (JsonElement c in doc.RootElement.EnumerateArray())
        {
            JsonElement commit = c.GetProperty("commit");
            string sha = c.GetProperty("sha").GetString() ?? "";
            commits.Add(new CommitInfo
            {
                Sha = sha[..Math.Min(7, sha.Length)],
                Message = (commit.GetProperty("message").GetString() ?? "").Split('\n')[0],
                Author = commit.GetProperty("author").GetProperty("name").GetString() ?? "",
                Date = commit.GetProperty("author").GetProperty("date").GetString() ?? "",
            });
        }
        return UpdateRemoteResult<List<CommitInfo>>.Ok(commits);
    }

    private async Task<UpdateRemoteResult<ResponseText>> GetStringAsync(
        string url, CancellationToken cancellationToken, bool readPagination = false)
    {
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseContentRead, cancellationToken);
            bool githubRateLimited = response.StatusCode == HttpStatusCode.Forbidden &&
                (response.Headers.Contains("Retry-After") ||
                 (response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? remainingValues) &&
                  remainingValues.Any(value => string.Equals(value, "0", StringComparison.Ordinal))));
            if (githubRateLimited || (int)response.StatusCode == 429)
                return new(UpdateRemoteStatus.RateLimited, null, (int)response.StatusCode);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(UpdateRemoteStatus.NotFound, null, (int)response.StatusCode);
            if (!response.IsSuccessStatusCode)
                return new(UpdateRemoteStatus.Error, null, (int)response.StatusCode);
            string json = await response.Content.ReadAsStringAsync(cancellationToken);
            return UpdateRemoteResult<ResponseText>.Ok(new ResponseText(json, readPagination
                ? GitHubReleasePaging.GetNextPage(response.Headers)
                : GitHubReleaseNextPage.End));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new(UpdateRemoteStatus.Offline);
        }
    }

    private static GitHubReleaseRecord ParseRelease(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return ParseRelease(doc.RootElement);
    }

    private static GitHubReleaseRecord ParseRelease(JsonElement element)
    {
        var assets = new List<GitHubReleaseAsset>();
        if (element.TryGetProperty("assets", out JsonElement assetsElement))
        {
            foreach (JsonElement asset in assetsElement.EnumerateArray())
            {
                assets.Add(new GitHubReleaseAsset(
                    asset.TryGetProperty("name", out JsonElement name) ? name.GetString() ?? "" : "",
                    asset.TryGetProperty("browser_download_url", out JsonElement url) ? url.GetString() : null));
            }
        }

        return new GitHubReleaseRecord(
            element.TryGetProperty("tag_name", out JsonElement tag) ? tag.GetString() ?? "" : "",
            element.TryGetProperty("name", out JsonElement nameProp) ? nameProp.GetString() : null,
            element.TryGetProperty("body", out JsonElement body) ? body.GetString() : null,
            element.TryGetProperty("published_at", out JsonElement published) ? published.GetString() : null,
            element.TryGetProperty("html_url", out JsonElement html) ? html.GetString() : null,
            element.TryGetProperty("prerelease", out JsonElement prerelease) && prerelease.GetBoolean(),
            assets);
    }
}

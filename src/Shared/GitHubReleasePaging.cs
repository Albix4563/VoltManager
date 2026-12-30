using System;
using System.Globalization;
using System.Linq;
using System.Net.Http.Headers;

namespace VoltManager.Updates;

internal enum GitHubReleaseNextPage
{
    End,
    Available,
    RateLimited,
}

internal static class GitHubReleasePaging
{
    internal const int MaxPages = 10;
    private const int PageSize = 20;

    // The Link header only tells us whether to continue: never request its URL.
    internal static string PagePath(int page) => "/releases?per_page="
        + PageSize.ToString(CultureInfo.InvariantCulture) + "&page=" + page.ToString(CultureInfo.InvariantCulture);

    internal static GitHubReleaseNextPage GetNextPage(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Link", out var links) ||
            !links.SelectMany(link => link.Split(',')).Any(IsNextLink))
            return GitHubReleaseNextPage.End;

        if (headers.TryGetValues("X-RateLimit-Remaining", out var remaining) &&
            remaining.Any(value => value.Trim() == "0"))
            return GitHubReleaseNextPage.RateLimited;

        return GitHubReleaseNextPage.Available;
    }

    private static bool IsNextLink(string link)
    {
        int end = link.IndexOf('>');
        if (end < 0 || !link.TrimStart().StartsWith("<", StringComparison.Ordinal)) return false;
        foreach (string parameter in link.Substring(end + 1).Split(';'))
        {
            int equals = parameter.IndexOf('=');
            if (equals > 0 &&
                string.Equals(parameter.Substring(0, equals).Trim(), "rel", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(parameter.Substring(equals + 1).Trim().Trim('"'), "next", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

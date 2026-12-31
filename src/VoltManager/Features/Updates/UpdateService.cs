using System.Buffers;
using System.Net.Http;
using System.Reflection;
using VoltManager.Models;
using VoltManager.Features.Settings;

namespace VoltManager.Features.Updates;

public sealed class UpdateService : IDisposable
{
    internal const string InteractiveUpdateProtocolMarker = "VoltManagerUpdateUiProtocol-v1.txt";
    private const int MaxKnownAssets = 32;
    private static readonly SearchValues<char> VersionSuffixDelimiters = SearchValues.Create("-+");
    private readonly SettingsService _settings;
    private readonly HttpClient _http;
    private readonly GitHubUpdateClient _github;
    private readonly UpdateDownloadClient _downloader;
    private readonly Func<string> _currentVersion;
    private readonly Func<UpdateInstallKind> _installKind;
    private readonly bool _ownsHttpClient;
    private readonly object _releaseGate = new();
    // Asset URLs returned by our own release checks: a later (or failed) background
    // check must not invalidate a URL the UI already obtained and is about to download.
    private readonly Dictionary<string, KnownAsset> _knownAssets = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _knownOrder = new();
    private int _disposed;

    public event Action<double>? DownloadProgress;

    public UpdateService(SettingsService settings)
        : this(settings, CreateHttpClient(), new SystemUpdateFileSystem(), TimeSpan.FromSeconds(10), null, true)
    {
    }

    internal UpdateService(SettingsService settings, TimeSpan downloadInactivityTimeout)
        : this(settings, CreateHttpClient(), new SystemUpdateFileSystem(), downloadInactivityTimeout, null, true)
    {
    }

    internal UpdateService(
        SettingsService settings,
        HttpClient http,
        IUpdateFileSystem fileSystem,
        TimeSpan downloadInactivityTimeout,
        Func<string>? currentVersion,
        bool ownsHttpClient, Func<UpdateInstallKind>? installKind = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _github = new GitHubUpdateClient(_http);
        _downloader = new UpdateDownloadClient(_http, fileSystem, downloadInactivityTimeout);
        _currentVersion = currentVersion ?? (() =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0");
        _ownsHttpClient = ownsHttpClient;
        _installKind = installKind ?? UpdatePackagePolicy.CurrentInstall;
    }

    public string CurrentVersion => _currentVersion();

    public Task<UpdateInfo> CheckForUpdatesAsync()
        => CheckForUpdatesAsync(CancellationToken.None);

    public async Task<UpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        AppSettings settings = _settings.ReadSnapshot;
        string repo = settings.UpdateRepo;
        UpdateChannelPolicy policy = UpdateChannelPolicy.Parse(settings.AutoUpdates.UpdateChannel);

        UpdateRemoteResult<GitHubReleaseRecord?> releaseResult = await _github.GetLatestReleaseAsync(
            repo, policy, cancellationToken);
        if (releaseResult.Status == UpdateRemoteStatus.RateLimited)
            return UpdateError("ratelimited", UpdatePresentation.RateLimited);
        if (releaseResult.Status == UpdateRemoteStatus.Offline)
            return UpdateError("offline", UpdatePresentation.Offline);
        if (releaseResult.Status == UpdateRemoteStatus.Error)
            return UpdateError("error", UpdatePresentation.HttpError(releaseResult.StatusCode ?? 0));

        GitHubReleaseRecord? release = releaseResult.Status == UpdateRemoteStatus.Ok
            ? releaseResult.Value
            : null;
        if (release == null)
        {
            return new UpdateInfo
            {
                Status = "ok",
                CurrentVersion = CurrentVersion,
                Message = UpdatePresentation.NoPublishedRelease(policy.Branch),
            };
        }

        string latestVersion = policy.NormalizeVersion(release.TagName);
        UpdateInstallKind kind = _installKind();
        ReleasePackage? package = UpdatePackagePolicy.Select(release, kind);
        if (package is { Delivery: UpdateDelivery.InApp } && GetKnownAsset(package.Url)?.Package.Delivery == UpdateDelivery.ManualInstaller)
            package = package with { Delivery = UpdateDelivery.ManualInstaller };
        string currentVersion = CurrentVersion;
        bool updateAvailable = latestVersion.Length > 0 && CompareVersions(latestVersion, currentVersion) > 0;
        var commits = new List<CommitInfo>();
        if (updateAvailable)
        {
            var result = await _github.GetCommitsAsync(repo, policy.Branch, cancellationToken);
            if (result.Status == UpdateRemoteStatus.Ok && result.Value != null)
                commits = result.Value;
        }

        var update = new UpdateInfo
        {
            Status = "ok",
            UpdateAvailable = updateAvailable,
            LatestVersion = latestVersion,
            CurrentVersion = currentVersion,
            ReleaseNotes = release.Body,
            DownloadUrl = package?.Url,
            DownloadKind = (package?.Delivery ?? UpdateDelivery.None).DownloadKind(),
            Commits = commits,
            Message = updateAvailable
                ? UpdatePresentation.Available(policy, latestVersion, package != null, kind)
                : UpdatePresentation.UpToDate,
        };
        return updateAvailable && package != null ? Remember(package, update) : update;
    }

    public Task<ReleaseHistory> GetReleaseHistoryAsync()
        => GetReleaseHistoryAsync(CancellationToken.None);

    public async Task<ReleaseHistory> GetReleaseHistoryAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        AppSettings settings = _settings.ReadSnapshot;
        string repo = settings.UpdateRepo;
        UpdateChannelPolicy policy = UpdateChannelPolicy.Parse(settings.AutoUpdates.UpdateChannel);
        UpdateRemoteResult<IReadOnlyList<GitHubReleaseRecord>> result = await _github.GetReleasesAsync(
            repo, 100, cancellationToken);

        if (result.Status == UpdateRemoteStatus.RateLimited)
            return HistoryError("ratelimited", UpdatePresentation.RateLimited);
        if (result.Status == UpdateRemoteStatus.Offline)
            return HistoryError("offline", UpdatePresentation.Offline);
        if (result.Status == UpdateRemoteStatus.Error)
            return HistoryError("error", UpdatePresentation.HttpError(result.StatusCode ?? 0));

        var releases = new List<ReleaseEntry>();
        if (result.Status == UpdateRemoteStatus.Ok)
        {
            foreach (GitHubReleaseRecord release in result.Value ?? Array.Empty<GitHubReleaseRecord>())
            {
                if (!policy.Matches(release))
                    continue;
                string version = policy.NormalizeVersion(release.TagName);
                releases.Add(new ReleaseEntry
                {
                    Version = version,
                    Name = release.Name,
                    Date = release.PublishedAt ?? "",
                    Notes = release.Body,
                    HtmlUrl = release.HtmlUrl,
                    Prerelease = release.Prerelease,
                    // The assembly version carries no channel suffix (1.0.429 for tag v1.0.429-alpha):
                    // match the release this build came from on the numeric core only.
                    IsCurrent = version.Length > 0 && CompareVersions(VersionCore(version), CurrentVersion) == 0,
                });
            }
        }

        if (releases.Count > 0)
            return new ReleaseHistory { Status = "ok", CurrentVersion = CurrentVersion, Releases = releases };

        UpdateRemoteResult<List<CommitInfo>> commitsResult = await _github.GetCommitsAsync(
            repo, policy.Branch, cancellationToken);
        List<CommitInfo> commits = commitsResult.Status == UpdateRemoteStatus.Ok
            ? commitsResult.Value ?? new List<CommitInfo>()
            : new List<CommitInfo>();
        return new ReleaseHistory
        {
            Status = "norelease",
            CurrentVersion = CurrentVersion,
            Commits = commits,
            Message = commitsResult.Status == UpdateRemoteStatus.Ok
                ? UpdatePresentation.NoPublishedRelease(policy.Branch)
                : UpdatePresentation.NoRelease,
        };
    }

    public Task<VerifiedUpdateDownload> DownloadUpdateAsync(string url)
        => DownloadUpdateAsync(url, CancellationToken.None);

    public async Task<VerifiedUpdateDownload> DownloadUpdateAsync(string url, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        KnownAsset asset = GetKnownAsset(url) ??
            throw new InvalidOperationException("URL aggiornamento non autorizzato o metadati release mancanti.");
        if (asset.Package.Delivery != UpdateDelivery.InApp)
            throw new UpdateRequiresManualDownloadException(url);
        if (_installKind() != UpdateInstallKind.Installed)
            throw new InvalidOperationException("The running installation could not be verified. Check for updates again.");
        VerifiedUpdateDownload download = await _downloader.DownloadAsync(
            url, asset.Package.AssetName!, asset.Package.ChecksumsUrl,
            progress => DownloadProgress?.Invoke(progress), cancellationToken);
        try
        {
            download.SupportsInteractiveUpdate = true;
            if (!download.ReadTargetBindingCapability())
            {
                Remember(asset.Package with { Delivery = UpdateDelivery.ManualInstaller }, asset.Info);
                throw new UpdateRequiresManualDownloadException(url);
            }
            if (_installKind() != UpdateInstallKind.Installed)
                throw new InvalidOperationException("The running installation could not be verified. Check for updates again.");
            return download;
        }
        catch { download.Dispose(); throw; }
    }

    public bool IsKnownReleaseAssetUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        lock (_releaseGate)
            return _knownAssets.ContainsKey(url) ||
                _knownAssets.Values.Any(asset => string.Equals(asset.Package.ChecksumsUrl, url, StringComparison.Ordinal));
    }

    internal bool IsInAppUpdateUrl(string url) => !string.IsNullOrWhiteSpace(url) && GetKnownAsset(url)?.Package.Delivery == UpdateDelivery.InApp;
    internal UpdateInfo? GetKnownUpdate(string url) => GetKnownAsset(url)?.Info;

    private KnownAsset? GetKnownAsset(string url)
    {
        lock (_releaseGate) return _knownAssets.GetValueOrDefault(url);
    }

    private UpdateInfo Remember(ReleasePackage package, UpdateInfo info)
    {
        lock (_releaseGate)
        {
            // A concurrent release check must not promote a read-only rejected
            // older Setup back to a package eligible for silent installation.
            if (package.Delivery == UpdateDelivery.InApp &&
                _knownAssets.GetValueOrDefault(package.Url)?.Package.Delivery == UpdateDelivery.ManualInstaller)
                package = package with { Delivery = UpdateDelivery.ManualInstaller };
            _knownOrder.Remove(package.Url);
            _knownOrder.AddLast(package.Url);
            info = info with { DownloadKind = package.Delivery.DownloadKind() };
            _knownAssets[package.Url] = new(package, info);
            if (_knownOrder.Count > MaxKnownAssets)
            {
                _knownAssets.Remove(_knownOrder.First!.Value);
                _knownOrder.RemoveFirst();
            }
            return info;
        }
    }

    internal static string VersionCore(string version)
    {
        int end = version.AsSpan().IndexOfAny(VersionSuffixDelimiters);
        return end >= 0 ? version[..end] : version;
    }

    public static int CompareVersions(string a, string b)
    {
        static (string[] Core, string[]? PreRelease) Parse(string version)
        {
            version ??= string.Empty;
            if (version.Length > 0 && (version[0] == 'v' || version[0] == 'V'))
                version = version[1..];

            int metadataIndex = version.IndexOf('+');
            if (metadataIndex >= 0)
                version = version[..metadataIndex];

            int prereleaseIndex = version.IndexOf('-');
            string core = prereleaseIndex >= 0 ? version[..prereleaseIndex] : version;
            string[]? prerelease = prereleaseIndex >= 0
                ? version[(prereleaseIndex + 1)..].Split('.')
                : null;
            return (core.Split('.'), prerelease);
        }

        static bool IsNumeric(string value)
            => value.Length > 0 && value.All(c => c is >= '0' and <= '9');

        static string NumericValueOrZero(string value)
            => IsNumeric(value) ? value : "0";

        static int CompareNumeric(string left, string right)
        {
            left = left.TrimStart('0');
            right = right.TrimStart('0');
            if (left.Length == 0) left = "0";
            if (right.Length == 0) right = "0";

            int lengthComparison = left.Length.CompareTo(right.Length);
            return lengthComparison != 0
                ? lengthComparison
                : string.Compare(left, right, StringComparison.Ordinal);
        }

        static int ComparePrereleaseIdentifier(string left, string right)
        {
            bool leftNumeric = IsNumeric(left);
            bool rightNumeric = IsNumeric(right);
            if (leftNumeric && rightNumeric)
                return CompareNumeric(left, right);
            if (leftNumeric != rightNumeric)
                return leftNumeric ? -1 : 1;
            return string.Compare(left, right, StringComparison.Ordinal);
        }

        (string[] Core, string[]? PreRelease) pa = Parse(a);
        (string[] Core, string[]? PreRelease) pb = Parse(b);

        for (int i = 0; i < Math.Max(pa.Core.Length, pb.Core.Length); i++)
        {
            string xa = i < pa.Core.Length ? NumericValueOrZero(pa.Core[i]) : "0";
            string xb = i < pb.Core.Length ? NumericValueOrZero(pb.Core[i]) : "0";
            int coreComparison = CompareNumeric(xa, xb);
            if (coreComparison != 0)
                return coreComparison;
        }

        if (pa.PreRelease is null || pb.PreRelease is null)
        {
            if (pa.PreRelease is null && pb.PreRelease is null)
                return 0;
            return pa.PreRelease is null ? 1 : -1;
        }

        int sharedLength = Math.Min(pa.PreRelease.Length, pb.PreRelease.Length);
        for (int i = 0; i < sharedLength; i++)
        {
            int identifierComparison = ComparePrereleaseIdentifier(pa.PreRelease[i], pb.PreRelease[i]);
            if (identifierComparison != 0)
                return identifierComparison;
        }

        return pa.PreRelease.Length.CompareTo(pb.PreRelease.Length);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        if (_ownsHttpClient)
            _http.Dispose();
    }

    private UpdateInfo UpdateError(string status, string message)
        => new() { Status = status, CurrentVersion = CurrentVersion, Message = message };

    private ReleaseHistory HistoryError(string status, string message)
        => new() { Status = status, CurrentVersion = CurrentVersion, Message = message };

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed != 0, this);

    private sealed record KnownAsset(ReleasePackage Package, UpdateInfo Info);

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VoltManager");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }
}

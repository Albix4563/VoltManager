using System.IO;
using System.Text;

namespace VoltManager.Services;

internal sealed record WebViewCacheProfile(string UserDataFolder, string ProfileName, string ProfilePath,
    bool IsInPrivate, Func<Task> ClearDiskCache);

/// <summary>One bounded attempt per process, shared by every real surface. No profile tree is deleted.</summary>
internal sealed class WebViewBuildCache(string expectedUserDataFolder, Version build, TimeSpan timeout, Action<string> warn)
{
    private const string MarkerName = ".volt-disk-cache-version";
    private readonly string _version = build.ToString();
    private Task? _attempt;

    // All callers run on the WPF dispatcher. Publish the task before entering COM, including for reentrant calls.
    public Task BeforeNavigationAsync(Func<WebViewCacheProfile> identify)
    {
        if (_attempt != null) return _attempt;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _attempt = release.Task;
        _ = PrepareAsync(identify, release);
        return _attempt;
    }

    private async Task PrepareAsync(Func<WebViewCacheProfile> identify, TaskCompletionSource release)
    {
        try
        {
            WebViewCacheProfile profile = identify();
            VerifyProfile(expectedUserDataFolder, profile);
            string marker = Path.Combine(expectedUserDataFolder, MarkerName);
            if (MarkerMatches(marker)) return;

            // DiskCache is an SDK category, not DOM storage or all profile data. Keep the COM call on this dispatcher.
            Task clearing = profile.ClearDiskCache();
            try { await clearing.WaitAsync(timeout); }
            catch (TimeoutException)
            {
                // WaitAsync bounds navigation, not the native operation; observe a later fault but never write a late marker.
                _ = clearing.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw;
            }
            VerifyProfile(expectedUserDataFolder, profile);
            CommitMarker(marker, profile);
        }
        catch (Exception ex) { warn("WebView2 disk cache maintenance skipped: " + ex.Message); }
        finally { release.TrySetResult(); }
    }

    internal static void VerifyProfile(string expected, WebViewCacheProfile profile)
    {
        // WebView2 policy/environment overrides may select a different UDF even if CreateAsync received our path.
        if (!IsCanonicalLocalPath(expected) || !IsCanonicalLocalPath(profile.UserDataFolder) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(expected), Path.TrimEndingDirectorySeparator(profile.UserDataFolder), PathComparison) ||
            profile.IsInPrivate || !string.Equals(profile.ProfileName, "Default", StringComparison.OrdinalIgnoreCase) ||
            !IsCanonicalLocalPath(profile.ProfilePath) || !IsStrictDescendant(expected, profile.ProfilePath))
            throw new InvalidDataException("Not the fixed VoltManager default profile.");
        for (string? path = profile.ProfilePath; path != null; path = Path.GetDirectoryName(path))
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new InvalidDataException("Linked or unverified WebView2 profile directory.");
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsCanonicalLocalPath(string path) =>
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), Path.TrimEndingDirectorySeparator(path), PathComparison);

    private static bool IsStrictDescendant(string ancestor, string candidate)
    {
        // ProfilePath is a runtime contract; Chromium's internal directory names are not.
        string relative = Path.GetRelativePath(ancestor, candidate);
        return !Path.IsPathRooted(relative) && relative != "." && relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private bool MarkerMatches(string path)
    {
        if (!IsPlainMarker(path)) return false;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        byte[] expected = Encoding.ASCII.GetBytes(_version);
        if (stream.Length != expected.Length) return false;
        Span<byte> actual = stackalloc byte[expected.Length];
        stream.ReadExactly(actual);
        return actual.SequenceEqual(expected);
    }

    // Missing is allowed; a linked or non-file marker is never opened, removed, or replaced.
    private static bool IsPlainMarker(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                throw new InvalidDataException("Unverified WebView2 cache marker.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    private void CommitMarker(string marker, WebViewCacheProfile profile)
    {
        string temporary = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            // CreateNew never opens an existing temporary entry. Rename does not truncate an existing hard-linked file.
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(Encoding.ASCII.GetBytes(_version));
            }
            VerifyProfile(expectedUserDataFolder, profile);
            IsPlainMarker(marker);
            File.Move(temporary, marker, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
            {
                // Only our temporary name, and only while its containing directory remains verified.
                VerifyProfile(expectedUserDataFolder, profile);
                if (IsPlainMarker(temporary)) File.Delete(temporary);
            }
        }
    }
}

/// <summary>Placement/reload cannot initiate navigation while a new core waits; replacement and close revoke it.</summary>
internal sealed class WebViewNavigationReadiness<T> where T : class
{
    private T? _current;
    private bool _ready;
    public bool CanNavigate(T? core) => _ready && ReferenceEquals(_current, core);
    public void Reset() { _current = null; _ready = false; }
    public async Task<bool> WaitAsync(T core, Func<Task> beforeNavigation)
    {
        _current = core;
        _ready = false;
        await beforeNavigation();
        if (!ReferenceEquals(_current, core)) return false;
        _ready = true;
        return true;
    }
}

using System.Diagnostics;
using System.IO;
using VoltManager.Shell.Validation;
using VoltManager.WebView;

namespace VoltManager.Tests;

public sealed class WebViewBuildCacheTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("VoltBuildCache-").FullName;
    private string Udf => Path.Combine(_root, "VoltManager", "WebView2");
    private string Profile => Path.Combine(Udf, "EBWebView", "Default");
    private string Marker => Path.Combine(Udf, ".volt-disk-cache-version");
    private int _clears;
    public WebViewBuildCacheTests() => Directory.CreateDirectory(Profile);
    public void Dispose() => Directory.Delete(_root, true);

    private WebViewBuildCache Build(string version = "1.0.523.0", TimeSpan? wait = null) =>
        new(Udf, new Version(version), wait ?? TimeSpan.FromSeconds(2), _ => { });
    private WebViewCacheProfile Target(Func<Task>? clear = null) => new(Udf, true, Profile, false, () =>
    {
        _clears++;
        return clear?.Invoke() ?? Task.CompletedTask;
    });

    [Fact]
    public async Task Dashboard_and_widgets_share_one_pending_barrier_and_commit_after_native_success()
    {
        File.WriteAllText(Marker, "1.0.522.0");
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var build = Build();
        Task first = build.BeforeNavigationAsync(() => Target(() => pending.Task));
        Task widget = build.BeforeNavigationAsync(() => throw new InvalidOperationException("must join existing attempt"));
        Assert.Same(first, widget);
        Assert.False(widget.IsCompleted);
        Assert.Equal("1.0.522.0", File.ReadAllText(Marker));
        pending.SetResult();
        await Task.WhenAll(first, widget);
        Assert.Equal("1.0.523.0", File.ReadAllText(Marker));
        await Build().BeforeNavigationAsync(() => Target()); // restart on the same build
        Assert.Equal(1, _clears);
        await Build("1.0.524.0").BeforeNavigationAsync(() => Target());
        Assert.Equal(2, _clears);
        Assert.Equal("1.0.524.0", File.ReadAllText(Marker));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failure_or_timeout_releases_navigation_without_committing_or_retrying_in_this_process(bool timeout)
    {
        File.WriteAllText(Marker, "older");
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var build = Build(wait: TimeSpan.Zero);
        await build.BeforeNavigationAsync(() => Target(() => timeout ? late.Task : Task.FromException(new IOException("busy"))));
        late.SetResult(); // a timed-out native operation can still succeed, but never authorizes a late stamp
        await build.BeforeNavigationAsync(() => Target());
        Assert.Equal(1, _clears);
        Assert.Equal("older", File.ReadAllText(Marker));
        await Build().BeforeNavigationAsync(() => Target());
        Assert.Equal(2, _clears);
        Assert.Equal("1.0.523.0", File.ReadAllText(Marker));
    }

    [Fact]
    public async Task Default_profile_can_use_a_different_runtime_layout_within_the_fixed_udf()
    {
        string actual = Directory.CreateDirectory(Path.Combine(Udf, "profiles", "current", "native-slot-0")).FullName;
        await Build().BeforeNavigationAsync(() => Target() with { ProfilePath = actual });
        Assert.Equal(1, _clears);
        Assert.Equal("1.0.523.0", File.ReadAllText(Marker));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Equivalent_native_directory_spellings_keep_the_same_marker(bool alternateSeparators)
    {
        char separator = alternateSeparators ? Path.AltDirectorySeparatorChar : Path.DirectorySeparatorChar;
        string Spell(string path) => path.Replace(Path.DirectorySeparatorChar, separator) + separator;
        await Build().BeforeNavigationAsync(() => Target() with { UserDataFolder = Spell(Udf), ProfilePath = Spell(Profile) });
        Assert.Equal(1, _clears);
        Assert.Equal("1.0.523.0", File.ReadAllText(Marker));
    }

    [Theory]
    [InlineData("foreign-udf")]
    [InlineData("foreign-profile")]
    [InlineData("udf-itself")]
    [InlineData("noncanonical")]
    [InlineData("network-root")]
    [InlineData("device-profile")]
    [InlineData("unowned-controller")]
    [InlineData("unowned-sibling")]
    [InlineData("private")]
    [InlineData("missing-profile")]
    [InlineData("unreadable-core")]
    [InlineData("marker-is-directory")]
    public async Task Unverified_input_never_touches_cache_or_commits(string kind)
    {
        var target = Target();
        if (kind == "missing-profile") Directory.Delete(Profile);
        if (kind == "marker-is-directory") Directory.CreateDirectory(Marker);
        await Build().BeforeNavigationAsync(() => kind switch
        {
            "foreign-udf" => target with { UserDataFolder = _root },
            "foreign-profile" => target with { ProfilePath = Directory.CreateDirectory(Path.Combine(Udf + "-sibling", "Default")).FullName },
            "udf-itself" => target with { ProfilePath = Udf },
            "noncanonical" => target with { ProfilePath = Path.Combine(Udf, "EBWebView", "..", "EBWebView", "Default") },
            "network-root" => target with { UserDataFolder = "//unused.invalid/share" },
            "device-profile" => target with { ProfilePath = @"\\?\C:\VoltManager\WebView2\Default" },
            "unowned-controller" => target with { IsAppDefaultController = false },
            "unowned-sibling" => target with { IsAppDefaultController = false,
                ProfilePath = Directory.CreateDirectory(Path.Combine(Udf, "EBWebView", "Other")).FullName },
            "private" => target with { IsInPrivate = true },
            "unreadable-core" => throw new InvalidOperationException("old runtime"),
            _ => target,
        });
        Assert.Equal(0, _clears);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task Linked_profile_parent_does_not_clear_and_leaves_external_sentinel_alone()
    {
        var parent = Path.GetDirectoryName(Profile)!;
        var outside = Path.Combine(_root, "other-app");
        Directory.Move(parent, outside);
        var sentinel = Path.Combine(outside, "Default", "prefs");
        File.WriteAllText(sentinel, "personal");
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { UseShellExecute = false };
            start.Arguments = $"/d /c mklink /J \"{parent}\" \"{outside}\"";
            using var p = Process.Start(start)!; p.WaitForExit(); Assert.Equal(0, p.ExitCode);
        }
        else Directory.CreateSymbolicLink(parent, outside);
        try
        {
            await Build().BeforeNavigationAsync(() => Target());
            Assert.Equal(0, _clears);
            Assert.False(File.Exists(Marker));
            Assert.Equal("personal", File.ReadAllText(sentinel));
        }
        finally { Directory.Delete(parent, false); }
    }

    [Fact]
    public async Task A_marker_which_becomes_a_directory_during_the_clear_is_not_overwritten()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempt = Build().BeforeNavigationAsync(() => Target(() => pending.Task));
        Directory.CreateDirectory(Marker);
        File.WriteAllText(Path.Combine(Marker, "keep"), "not owned");
        pending.SetResult();
        await attempt;
        Assert.Equal(1, _clears);
        Assert.Equal("not owned", File.ReadAllText(Path.Combine(Marker, "keep")));
        Assert.Empty(Directory.GetFiles(Udf, "*.tmp"));
    }

    [Fact]
    public async Task Closing_dashboard_releases_its_wait_without_canceling_widget_cache_work()
    {
        var dashboard = new WebViewNavigationReadiness<object>();
        var widget = new WebViewNavigationReadiness<object>();
        var old = new object(); var next = new object(); var widgetCore = new object();
        var pendingCache = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lifetime = new CancellationTokenSource();
        Task<bool> dashboardWait = dashboard.WaitAsync(old, () => pendingCache.Task, lifetime.Token);
        Task<bool> widgetWait = widget.WaitAsync(widgetCore, () => pendingCache.Task);
        dashboard.Reset();
        lifetime.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dashboardWait.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(pendingCache.Task.IsCompleted);
        Assert.True(await dashboard.WaitAsync(next, () => Task.CompletedTask));
        pendingCache.SetResult();
        Assert.True(await widgetWait);
        Assert.False(dashboard.CanNavigate(old));
        Assert.True(dashboard.CanNavigate(next));
        Assert.True(widget.CanNavigate(widgetCore));
    }

    [Fact]
    public async Task Waiting_surface_uses_latest_placement_and_never_resumes_a_replaced_or_closed_core()
    {
        var surface = new WebViewNavigationReadiness<object>();
        var old = new object(); var replacement = new object();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var urls = new List<string>(); string size = "small";
        async Task Initialize(object core)
        {
            if (await surface.WaitAsync(core, () => pending.Task)) urls.Add(size);
        }
        Task first = Initialize(old);
        size = "medium"; if (surface.CanNavigate(old)) urls.Add(size);
        surface.Reset();
        Task recovered = Initialize(replacement);
        size = "large"; if (surface.CanNavigate(replacement)) urls.Add(size);
        Assert.Empty(urls);
        pending.SetResult(); await Task.WhenAll(first, recovered);
        Assert.Equal(new[] { "large" }, urls);
        Assert.False(surface.CanNavigate(old)); Assert.True(surface.CanNavigate(replacement));
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> next = surface.WaitAsync(replacement, () => closing.Task);
        surface.Reset(); closing.SetResult();
        Assert.False(await next); Assert.False(surface.CanNavigate(replacement));
    }
}

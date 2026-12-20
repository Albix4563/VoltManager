using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace VoltManager.Services;

internal sealed class WebViewDiskCacheMaintenance
{
    // Published builds compile out the validation-root override. Neither Setup nor a settings/CLI path selects the UDF.
    internal static string UserDataFolder => Path.Combine(ValidationEnvironment.ApplicationDataRoot, "VoltManager", "WebView2");
    private readonly WebViewBuildCache _cache = new(UserDataFolder, typeof(App).Assembly.GetName().Version!,
        TimeSpan.FromSeconds(2), Logger.Warn);

    private static readonly ConditionalWeakTable<CoreWebView2, object> DefaultControllers = new();

    internal static async Task InitializeDefaultControllerAsync(WebView2 view, CoreWebView2Environment environment,
        CancellationToken cancellationToken = default
#if VOLTMANAGER_VALIDATION_HOOKS
        , Func<Func<Task>, Task>? layoutTrial = null
#endif
    )
    {
        // Own only a first initialization. WPF ignores new creation properties once an environment
        // is selected, even while its controller is still pending. Empty properties specify no controller options.
        cancellationToken.ThrowIfCancellationRequested();
        CoreWebView2CreationProperties? first = null;
        if (view.CoreWebView2 is null && view.Source is null && view.CreationProperties is null)
        {
            first = new();
            view.CreationProperties = first;
        }
#if VOLTMANAGER_VALIDATION_HOOKS
        if (layoutTrial != null) // Dashboard only, and only in the two explicitly selected harness arms.
            await RunLayoutTrial(layoutTrial, view, environment).WaitAsync(cancellationToken);
        else
#endif
            await view.EnsureCoreWebView2Async(environment).WaitAsync(cancellationToken);
        // Disposing a dashboard while Chromium is initializing must not leave this
        // continuation touching its WPF properties or registering a stale controller.
        cancellationToken.ThrowIfCancellationRequested();
        if (first is { ProfileName: null, IsInPrivateModeEnabled: null, ScriptLocale: null } &&
            ReferenceEquals(first, view.CreationProperties) && view.CoreWebView2 is { } core)
            DefaultControllers.GetValue(core, static _ => new object());
    }

#if VOLTMANAGER_VALIDATION_HOOKS
    // Keep the delegate allocation out of ALL ordinary validation initializations, including widget controllers.
    private static Task RunLayoutTrial(Func<Func<Task>, Task> trial, WebView2 view, CoreWebView2Environment environment)
        => trial(() => view.EnsureCoreWebView2Async(environment));
#endif

    public Task BeforeNavigationAsync(WebView2 view)
    {
        view.Dispatcher.VerifyAccess();
        return _cache.BeforeNavigationAsync(() => Identify(view.CoreWebView2));
    }

    internal static WebViewCacheProfile Identify(CoreWebView2 core)
    {
        var profile = core.Profile;
        // The no-options controller owns the environment's default profile. Its display name need not be "Default".
        return new(core.Environment.UserDataFolder, DefaultControllers.TryGetValue(core, out _), profile.ProfilePath, profile.IsInPrivateModeEnabled,
            () => profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache));
    }
}

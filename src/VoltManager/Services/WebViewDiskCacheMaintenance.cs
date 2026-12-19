using System.IO;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace VoltManager.Services;

internal sealed class WebViewDiskCacheMaintenance
{
    // Published builds compile out the validation-root override. Neither Setup nor a settings/CLI path selects the UDF.
    internal static string UserDataFolder => Path.Combine(ValidationEnvironment.ApplicationDataRoot, "VoltManager", "WebView2");
    private readonly WebViewBuildCache _cache = new(UserDataFolder, typeof(App).Assembly.GetName().Version!,
        TimeSpan.FromSeconds(2), Logger.Warn);

    public Task BeforeNavigationAsync(WebView2 view)
    {
        view.Dispatcher.VerifyAccess();
        return _cache.BeforeNavigationAsync(() => Identify(view.CoreWebView2));
    }

    internal static WebViewCacheProfile Identify(CoreWebView2 core)
    {
        var profile = core.Profile;
        return new(core.Environment.UserDataFolder, profile.ProfileName, profile.ProfilePath, profile.IsInPrivateModeEnabled,
            () => profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache));
    }
}

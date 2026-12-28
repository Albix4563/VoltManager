using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using VoltManager.WebView;

namespace VoltManager.Host;

internal sealed class WebViewEnvironmentHost
{
    private readonly SharedAsyncResourceProvider<CoreWebView2Environment> _webViewEnvironmentProvider =
        new(CreateWebViewEnvironmentAsync);
    private readonly Lazy<WebViewDiskCacheMaintenance> _diskCache = new(() => new());
    internal Task PrepareWebViewCacheAsync(Microsoft.Web.WebView2.Wpf.WebView2 view)
        => _diskCache.Value.BeforeNavigationAsync(view);

    // Lazy: tray-only sessions never spin up Chromium until the UI or a widget needs it.
    internal Task<CoreWebView2Environment> Environment
        => _webViewEnvironmentProvider.GetCurrent();

    internal Task<CoreWebView2Environment> RecoverWebViewEnvironment(
        Task<CoreWebView2Environment> failedEnvironment)
        => _webViewEnvironmentProvider.ReplaceAfterFailure(failedEnvironment);

    private static Task<CoreWebView2Environment> CreateWebViewEnvironmentAsync()
    {
        string userDataFolder = WebViewDiskCacheMaintenance.UserDataFolder;
        // Keep WebView2 on its normal hardware renderer in production; validation runs
        // may pin SwiftShader for deterministic benchmarks.
        // --disable-gpu / --in-process-gpu either crashed or grew the renderer.
        // Do NOT set --renderer-process-limit: widgets are separate WebView hosts.
        //
        // --process-per-site is what makes those hosts affordable: the dashboard and
        // every widget are pages of the same site (https://app.local), so Chromium puts
        // them all in ONE renderer instead of spawning a full renderer per widget
        // window. Nothing about the pages changes — only how many processes host them.
        // The remaining switches turn off browser subsystems this app never uses
        // (component updater, phishing model, telemetry pings): all of them are pure
        // resident cost here because the WebView only ever loads local content.
        WebViewRendererVariant renderer = WebViewSoftwareRendererFallback.IsRequested
            ? WebViewRendererVariant.SwiftShader
            : ValidationEnvironment.RendererVariant;
        string arguments = WebViewRuntimeOptions.BrowserArguments(renderer);
        if (WebViewSoftwareRendererFallback.IsRequested)
            Logger.Warn("WebView2 software-rendering fallback is active after repeated GPU process exits.");
        Logger.Info("WebView2 browser arguments: " + arguments);
        var opts = new CoreWebView2EnvironmentOptions(arguments);
        return CoreWebView2Environment.CreateAsync(null, userDataFolder, opts);
    }

    internal IReadOnlyList<int> GetProcessIds(Dispatcher dispatcher)
    {
        Task<CoreWebView2Environment>? environmentTask = _webViewEnvironmentProvider.PeekCurrent();
        if (environmentTask?.IsCompletedSuccessfully != true)
            return Array.Empty<int>();

        CoreWebView2Environment environment = environmentTask.Result;
        int[] ReadIds() => environment.GetProcessInfos().Select(info => info.ProcessId).ToArray();
        if (dispatcher.CheckAccess()) return ReadIds();

        DispatcherOperation<int[]> operation = dispatcher.InvokeAsync(ReadIds, DispatcherPriority.Background);
        try
        {
            if (operation.Task.Wait(TimeSpan.FromSeconds(1)))
                return operation.Task.GetAwaiter().GetResult();
        }
        catch
        {
            // The sampler treats WebView process data as optional.
        }
        operation.Abort();
        return Array.Empty<int>();
    }
}

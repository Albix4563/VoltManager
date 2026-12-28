using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using VoltManager;
using VoltManager.Host;
using VoltManager.WebView;

namespace VoltManager.WindowsHarness;

internal sealed partial class WebViewSurface
{
    // Use real WebView2 storage, not a mock/localStorage map. This profile belongs only to this smoke run.
    internal static async Task<HarnessCheck[]> CheckBuildCacheAsync(string outputDirectory)
    {
        const string storageCheck = "ui_smoke_build_cache_preserves_local_storage";
        const string assetCheck = "ui_smoke_build_cache_local_asset";
        string? originalRoot = Environment.GetEnvironmentVariable(ValidationEnvironment.RootVariable);
        string root = Path.GetFullPath(Path.Combine(outputDirectory, "isolated-appdata", "cache-smoke-" + Guid.NewGuid().ToString("N")));
        string nameKind = "unobserved";
        try
        {
            Environment.SetEnvironmentVariable(ValidationEnvironment.RootVariable, root);
            if (!ValidationEnvironment.IsActive || ValidationEnvironment.ApplicationDataRoot != root ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER")))
                throw new InvalidOperationException("Refusing a non-isolated WebView2 test.");

            var folder = Directory.CreateDirectory(Path.Combine(root, "fixture"));
            File.WriteAllText(Path.Combine(folder.FullName, "probe.html"), "<!doctype html><title>Volt cache fixture</title><script src=\"asset.js\"></script>");
            string asset = Path.Combine(folder.FullName, "asset.js");
            File.WriteAllText(asset, "window.fixtureVersion='old'");
            string udf = WebViewDiskCacheMaintenance.UserDataFolder;
            var environment = await CoreWebView2Environment.CreateAsync(null, udf, new CoreWebView2EnvironmentOptions(
                WebViewRuntimeOptions.BrowserArguments(WebViewRendererVariant.SwiftShader)));
            if (!string.Equals(Path.TrimEndingDirectorySeparator(environment.UserDataFolder), udf, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Runtime did not select the test-owned UDF.");
            await using var surface = new WebViewSurface(environment, "cache-preservation");
            await surface.ConfigureVirtualHostAsync("app.local", folder.FullName, "void 0");
            var core = surface._webView.CoreWebView2;
            try { nameKind = core.Profile.ProfileName switch { null or "" => "empty", "Default" => "Default", _ => "other" }; }
            catch (Exception) { nameKind = "unavailable"; } // Cosmetic telemetry is not proof of profile ownership.
            WebViewBuildCache.VerifyProfile(udf, WebViewDiskCacheMaintenance.Identify(core));

            // A virtual-host resource need not use the HTTP disk cache. Only credit evidence that the runtime labeled explicitly.
            CoreWebView2DevToolsProtocolEventReceiver? receiver = null;
            TaskCompletionSource<bool?>? nextAsset = null;
            bool observing = false;
            void SawResponse(object? _, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
            {
                if (nextAsset == null) return;
                try
                {
                    using var ev = JsonDocument.Parse(e.ParameterObjectAsJson);
                    if (ev.RootElement.TryGetProperty("response", out var response) &&
                        response.TryGetProperty("url", out var url) && url.GetString() == "https://app.local/asset.js")
                        nextAsset.TrySetResult(response.TryGetProperty("fromDiskCache", out var disk) &&
                            disk.ValueKind is JsonValueKind.True or JsonValueKind.False ? disk.GetBoolean() : null);
                }
                catch (JsonException) { /* Unavailable telemetry is not a cache hit. */ }
            }
            async Task<(string Value, bool? Disk)> LoadAsset(string stage)
            {
                var signal = nextAsset = observing ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
                await surface.NavigateAsync("https://app.local/probe.html?" + stage); // asset URL is deliberately unchanged
                string value = await surface.ExecuteAsync("window.fixtureVersion");
                bool? disk = null;
                if (signal != null)
                {
                    try { disk = await signal.Task.WaitAsync(TimeSpan.FromSeconds(1)); }
                    catch (TimeoutException) { observing = false; } // do not attribute an old event to a later stage
                }
                nextAsset = null;
                return (value, disk);
            }
            try
            {
                try
                {
                    receiver = core.GetDevToolsProtocolEventReceiver("Network.responseReceived");
                    receiver.DevToolsProtocolEventReceived += SawResponse;
                    await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}").WaitAsync(TimeSpan.FromSeconds(2));
                    observing = true;
                }
                catch (Exception) { /* The preference smoke remains valid without CDP cache telemetry. */ }
                var seed = await LoadAsset("seed");
                await surface.ExecuteAsync("localStorage.setItem('volt.sidebarCollapsed','1'); localStorage.setItem('volt_lang','it');");
                File.WriteAllText(asset, "window.fixtureVersion='new-build'");
                var before = await LoadAsset("before");

                // Absent marker: only completion of the real SDK DiskCache call may stamp this running build.
                await new WebViewDiskCacheMaintenance().BeforeNavigationAsync(surface._webView);
                string marker = Path.Combine(udf, ".volt-disk-cache-version");
                bool committed = File.Exists(marker) && File.ReadAllText(marker) == typeof(App).Assembly.GetName().Version!.ToString();
                var after = await LoadAsset("after");
                bool preserved = await surface.ExecuteAsync("localStorage.getItem('volt.sidebarCollapsed')==='1' && localStorage.getItem('volt_lang')==='it'") == "true";

                string assetStatus = "not_verified";
                if (committed && seed.Value == "\"old\"" && before == ("\"old\"", true))
                {
                    if (after == ("\"new-build\"", false)) assetStatus = "passed";
                    if (after == ("\"old\"", true)) assetStatus = "failed";
                }
                return [new(storageCheck, committed && preserved ? "passed" : "failed",
                            $"Native DiskCache success marker={committed}; preferences survived a document reload={preserved}; SDK profile name category={nameKind}."),
                        new(assetCheck, assetStatus,
                            $"Stable local asset: seed={seed.Value}; before={before.Value}, fromDiskCache={before.Disk?.ToString() ?? "unknown"}; " +
                            $"after={after.Value}, fromDiskCache={after.Disk?.ToString() ?? "unknown"}. Memory/cold hits cannot establish disk eviction.")];
            }
            finally { if (receiver != null) receiver.DevToolsProtocolEventReceived -= SawResponse; }
        }
        catch (Exception ex) { return [new(storageCheck, "failed", $"{ex.Message} SDK profile name category={nameKind}."), new(assetCheck, "not_verified", "Native fixture did not complete.")]; }
        finally { Environment.SetEnvironmentVariable(ValidationEnvironment.RootVariable, originalRoot); }
    }
}

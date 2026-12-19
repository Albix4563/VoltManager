using System;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using VoltManager.Services;

namespace VoltManager;

public partial class MainWindow
{
    private CoreWebView2? _updateReadyCheckCore;
    private ulong _updateReadyCheckNavigation;
    private bool _updateReadySignaled; // Window/session lifetime, not controller lifetime.

    /// <summary>
    /// A newly installed app acknowledges exactly its own update session after
    /// the expected document has loaded and its frontend/bridge bootstrap works.
    /// Core initialization or a successful about:blank navigation is insufficient.
    /// </summary>
    private async void NotifyUpdateNavigationCompleted(
        CoreWebView2 core,
        CoreWebView2NavigationCompletedEventArgs navigation)
    {
        if (_updateReadySignaled || !_justUpdated || !navigation.IsSuccess || _dashboardLoadFailed ||
            _startMinimized || !IsVisible || !_webViewLifecycleBinding.IsCurrent(core) ||
            _controllerLifetime is not { } lifetime)
            return;

        var epoch = lifetime.Token;
        string[] arguments = Environment.GetCommandLineArgs();
        int index = Array.FindIndex(arguments,
            value => string.Equals(value, UpdateSessionProtocol.SessionArgument,
                StringComparison.OrdinalIgnoreCase));
        if (index < 1 || index + 1 >= arguments.Length ||
            !UpdateSessionProtocol.TryValidateId(arguments[index + 1], out string sessionId) ||
            !IsUpdateDashboardDocument(core.Source))
            return;

        ulong navigationId = navigation.NavigationId;
        if (ReferenceEquals(_updateReadyCheckCore, core) && _updateReadyCheckNavigation == navigationId) return;
        _updateReadyCheckCore = core;
        _updateReadyCheckNavigation = navigationId;
        try
        {
            // The same criteria are used by the Windows startup validation probe:
            // actual app content, settings, an active host bridge and a response to
            // the real getActivePlan RPC. The probe itself is validation-only, so
            // this narrow check is needed for production update handoff.
            const string script = """
                (async () => {
                    const deadline = Date.now() + 25000;
                    while (Date.now() < deadline) {
                        const settings = window.__voltSettings?.get?.();
                        const overview = document.querySelector('#view-overview.vm-reorg-view:not(.hidden)');
                        const cpu = document.querySelector('#cpu-name');
                        const info = window.VoltSystemInfo;
                        if (document.readyState !== 'loading' && settings && info &&
                            cpu && info.cpuName && cpu.textContent === info.cpuName &&
                            overview && getComputedStyle(overview).display !== 'none' &&
                            window.Host?.available && typeof Host.call === 'function' &&
                            document.visibilityState === 'visible') {
                            try {
                                const plan = await Host.call('getActivePlan');
                                if (plan && plan.planId) {
                                    await new Promise(resolve => requestAnimationFrame(
                                        () => requestAnimationFrame(resolve)));
                                    return true;
                                }
                            } catch (_) { /* bridge may not be ready yet */ }
                        }
                        await new Promise(resolve => setTimeout(resolve, 150));
                    }
                    return false;
                })();
                """;
            // ExecuteScriptAsync does not await promises (an async IIFE serializes
            // as "{}"), so evaluate over CDP, which resolves the promise first.
            string response = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new { expression = script, awaitPromise = true, returnByValue = true })).WaitAsync(epoch);
            if (_updateReadySignaled || !_webViewLifecycleBinding.IsCurrent(core) ||
                !_dashboardMount.IsCurrentNavigation(navigationId)) return;
            if (!IsConfirmedEvaluation(response))
                Logger.Warn("Update session dashboard readiness was not confirmed.");
            else if (!_dashboardLoadFailed && IsVisible &&
                _webViewLifecycleBinding.IsCurrent(core) &&
                IsUpdateDashboardDocument(core.Source))
            {
                if (UpdateSessionProtocol.TrySignalReady(sessionId))
                {
                    _updateReadySignaled = true;
                    Logger.Info("Update session dashboard readiness acknowledged.");
                }
                else
                    Logger.Warn("Update session readiness event is unavailable.");
            }
        }
        catch (Exception) when (epoch.IsCancellationRequested || !_webViewLifecycleBinding.IsCurrent(core)) { }
        catch (Exception ex)
        {
            Logger.Warn("Update session dashboard readiness check failed: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_updateReadyCheckCore, core) && _updateReadyCheckNavigation == navigationId)
                _updateReadyCheckCore = null;
        }
    }

    internal static bool IsConfirmedEvaluation(string cdpResponse)
    {
        using JsonDocument doc = JsonDocument.Parse(cdpResponse);
        return !doc.RootElement.TryGetProperty("exceptionDetails", out _) &&
               doc.RootElement.TryGetProperty("result", out JsonElement result) &&
               result.TryGetProperty("value", out JsonElement value) &&
               value.ValueKind == JsonValueKind.True;
    }

    private static bool IsUpdateDashboardDocument(string? source)
        => Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
           uri.Scheme == Uri.UriSchemeHttps &&
           string.Equals(uri.Host, "app.local", StringComparison.OrdinalIgnoreCase) &&
           string.Equals(uri.AbsolutePath, "/index.html", StringComparison.OrdinalIgnoreCase);
}

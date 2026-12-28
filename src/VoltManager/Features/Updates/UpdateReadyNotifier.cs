using System;
using System.Text.Json;
using VoltManager.Host;

namespace VoltManager.Features.Updates;

internal sealed class UpdateReadyNotifier(
    bool justUpdated,
    bool startMinimized,
    Func<bool> isDashboardLoadFailed,
    Func<bool> isVisible,
    Func<object, bool> isCurrentCore,
    Func<ulong, bool> isCurrentNavigation,
    Func<CancellationToken?> getEpoch,
    Func<string[]> getCommandLineArgs,
    Func<string, bool> signalReady)
{
    // The same criteria are used by the Windows startup validation probe:
    // actual app content, settings, an active host bridge and a response to
    // the real getActivePlan RPC. The probe itself is validation-only, so
    // this narrow check is needed for production update handoff.
    internal const string ReadinessScript = """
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

    private object? _activeCore;
    private ulong _activeNavigation;
    private bool _signaled; // Window/session lifetime, not controller lifetime.

    internal void ClearActiveCore() => _activeCore = null;

    /// <summary>
    /// A newly installed app acknowledges exactly its own update session after
    /// the expected document has loaded and its frontend/bridge bootstrap works.
    /// Core initialization or a successful about:blank navigation is insufficient.
    /// </summary>
    internal async Task NotifyNavigationCompletedAsync(
        object core,
        ulong navigationId,
        bool isSuccess,
        Func<string?> getSource,
        Func<string, CancellationToken, Task<string>> evaluateAsync)
    {
        if (_signaled || !justUpdated || !isSuccess || isDashboardLoadFailed() ||
            startMinimized || !isVisible() || !isCurrentCore(core) ||
            getEpoch() is not { } epoch)
            return;

        string[] arguments = getCommandLineArgs();
        int index = Array.FindIndex(arguments,
            value => string.Equals(value, UpdateSessionProtocol.SessionArgument,
                StringComparison.OrdinalIgnoreCase));
        if (index < 1 || index + 1 >= arguments.Length ||
            !UpdateSessionProtocol.TryValidateId(arguments[index + 1], out string sessionId) ||
            !IsUpdateDashboardDocument(getSource()))
            return;

        if (ReferenceEquals(_activeCore, core) && _activeNavigation == navigationId) return;
        _activeCore = core;
        _activeNavigation = navigationId;
        try
        {
            string response = await evaluateAsync(ReadinessScript, epoch);
            if (_signaled || !isCurrentCore(core) || !isCurrentNavigation(navigationId)) return;
            if (!IsConfirmedEvaluation(response))
                Logger.Warn("Update session dashboard readiness was not confirmed.");
            else if (!isDashboardLoadFailed() && isVisible() &&
                isCurrentCore(core) &&
                IsUpdateDashboardDocument(getSource()))
            {
                if (signalReady(sessionId))
                {
                    _signaled = true;
                    Logger.Info("Update session dashboard readiness acknowledged.");
                }
                else
                    Logger.Warn("Update session readiness event is unavailable.");
            }
        }
        catch (Exception) when (epoch.IsCancellationRequested || !isCurrentCore(core)) { /* retired navigation or window epoch */ }
        catch (Exception ex)
        {
            Logger.Warn("Update session dashboard readiness check failed: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_activeCore, core) && _activeNavigation == navigationId)
                _activeCore = null;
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

    internal static bool IsUpdateDashboardDocument(string? source)
        => Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
           uri.Scheme == Uri.UriSchemeHttps &&
           string.Equals(uri.Host, "app.local", StringComparison.OrdinalIgnoreCase) &&
           string.Equals(uri.AbsolutePath, "/index.html", StringComparison.OrdinalIgnoreCase);
}

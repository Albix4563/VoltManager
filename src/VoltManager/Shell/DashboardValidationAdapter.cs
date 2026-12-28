using System.Diagnostics;
using System.Windows;
using Microsoft.Web.WebView2.Core;
#if VOLTMANAGER_VALIDATION_HOOKS
using System.Text.Json;
using VoltManager.Host;
using VoltManager.Shell.Validation;
#endif

namespace VoltManager.Shell;

/// <summary>
/// Centralizes CI-required validation hooks. Published builds compile out the
/// active probes and event checks so validation environment variables are inert.
/// </summary>
internal static class DashboardValidationAdapter
{
    internal static bool IsStartupProbeMessage(string json)
    {
#if VOLTMANAGER_VALIDATION_HOOKS
        return ValidationEnvironment.IsActive &&
            json.Contains("\"__voltStartupProbe\"", StringComparison.Ordinal);
#else
        _ = json;
        return false;
#endif
    }

    [Conditional("VOLTMANAGER_VALIDATION_HOOKS")]
    internal static void RecordUiMetricPublication()
    {
#if VOLTMANAGER_VALIDATION_HOOKS
        ValidationMetrics.Increment(ValidationCounter.UiMetricPublications);
#endif
    }
}

public partial class MainWindow
{
    // Calls are omitted in published builds. The private Windows harness observes the real surfaces separately.
    internal event Action<string, string?>? TrayPresentationProbe;

    [Conditional("VOLTMANAGER_VALIDATION_HOOKS")]
    private void TraceTrayPresentation(string marker, string? route)
    {
        if (ValidationEnvironment.IsActive) TrayPresentationProbe?.Invoke(marker, route);
    }

#if VOLTMANAGER_VALIDATION_HOOKS
    private CoreWebView2? _startupProbeCore;
    private bool _startupFrameObserved;
    private bool _startupReadyObserved;

    internal CancellationToken? ValidationControllerLifetime(CoreWebView2 core) =>
        _webViewLifecycleBinding.IsCurrent(core) ? _controllerLifetime?.Token : null;

    internal ulong? ValidationDocumentNavigation(CoreWebView2 core) =>
        !_exiting && _runtimeStopped == 0 && !_dashboardLoadFailed &&
        _controllerLifetime is { IsCancellationRequested: false } &&
        _webViewLifecycleBinding.IsCurrent(core) && _dashboardMount.CanReceiveCheckpoints &&
        IsDashboardRouterMounted ? _dashboardMount.CurrentNavigation : null;

    private void AttachStartupProbe(CoreWebView2 core)
    {
        if (!ValidationEnvironment.IsActive) return;
        DetachStartupProbe();
        if (_failedDashboardEnvironment != null && !_startupReadyObserved)
            StartupValidationProbe.Mark("webview_recovery_during_startup");
        _startupFrameObserved = false;
        _startupProbeCore = core;
        core.WebMessageReceived += OnStartupProbeMessage;
    }

    private void DetachStartupProbe()
    {
        var old = _startupProbeCore;
        _startupProbeCore = null;
        if (old == null) return;
        try { old.WebMessageReceived -= OnStartupProbeMessage; }
        catch (Exception ex) { Logger.Warn("Old startup probe cleanup failed: " + ex.Message); }
    }

    private void OnStartupProbeMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (sender != _startupProbeCore || _startMinimized || _dashboardLoadFailed ||
            !IsVisible || WebView?.Visibility != Visibility.Visible ||
            !e.Source.StartsWith("https://app.local/index.html", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (!doc.RootElement.TryGetProperty("__voltStartupProbe", out JsonElement value)) return;
            if (value.GetString() == "first-frame" && !_startupFrameObserved)
            {
                _startupFrameObserved = true;
                StartupValidationProbe.Mark("first_frame");
            }
            if (value.GetString() == "dashboard-ready" && _startupFrameObserved && !_startupReadyObserved)
            {
                _startupReadyObserved = true;
                StartupValidationProbe.Mark("dashboard_ready");
            }
        }
        catch (JsonException) { /* Ignore malformed validation-only messages. */ }
        catch (InvalidOperationException) { /* Ignore messages without the expected validation payload. */ }
    }

    private async Task StartStartupProbeAsync(CoreWebView2 core)
    {
        if (!ValidationEnvironment.IsActive || _startMinimized || _startupReadyObserved ||
            _controllerLifetime is not { } lifetime || !ReferenceEquals(_startupProbeCore, core)) return;
        // Injected only in validation: observes real initial payloads, the first painted
        // metric and a successful round trip over the existing bridge RPC.
        const string script = """
            (() => {
                if (window.__voltStartupProbeInstalled) return;
                window.__voltStartupProbeInstalled = true;
                let framed = false, metric = false, bridge = false, failed = false;
                const send = value => chrome.webview.postMessage({__voltStartupProbe: value});
                requestAnimationFrame(() => requestAnimationFrame(() => {
                    framed = true;
                    send('first-frame');
                }));
                if (!window.Host || !Host.available || typeof Host.on !== 'function') return;
                Host.on('metrics', m => {
                    if (m && Number.isFinite(Number(m.cpu)) && Number.isFinite(Number(m.ramPct))) metric = true;
                });
                Host.call('getActivePlan').then(plan => {
                    bridge = !!plan && !!plan.planId;
                }).catch(() => { failed = true; });
                const observer = setInterval(() => {
                    const s = window.__voltSettings?.get?.();
                    const info = window.VoltSystemInfo;
                    const cpu = document.querySelector('#cpu-name');
                    const overview = document.querySelector('#view-overview.vm-reorg-view:not(.hidden)');
                    const cpuValue = overview?.querySelector('#ov-metric-cpu');
                    const ramValue = overview?.querySelector('#ov-metric-ram');
                    const activePlan = overview?.querySelector('#ov-status-plan');
                    const systemRendered = !!info && !!cpu && cpu.textContent === info.cpuName && !!info.cpuName;
                    const overviewVisible = !!overview && getComputedStyle(overview).display !== 'none';
                    const metricRendered = !!cpuValue && /\d+(?:\.\d+)?%/.test(cpuValue.textContent || '') &&
                        !!ramValue && /\d+(?:\.\d+)?%/.test(ramValue.textContent || '');
                    const planRendered = !!activePlan && !!activePlan.textContent?.trim() &&
                        activePlan.textContent.trim() !== '--';
                    if (!failed && framed && metric && bridge && s && systemRendered && overviewVisible &&
                        metricRendered && planRendered &&
                        document.visibilityState === 'visible') {
                        clearInterval(observer);
                        send('dashboard-ready');
                    }
                }, 100);
                setTimeout(() => clearInterval(observer), 18000);
            })();
            """;
        try { await core.ExecuteScriptAsync(script).WaitAsync(lifetime.Token); }
        catch (OperationCanceledException) { /* retired controller */ }
        catch (Exception ex) { Logger.Warn("Startup validation probe failed: " + ex.Message); }
    }
#else
    private static void AttachStartupProbe(CoreWebView2 core) { }
    private static void DetachStartupProbe() { }
    private static Task StartStartupProbeAsync(CoreWebView2 core) => Task.CompletedTask;
#endif
}

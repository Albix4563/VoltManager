using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.SystemTools;
using VoltManager.Features.Updates;
using VoltManager.Host;
using VoltManager.Shell;
using VoltManager.WebView.Rpc;

namespace VoltManager.WebView;

/// <summary>
/// JSON-RPC transport over WebView2. Domain routing is delegated to BridgeRpcDispatcher.
/// </summary>
public class HostBridge : IDisposable
{
    private readonly WebView2 _webView;
    private readonly App _app;
    private readonly LocalizationService _loc;
    private readonly BridgeLifetime _lifetime = new();
    private readonly BridgeRpcDispatcher _dispatcher;
    private readonly DashboardStatePublisher _publisher;
    private volatile bool _disposed;

    public event Action? ExitRequested;
    public event Action? MinimizeToTrayRequested;
    public event Func<bool, Task<object?>>? GamingModeRequested;
    public event Func<object?>? GamingModeStateRequested;
    internal event Action<object?, string, string>? DashboardRouteCheckpoint;
    public event Action? WidgetDragRequested;
    public event Action<bool>? WidgetTopmostRequested;
    public event Action? WidgetCloseRequested;
    public event Action? FreshStateRequested;

    public HostBridge(
        WebView2 webView,
        HardwareInfoService hardware,
        PowerPlanService power,
        SettingsService settings,
        UpdateService updates,
        StartupService startup,
        MonitorService monitor,
        App app,
        bool subscribeGlobalEvents = true,
        string? widgetType = null,
        UpdateRpcHandler? dashboardUpdates = null)
    {
        _webView = webView;
        _app = app;
        _loc = app.Loc;
        _publisher = new DashboardStatePublisher(webView, updates, power, app, subscribeGlobalEvents, _lifetime, () => IsStopped);

        var dialogs = new WebViewBridgeFileDialogService(webView);
        _dispatcher = new BridgeRpcDispatcher(
            BridgeHandlerFactory.Create(
                hardware,
                power,
                settings,
                updates,
                startup,
                monitor,
                app,
                _loc,
                dialogs,
                () => GamingModeStateRequested?.Invoke() ?? _app.GetGamingModeState(),
                HandleGamingModeRequestedAsync,
                () => ExitRequested?.Invoke(),
                () => MinimizeToTrayRequested?.Invoke(),
                () => WidgetDragRequested?.Invoke(),
                topmost => WidgetTopmostRequested?.Invoke(topmost),
                () => WidgetCloseRequested?.Invoke(),
                () => FreshStateRequested?.Invoke(),
                dashboardUpdates),
            method => _loc.T("Error_UnknownMethod", method));
    }

    public void Attach()
    {
        if (_disposed) return;
        CoreWebView2? core = _webView.CoreWebView2;
        if (core == null || !_lifetime.TryBeginAttach()) return;

        core.WebMessageReceived += OnWebMessageReceived;
        _lifetime.RegisterDetach(() =>
        {
            try { core.WebMessageReceived -= OnWebMessageReceived; }
            catch { /* best-effort: bridge initialization cleanup is non-fatal. */ }
        });
        _publisher.Attach();
    }

    public void SetSurfaceVisible(bool visible) => _publisher.SetSurfaceVisible(visible);
    internal bool IsSurfaceVisible => _publisher.IsSurfaceVisible;
    internal static bool ShouldDispatchEvent(string eventName, bool surfaceVisible)
        => DashboardStatePublisher.ShouldDispatchEvent(eventName, surfaceVisible);
    public void PushEvent(string name, object data) => _publisher.PushEvent(name, data);

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (IsStopped)
            return;

        string source;
        try { source = e.Source ?? ""; }
        catch { source = ""; }
        if (!WebViewNavigationPolicy.IsTrustedAppUri(source))
        {
            Logger.Warn("Web message ignored from unexpected source: " + source);
            return;
        }

        string json;
        try { json = e.WebMessageAsJson; }
        catch (Exception ex)
        {
            Logger.Error("Could not read web message", ex);
            return;
        }

        // A dashboard-only, one-way navigation checkpoint is not an RPC (no id, reply, or action).
        if (json.StartsWith(DashboardRouteSession.JsonPrefix, StringComparison.Ordinal))
        {
            DashboardRouteCheckpoint?.Invoke(sender, source, json);
            return;
        }

        // The private startup probe uses WebMessageReceived, but is never an RPC.
        if (DashboardValidationAdapter.IsStartupProbeMessage(json))
            return;

        await HandleMessageAsync(json);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task HandleMessageAsync(string json)
    {
        BridgeRpcDispatchResult result = await _dispatcher.DispatchAsync(json, _lifetime.Token);
        if (result.Exception != null && result.LogMessage != null)
            Logger.Error(result.LogMessage, result.Exception);

        if (!IsStopped && result.ReplyJson != null)
            PostReplyJson(result.ReplyJson);
    }

    private void PostReplyJson(string message)
    {
        if (IsStopped)
            return;

        void Post()
        {
            if (IsStopped)
                return;
            try { _webView.CoreWebView2?.PostWebMessageAsJson(message); }
            catch { /* best-effort: bridge callback cleanup must not mask the primary result. */ }
        }

        try
        {
            DispatchReply(
                _webView.Dispatcher.CheckAccess(),
                Post,
                action => _webView.Dispatcher.BeginInvoke(action));
        }
        catch { /* best-effort: bridge teardown may race with WebView disposal. */ }
    }

    internal static void DispatchReply(bool hasDispatcherAccess, Action post, Action<Action> enqueue)
    {
        if (hasDispatcherAccess)
            post();
        else
            enqueue(post);
    }

    private async Task<object?> HandleGamingModeRequestedAsync(bool enabled)
    {
        Func<bool, Task<object?>>? handler = GamingModeRequested;
        // Widget bridges have no window-level handler: route through the app instead.
        if (handler == null)
            return await _app.SetGamingModeAsync(enabled);
        return await handler(enabled);
    }

    private bool IsStopped => _disposed || _lifetime.Token.IsCancellationRequested;
}

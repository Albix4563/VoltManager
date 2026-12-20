using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Bridge.Handlers;
using VoltManager.Bridge.Rpc;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Services;

namespace VoltManager.Bridge;

/// <summary>
/// JSON-RPC transport over WebView2. Domain routing is delegated to BridgeRpcDispatcher.
/// </summary>
public class HostBridge : IDisposable
{
    private readonly WebView2 _webView;
    private readonly UpdateService _updates;
    private readonly PowerPlanService _power;
    private readonly App _app;
    private readonly LocalizationService _loc;
    private readonly bool _subscribeGlobalEvents;
    private readonly string? _widgetType;
    private readonly BridgeLifetime _lifetime = new();
    private readonly BridgeRpcDispatcher _dispatcher;
    private readonly UiMetricsPublisher _metricsPublisher = new();
    private volatile bool _disposed;
    private bool _pushEventFaulted;
    private int _surfaceVisible = 1;
    private DashboardLauncherNotice? _dashboardLauncherNotice;

    public event Action? ExitRequested;
    public event Action? MinimizeToTrayRequested;
    public event Func<bool, Task<object?>>? GamingModeRequested;
    public event Func<object?>? GamingModeStateRequested;
    internal event Action<object?, string, string>? DashboardRouteCheckpoint;
    public event Action? WidgetDragRequested;
    public event Action? WidgetResizeRequested;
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
        _updates = updates;
        _power = power;
        _app = app;
        _loc = app.Loc;
        _subscribeGlobalEvents = subscribeGlobalEvents;
        _widgetType = widgetType;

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
                (message, cancellationToken) => dialogs.ConfirmAsync(
                    message,
                    _loc.T("Dialog_VoltManagerTitle"),
                    cancellationToken),
                () => GamingModeStateRequested?.Invoke() ?? _app.GetGamingModeState(),
                HandleGamingModeRequestedAsync,
                () => ExitRequested?.Invoke(),
                () => MinimizeToTrayRequested?.Invoke(),
                () => WidgetDragRequested?.Invoke(),
                () => WidgetResizeRequested?.Invoke(),
                topmost => WidgetTopmostRequested?.Invoke(topmost),
                () => WidgetCloseRequested?.Invoke(),
                () => FreshStateRequested?.Invoke(),
                dashboardUpdates),
            method => _loc.T("Error_UnknownMethod", method));
    }

    public void Attach()
    {
        if (_disposed)
            return;

        CoreWebView2? core = _webView.CoreWebView2;
        if (core == null || !_lifetime.TryBeginAttach())
            return;

        core.WebMessageReceived += OnWebMessageReceived;
        _lifetime.RegisterDetach(() =>
        {
            try { core.WebMessageReceived -= OnWebMessageReceived; }
            catch { /* best-effort: bridge initialization cleanup is non-fatal. */ }
        });

        _app.Launchers.Changed += OnLaunchersChanged;
        _lifetime.RegisterDetach(() => _app.Launchers.Changed -= OnLaunchersChanged);

        if (!_subscribeGlobalEvents)
        {
            // The main window pushes gaming mode on its own bridge; widgets get the app-level broadcast.
            _app.GamingModeStateChanged += OnGamingModeStateChanged;
            _lifetime.RegisterDetach(() => _app.GamingModeStateChanged -= OnGamingModeStateChanged);
            _app.ScheduledPowerActions.StateChanged += OnScheduledPowerActionChanged;
            _lifetime.RegisterDetach(() => _app.ScheduledPowerActions.StateChanged -= OnScheduledPowerActionChanged);
            return;
        }

        _updates.DownloadProgress += OnDownloadProgress;
        _lifetime.RegisterDetach(() => _updates.DownloadProgress -= OnDownloadProgress);

        _app.HeavyApps.ActivityChanged += OnHeavyAppsChanged;
        _lifetime.RegisterDetach(() => _app.HeavyApps.ActivityChanged -= OnHeavyAppsChanged);

        _app.AppProfiles.ActivityChanged += OnAppProfilesChanged;
        _lifetime.RegisterDetach(() => _app.AppProfiles.ActivityChanged -= OnAppProfilesChanged);

        _app.ActivePlanReasonChanged += OnPlanReasonChanged;
        _lifetime.RegisterDetach(() => _app.ActivePlanReasonChanged -= OnPlanReasonChanged);

        _app.PowerPlanConflictDetected += OnPlanConflict;
        _lifetime.RegisterDetach(() => _app.PowerPlanConflictDetected -= OnPlanConflict);

        _power.History.Changed += OnPlanHistoryChanged;
        _lifetime.RegisterDetach(() => _power.History.Changed -= OnPlanHistoryChanged);
    }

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

#if VOLTMANAGER_VALIDATION_HOOKS
        // The private startup probe uses WebMessageReceived, but is never an RPC.
        if (ValidationEnvironment.IsActive && json.Contains("\"__voltStartupProbe\"", StringComparison.Ordinal))
            return;
#endif

        if (TryHandleLauncherDropMessage(json, e))
            return;

        await HandleMessageAsync(json);
    }

    private bool TryHandleLauncherDropMessage(string json, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!WidgetSettings.IsLauncherType(_widgetType)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("kind", out var kind) ||
                kind.ValueKind != JsonValueKind.String ||
                !string.Equals(kind.GetString(), "launcherDropFiles", StringComparison.Ordinal))
                return false;
        }
        catch
        {
            return false;
        }

        // Only the bundled widget page may add launchers, never a navigated-to document.
        string source;
        try { source = e.Source ?? ""; }
        catch { source = ""; }
        if (!WebViewNavigationPolicy.IsTrustedAppUri(source))
        {
            Logger.Warn("Launcher drop ignored from unexpected source: " + source);
            return true;
        }

        string category = string.Equals(_widgetType, "apps", StringComparison.OrdinalIgnoreCase) ? "apps" : "games";
        int added = 0;
        int duplicates = 0;
        int rejected = 0;
        bool limitReached = false;

        try
        {
            foreach (object additionalObject in e.AdditionalObjects)
            {
                if (additionalObject is not CoreWebView2File file)
                {
                    rejected++;
                    continue;
                }

                string path;
                try { path = Path.GetFullPath(file.Path); }
                catch
                {
                    rejected++;
                    continue;
                }
                if (!LauncherSettings.IsAllowedCustomPath(path) || !File.Exists(path))
                {
                    rejected++;
                    continue;
                }

                string? persistedPath = _app.Launchers.ShortcutStore.PersistDropped(path);
                if (persistedPath == null)
                {
                    rejected++;
                    continue;
                }
                path = persistedPath;

                var current = _app.Settings.Current.Launcher.CustomApps;
                string id = LauncherSettings.CustomIdFor(path);
                if (current.Any(app => string.Equals(app.Id, id, StringComparison.OrdinalIgnoreCase)))
                {
                    duplicates++;
                    continue;
                }
                if (current.Count(app => string.Equals(
                        LauncherSettings.NormalizeCategory(app.Category), category, StringComparison.Ordinal)) >= LauncherSettings.MaxPerCategory)
                {
                    limitReached = true;
                    break;
                }

                try
                {
                    _app.Launchers.AddCustomFromDrop(path, category);
                    added++;
                }
                catch (InvalidOperationException ex) when (ex.Message == LauncherDiscoveryService.LimitReachedMessage)
                {
                    limitReached = true;
                    break;
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
                {
                    rejected++;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Launcher drop failed", ex);
        }

        if (added > 0)
            _app.Launchers.NotifyChanged();
        PushEvent(BridgeEventNames.LauncherDropResult, new { added, duplicates, rejected, limitReached });
        return true;
    }

    private void OnDownloadProgress(double pct) => PushEvent(BridgeEventNames.UpdateDownloadProgress, new { pct });
    private void OnHeavyAppsChanged(HeavyAppDetectionState state) => PushEvent(BridgeEventNames.HeavyAppActivityChanged, state);
    private void OnAppProfilesChanged(AppPowerProfileState state) => PushEvent(BridgeEventNames.AppPowerProfileActivityChanged, state);
    private void OnPlanReasonChanged(ActivePlanReasonState state) => PushEvent(BridgeEventNames.ActivePlanReasonChanged, state);
    private void OnPlanConflict(PowerPlanConflictNotification notice) => PushEvent(BridgeEventNames.PowerPlanConflictDetected, notice);
    private void OnPlanHistoryChanged(long revision) => PushEvent(BridgeEventNames.PlanHistoryChanged, new { revision });
    private void PushLaunchersChanged() => PushEvent(BridgeEventNames.LaunchersChanged, new { changed = true });

    private void OnLaunchersChanged()
    {
        if (IsStopped) return;
        if (!_subscribeGlobalEvents) { PushLaunchersChanged(); return; } // Desktop widget transport is unchanged.
        var document = Volatile.Read(ref _dashboardLauncherNotice);
        if (document == null || document.DeferIfHidden()) return;
        void Publish()
        {
            // A queued service event may outlive its document or meet a newly hidden window.
            if (!IsStopped && ReferenceEquals(document, _dashboardLauncherNotice) && !document.DeferIfHidden())
                PushLaunchersChanged();
        }
        try { DispatchReply(_webView.Dispatcher.CheckAccess(), Publish, action => _webView.Dispatcher.BeginInvoke(action)); }
        catch (Exception ex) { _pushEventFaulted = Logger.WarnOnce(_pushEventFaulted, "Launcher notification dispatch failed", ex); }
    }

    internal void ResetDashboardLauncherDocument() => Volatile.Write(ref _dashboardLauncherNotice, new());

    internal void PresentDashboardLauncherChanges()
    {
        if (!IsStopped && IsSurfaceVisible && _dashboardLauncherNotice?.Present() == true) PushLaunchersChanged();
    }
    private void OnGamingModeStateChanged(object state) => PushEvent(BridgeEventNames.GamingModeChanged, state);
    private void OnScheduledPowerActionChanged(ScheduledPowerActionState state) => PushEvent(BridgeEventNames.ScheduledPowerActionChanged, state);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    public void SetSurfaceVisible(bool visible)
    {
        Volatile.Write(ref _surfaceVisible, visible ? 1 : 0);
        if (!visible) _dashboardLauncherNotice?.Hide();
    }

    internal bool IsSurfaceVisible
        => Volatile.Read(ref _surfaceVisible) != 0;

    internal static bool ShouldDispatchEvent(string eventName, bool surfaceVisible)
        => surfaceVisible && !string.IsNullOrWhiteSpace(eventName);

    public void PushEvent(string name, object data)
    {
        if (IsStopped || !ShouldDispatchEvent(name, IsSurfaceVisible))
            return;

        if (!string.Equals(name, BridgeEventNames.Metrics, StringComparison.Ordinal))
        {
            PostEvent(name, data);
            return;
        }

        try
        {
            _metricsPublisher.QueueLatest(
                data,
                action => _webView.Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Background,
                    action),
                latest => PostEvent(BridgeEventNames.Metrics, latest));
        }
        catch (Exception ex)
        {
            _pushEventFaulted = Logger.WarnOnce(_pushEventFaulted, "Metrics dispatch failed", ex);
        }
    }

    private void PostEvent(string name, object data)
    {
        if (IsStopped || !ShouldDispatchEvent(name, IsSurfaceVisible))
            return;

        try
        {
            if (string.Equals(name, BridgeEventNames.Metrics, StringComparison.Ordinal))
                ValidationMetrics.Increment(ValidationCounter.UiMetricPublications);

            string payload = BridgeRpc.FormatEvent(name, data);
            void Post()
            {
                if (IsStopped || !ShouldDispatchEvent(name, IsSurfaceVisible))
                    return;
                try { _webView.CoreWebView2?.PostWebMessageAsJson(payload); }
                catch { /* best-effort: malformed bridge payload probing is ignored here. */ }
            }

            // Events are raised from service threads that may hold their own locks; a
            // synchronous Invoke deadlocks against a UI-thread RPC waiting for that lock.
            if (_webView.Dispatcher.CheckAccess())
                Post();
            else
                _webView.Dispatcher.BeginInvoke(Post);
            _pushEventFaulted = false;
        }
        catch (Exception ex)
        {
            _pushEventFaulted = Logger.WarnOnce(_pushEventFaulted, "PushEvent failed: " + name, ex);
        }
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

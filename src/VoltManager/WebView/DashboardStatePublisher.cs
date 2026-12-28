using Microsoft.Web.WebView2.Wpf;
using VoltManager.Bridge.Rpc;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Services;

namespace VoltManager.Bridge;

internal sealed class DashboardStatePublisher
{
    private readonly WebView2 _webView;
    private readonly UpdateService _updates;
    private readonly PowerPlanService _power;
    private readonly App _app;
    private readonly bool _subscribeGlobalEvents;
    private readonly BridgeLifetime _lifetime;
    private readonly Func<bool> _isStopped;
    private readonly UiMetricsPublisher _metricsPublisher = new();
    private bool _pushEventFaulted;
    private int _surfaceVisible = 1;
    private DashboardLauncherNotice? _dashboardLauncherNotice;

    internal DashboardStatePublisher(WebView2 webView, UpdateService updates, PowerPlanService power,
        App app, bool subscribeGlobalEvents, BridgeLifetime lifetime, Func<bool> isStopped)
    {
        _webView = webView;
        _updates = updates;
        _power = power;
        _app = app;
        _subscribeGlobalEvents = subscribeGlobalEvents;
        _lifetime = lifetime;
        _isStopped = isStopped;
    }

    private bool IsStopped => _isStopped();

    internal void Attach()
    {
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
        try { HostBridge.DispatchReply(_webView.Dispatcher.CheckAccess(), Publish, action => _webView.Dispatcher.BeginInvoke(action)); }
        catch (Exception ex) { _pushEventFaulted = Logger.WarnOnce(_pushEventFaulted, "Launcher notification dispatch failed", ex); }
    }

    internal void ResetDashboardLauncherDocument() => Volatile.Write(ref _dashboardLauncherNotice, new());

    internal void PresentDashboardLauncherChanges()
    {
        if (!IsStopped && IsSurfaceVisible && _dashboardLauncherNotice?.Present() == true) PushLaunchersChanged();
    }
    private void OnGamingModeStateChanged(object state) => PushEvent(BridgeEventNames.GamingModeChanged, state);
    private void OnScheduledPowerActionChanged(ScheduledPowerActionState state) => PushEvent(BridgeEventNames.ScheduledPowerActionChanged, state);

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
                DashboardValidationAdapter.RecordUiMetricPublication();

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
}

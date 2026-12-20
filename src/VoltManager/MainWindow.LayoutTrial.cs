#if VOLTMANAGER_VALIDATION_HOOKS
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Services;

namespace VoltManager;

public partial class MainWindow
{
    // Installed before App.Run only by the two isolated layout experiments. No env/CLI switch in the app.
    internal delegate Task LayoutTrialHook(MainWindow owner, WebView2 child, bool startup, Func<bool> current,
        Func<bool> expired, CancellationToken lifetime, Func<Task> ensure);
    internal static LayoutTrialHook? ValidationLayoutTrial { get; set; }
    internal event Action? ValidationLayoutSurfaceChanged;

    private Func<Func<Task>, Task>? BindLayoutTrial(WebView2 child, CancellationToken epoch, CancellationToken lifetime)
    {
        if (ValidationLayoutTrial is not { } hook || !ValidationEnvironment.IsActive || _failedDashboardEnvironment != null)
            return null;
        var open = _trayOpen;
        bool startup = open == null && _initialLaunchAllowed && !_startMinimized && !_hostEventsWired && _hardCloseRevision == 0;
        if (!startup && open?.IsOrdinaryWarmLayoutTrial != true) return null;
        bool Current() => IsCurrentDashboard(child, lifetime) && !_dashboardLoadFailed &&
            ReferenceEquals(_trayOpen, open) && _webViewTray.TryGetActiveEpoch(out var active) && active == epoch &&
            (open == null || open.Epoch == epoch && OwnsTrayOpen(open));
        return ensure => hook(this, child, startup, Current, () => open?.Expired == true, lifetime, ensure);
    }
}
#endif

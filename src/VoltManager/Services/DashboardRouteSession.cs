namespace VoltManager.Services;

/// <summary>One committed shell location for this window. Never retains a WebView, document, or browser storage.</summary>
internal sealed class DashboardRouteSession
{
    internal const string JsonPrefix = "\"volt:dashboard-route:";
    private const string Mount = "mounted:";
    internal const string Scheduler = "automations/scheduled";
    private string? _lastRoute;

    internal string CommittedRoute => _lastRoute ?? "overview";
    internal string RequestedRoute => SchedulerPending ? Scheduler : CommittedRoute;

    internal void Park(string? previouslyCommitted)
    {
        SchedulerPending = SchedulerPosted = false;
        if (previouslyCommitted != null) _lastRoute = previouslyCommitted;
    }

    internal bool Mounted { get; private set; }
    internal bool SchedulerPending { get; private set; }

    internal bool SchedulerPosted { get; private set; }

    internal void RequestScheduler()
    {
        SchedulerPending = !Mounted || CommittedRoute != Scheduler;
        ResetSchedulerDelivery();
    }

    internal void ResetSchedulerDelivery() => SchedulerPosted = false;
    internal void MarkSchedulerPosted() => SchedulerPosted = SchedulerPending;
    internal void ResetDocument() { Mounted = false; ResetSchedulerDelivery(); }

    internal string DocumentUri(string version, string? pendingTarget = null)
    {
        string uri = "https://app.local/index.html?v=" + Uri.EscapeDataString(version);
        string route = pendingTarget ?? RequestedRoute;
        return route == "overview" ? uri : uri + "&resume=" + Uri.EscapeDataString(route);
    }

    internal static bool IsDashboardDocument(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.Host == "app.local" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.AbsolutePath == "/index.html";

    internal bool Accept(object? sender, object? liveCore, string? source, string? liveSource, string wireJson)
    {
        if (sender is null || !ReferenceEquals(sender, liveCore) ||
            wireJson.Length > 90 || !wireJson.StartsWith(JsonPrefix, StringComparison.Ordinal) ||
            !wireJson.EndsWith('"') || !IsDashboardDocument(source) ||
            (source != liveSource && !IsDashboardDocument(liveSource)))
            return false;

        // The wire vocabulary is ASCII and finite; never deserialize arbitrary client state.
        string route = wireJson[JsonPrefix.Length..^1];
        bool mounting = route.StartsWith(Mount, StringComparison.Ordinal);
        if (mounting)
        {
            if (Mounted) return false;
            route = route[Mount.Length..];
        }
        else if (!Mounted) return false;
        if (!IsCanonicalRoute(route)) return false;

        Mounted = true;
        _lastRoute = route;
        // Booting at Scheduler or the live router's acknowledgement of an actual post completes
        // this request. A checkpoint queued before a warm click is not that acknowledgement.
        if (route == Scheduler && (mounting || SchedulerPosted)) SchedulerPending = SchedulerPosted = false;
        return true;
    }

    private static bool IsCanonicalRoute(string route) => route is
        "overview" or "monitoring/hardware" or "monitoring/processes" or "monitoring/battery" or
        "power-plans/active" or "power-plans/source" or "power-plans/keep-awake" or "power-plans/advanced" or
        "power-plans/source/battery" or "power-plans/advanced/devices" or "power-plans/advanced/cleanup" or
        "automations/gaming/rules" or "automations/gaming/idle" or
        "settings/general/interface" or "settings/general/shortcuts" or
        "automations/rules" or "automations/profiles" or "automations/gaming" or Scheduler or
        "system-tools/storage" or "system-tools/startup" or "system-tools/memory" or
        "widgets/widget" or "widgets/appearance" or "widgets/launcher" or
        "settings/general" or "settings/appearance" or
        "settings/maintenance/backup" or "settings/maintenance/auto" or "settings/maintenance/diagnostics" or
        "settings/updates/current" or "settings/updates/history" or "settings/updates/info";
}

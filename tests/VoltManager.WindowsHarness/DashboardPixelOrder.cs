namespace VoltManager.WindowsHarness;

// Latching observer: callbacks report facts, never throw into or change the app's tray handler.
internal sealed class SingleTrayEntry(object retiredCore)
{
    private object? _attached, _coreAtAttach, _ready;
    internal int Requests { get; private set; }
    internal int Attachments { get; private set; }
    internal int Readies { get; private set; }
    internal string? Error { get; private set; }
    internal bool Complete => Error == null && Requests == 1 && Attachments == 1 && Readies == 1;
    internal bool Owns(object? view, object? core) => Complete && ReferenceEquals(view, _attached) && ReferenceEquals(core, _ready);

    internal void Observe(string stage, string? route, bool sameOwner, bool wpfVisible, bool hwndVisible,
        object? view, object? core, bool dashboardDocument)
    {
        bool ok;
        switch (stage)
        {
            case "requested":
                ok = ++Requests == 1 && Attachments == 0 && Readies == 0 && !wpfVisible && !hwndVisible && view == null;
                break;
            case "attached":
                ok = ++Attachments == 1 && Requests == 1 && Readies == 0 && wpfVisible && hwndVisible && view != null &&
                    !ReferenceEquals(core, retiredCore);
                if (ok) { _attached = view; _coreAtAttach = core; } // WPF inserts the new view before native Ensure completes.
                break;
            case "ready":
                ok = ++Readies == 1 && Requests == 1 && Attachments == 1 && wpfVisible && hwndVisible &&
                    ReferenceEquals(view, _attached) && core != null && !ReferenceEquals(core, retiredCore) &&
                    (_coreAtAttach == null || ReferenceEquals(core, _coreAtAttach)) && dashboardDocument;
                if (ok) _ready = core;
                break;
            case "timeout": ok = false; break;
            default: return;
        }
        if (!sameOwner || !ok || route != "overview") Error ??= "Invalid or duplicate single-entry checkpoint: " + stage + ".";
    }

    internal static bool ControlsPass()
    {
        object first = new(), view = new(), live = new();
        SingleTrayEntry Sequence(params (string Stage, bool Visible, object? View, object? Core)[] events)
        {
            var order = new SingleTrayEntry(first);
            foreach (var e in events) order.Observe(e.Stage, "overview", true, e.Visible, e.Visible, e.View, e.Core, true);
            return order;
        }
        (string, bool, object?, object?) req = ("requested", false, null, null), attach = ("attached", true, view, null),
            ready = ("ready", true, view, live);
        bool RejectReady(string? route, bool owned, bool visible, bool document)
        {
            var order = Sequence(req, attach);
            order.Observe("ready", route, owned, visible, visible, view, live, document);
            return !order.Complete && order.Error != null;
        }
        return RejectReady("monitoring/hardware", true, true, true) && RejectReady("overview", false, true, true) &&
            RejectReady("overview", true, false, true) && RejectReady("overview", true, true, false) &&
            Sequence(req, attach, ready).Owns(view, live) && !Sequence(req, ready, attach).Complete &&
            !Sequence(req, attach, ready, ready).Complete && !Sequence(req, req, attach, ready).Complete &&
            !Sequence(req, attach, attach, ready).Complete && !Sequence(req, ("attached", false, view, null), ready).Complete &&
            !Sequence(req, attach, ("ready", true, new object(), live)).Complete &&
            !Sequence(req, ("attached", true, view, first), ready).Complete &&
            !Sequence(req, attach, ("ready", true, view, first)).Complete &&
            !Sequence(req, ("attached", true, view, new object()), ready).Complete &&
            !Sequence(("requested", true, null, null), attach, ready).Complete;
    }
}

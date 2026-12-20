namespace VoltManager.WindowsHarness;

// Identity never leaves process memory. Count real creation and lifecycle binding, not polling observations.
internal sealed class RestoreSequence(object firstView, object firstCore, bool legacy)
{
    private int _step, _mapped, _created, _wired;
    private object? _view, _core;
    internal string? Error { get; private set; }
    internal bool HardClosed { get; private set; }
    internal bool Disposed { get; private set; }
    internal bool Started { get; private set; }
    internal bool SingleMappedEntry => _mapped == 1;
    internal string SelectedPath { get; private set; } = "not-selected";
    internal bool OneOwnedReplacement => _created == 1 && _wired == 1 && _core != null && Error == null;
    internal bool Ordered => _step == 8 && OneOwnedReplacement;
    internal bool Owns(object? view, object? core) => Ordered && ReferenceEquals(view, _view) && ReferenceEquals(core, _core);

    private bool Next(int expected, bool ok, string error = "ineligible")
    {
        if (Error == null && _step == expected && ok) { ++_step; return true; }
        Error ??= error;
        return false;
    }
    internal void Close(bool hiddenAndRevoked) => HardClosed = Next(1, hiddenAndRevoked);
    internal void Start() => Started = Next(2, HardClosed);
    internal void Observe(string stage, object? view, object? core, bool owner = true)
    {
        if (!owner) { Error ??= "wrong-owner"; return; }
        switch (stage)
        {
            case "disposed":
                Disposed = Next(0, ReferenceEquals(view, firstView), "wrong-owner"); break;
            case "mapped":
                Next(3, ++_mapped == 1); break;
            case "legacy": case "modern":
                if (Next(4, stage == (legacy ? "legacy" : "modern"))) SelectedPath = stage;
                break;
            case "hard-request": case "no-request":
                Next(5, stage == (legacy ? "no-request" : "hard-request")); break;
            case "created":
                if (Next(6, ++_created == 1 && view != null && !ReferenceEquals(view, firstView), "wrong-owner")) _view = view;
                break;
            case "wired":
                if (Next(7, ++_wired == 1 && ReferenceEquals(view, _view) && core != null &&
                    !ReferenceEquals(core, firstCore), "wrong-owner")) _core = core;
                break;
            default: Error ??= "ineligible"; break;
        }
    }
}

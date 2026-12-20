namespace VoltManager.WindowsHarness;

// Only the relationship and elapsed intervals can be serialized. A missing event does not imply a living process.
internal sealed class TrayBrowserTrace(uint original)
{
    private double? _close, _hidden, _entry, _exit;
    private int _matches;
    public string MatchingExit { get; private set; } = "unobserved";
    public string MatchingExitOrder { get; private set; } = "unobserved";
    public int OtherProcessEvents { get; private set; }
    public bool ConfirmsExitBeforeEntry => _matches == 1 && MatchingExit == "normal" && MatchingExitOrder == "after-close-before-entry";
    public double? CloseToEntryMs => _entry - _close;
    public double? HiddenToEntryMs => _entry - _hidden;
    public double? CloseToMatchingExitMs => _exit - _close;
    public double? MatchingExitToEntryMs => _entry - _exit;
    internal void Close(double at) => _close = at;
    internal void Hidden(double at) => _hidden = at;
    internal void Entry(double at) => _entry = at;
    internal void Exit(uint id, bool normal, double at)
    {
        if (original == 0 || id != original) { OtherProcessEvents++; return; }
        if (++_matches > 1) { MatchingExit = "duplicate"; return; }
        _exit = at; MatchingExit = normal ? "normal" : "failed";
        MatchingExitOrder = _entry.HasValue ? "after-entry" : _close.HasValue ? "after-close-before-entry" : "before-close";
    }
    internal string Compare(uint id) => original == 0 || id == 0 ? "unknown" : id == original ? "same" : "different";
}

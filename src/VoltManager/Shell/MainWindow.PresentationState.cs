using System;
using System.Windows;

namespace VoltManager.Shell;

/// <summary>
/// Owns the dispatcher-local decisions for showing, remembering and hiding the shell.
/// These decisions are recorded before native calls, which can reenter presentation code.
/// </summary>
internal sealed class MainWindowPresentationState
{
    private bool _hasPresentationDecision;
    private WindowState _lastVisibleState = WindowState.Normal;

    public bool InitialLaunchAllowed { get; private set; } = true;
    public long OpenIntentRevision { get; private set; }
    public long HardHideRevision { get; private set; }

    public void RecordExplicitOpen() => ++OpenIntentRevision;

    public void RecordHardHide()
    {
        ++OpenIntentRevision;
        ++HardHideRevision;
        InitialLaunchAllowed = false;
    }

    public void RememberVisibleState(WindowState state)
        => _lastVisibleState = MainWindowStatePolicy.RememberVisibleState(state, _lastVisibleState);

    public void RecordInitialPresentationDecision(WindowState initialState)
    {
        _hasPresentationDecision = true;
        RememberVisibleState(initialState);
    }

    public WindowState PrepareRestore(Func<bool> readStartMaximized)
    {
        WindowState target = MainWindowStatePolicy.GetRestoreFromTrayState(
            _hasPresentationDecision,
            !_hasPresentationDecision && readStartMaximized(),
            _lastVisibleState);
        _hasPresentationDecision = true;
        _lastVisibleState = target;
        return target;
    }
}

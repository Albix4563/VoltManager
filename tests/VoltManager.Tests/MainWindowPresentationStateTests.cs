using System.Windows;
using VoltManager.Shell;

namespace VoltManager.Tests;

public sealed class MainWindowPresentationStateTests
{
    [Fact]
    public void Open_and_hard_hide_invalidate_only_the_intents_they_own()
    {
        var state = new MainWindowPresentationState();
        Assert.True(state.InitialLaunchAllowed);
        Assert.Equal(0L, state.OpenIntentRevision);
        Assert.Equal(0L, state.HardHideRevision);

        state.RecordExplicitOpen();
        state.RecordExplicitOpen();
        Assert.Equal(2L, state.OpenIntentRevision);
        Assert.Equal(0L, state.HardHideRevision);
        Assert.True(state.InitialLaunchAllowed);

        state.RecordHardHide();
        state.RecordHardHide();
        Assert.Equal(4L, state.OpenIntentRevision);
        Assert.Equal(2L, state.HardHideRevision);
        Assert.False(state.InitialLaunchAllowed);

        state.RecordExplicitOpen();
        Assert.Equal(5L, state.OpenIntentRevision);
        Assert.Equal(2L, state.HardHideRevision);
        Assert.False(state.InitialLaunchAllowed);
    }

    [Theory]
    [InlineData(true, WindowState.Maximized)]
    [InlineData(false, WindowState.Normal)]
    public void First_restore_reads_preference_and_later_restore_uses_remembered_state(
        bool startMaximized,
        WindowState expected)
    {
        var state = new MainWindowPresentationState();
        var reads = 0;
        Assert.Equal(expected, state.PrepareRestore(() => { reads++; return startMaximized; }));
        Assert.Equal(1, reads);
        // Recording a decision does not depend on whether the native show succeeded.
        state.RecordHardHide();
        state.RememberVisibleState(WindowState.Minimized);
        Assert.Equal(expected, state.PrepareRestore(UnexpectedPreferenceRead));
        Assert.False(state.InitialLaunchAllowed);
        Assert.Equal(1L, state.OpenIntentRevision);
        Assert.Equal(1L, state.HardHideRevision);
    }

    [Fact]
    public void Initially_presented_shell_restores_the_latest_nonminimized_state()
    {
        var state = new MainWindowPresentationState();
        state.RecordInitialPresentationDecision(WindowState.Maximized);
        state.RememberVisibleState(WindowState.Minimized);
        Assert.Equal(WindowState.Maximized, state.PrepareRestore(UnexpectedPreferenceRead));

        state.RememberVisibleState(WindowState.Normal);
        state.RememberVisibleState(WindowState.Minimized);
        Assert.Equal(WindowState.Normal, state.PrepareRestore(UnexpectedPreferenceRead));
        Assert.True(state.InitialLaunchAllowed);
        Assert.Equal(0L, state.OpenIntentRevision);
        Assert.Equal(0L, state.HardHideRevision);
    }

    private static bool UnexpectedPreferenceRead()
        => throw new InvalidOperationException("Only a first presentation decision reads the startup preference.");
}

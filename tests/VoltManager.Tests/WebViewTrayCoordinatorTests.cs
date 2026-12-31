
using VoltManager.WebView;

namespace VoltManager.Tests;

public sealed class WebViewTrayCoordinatorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Controller_initialization_failure_reaches_error_surface_with_its_original_cause(bool hardTray)
    {
        var failure = new Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException("synthetic runtime failure");
        var surface = new FakeDashboardSurface { NextEnsure = () => Task.FromException(failure) };
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: false);

        if (hardTray)
            await coordinator.OpenHardTrayAsync(activateWindow: true, installRequest: _ => { }, healthy: () => true);
        else
            await coordinator.ShowFromTrayAsync(activateWindow: false);

        Assert.Same(failure, surface.LastLoadException);
        Assert.Equal(1, surface.ErrorCalls);
        Assert.Equal(1, surface.EnsureCalls);
        Assert.Equal(0, surface.PublishCalls);
    }

    [Fact]
    public void Start_minimized_does_not_ensure_webview()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: false);
        Assert.Equal(0, surface.EnsureCalls);
    }

    [Fact]
    public void Start_visible_resumes_before_making_webview_visible()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);

        coordinator.Start(initiallyVisible: true);

        int resumeIndex = surface.Events.IndexOf("resume");
        int visibleIndex = surface.Events.IndexOf("webview:visible");
        Assert.True(resumeIndex >= 0);
        Assert.True(visibleIndex > resumeIndex);
    }

    [Fact]
    public async Task Visibility_and_failures_cannot_boot_a_tray_only_session()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: false);
        coordinator.SetVisible(true);
        await coordinator.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
        Assert.Equal(0, surface.EnsureCalls);
        Assert.Equal(0, surface.ShowCalls);
        Assert.Equal(0, surface.ReloadCalls);
    }

    [Fact]
    public async Task Hard_hide_revokes_before_reentrant_visibility_and_does_not_suspend()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        surface.OnHide = () => { coordinator.SetVisible(false); coordinator.SetVisible(true); };
        coordinator.HideToTray();
        coordinator.HideToTray();
        await coordinator.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
        Assert.Equal(1, surface.EnsureCalls);
        Assert.Equal(1, surface.ReleaseCalls);
        Assert.Equal(0, surface.SuspendCalls);
        Assert.Equal(0, surface.ReloadCalls);
        Assert.False(surface.Visible);
    }

    [Fact]
    public async Task Explicit_restore_shows_shell_first_and_reopens_without_waiting_for_retired_controller()
    {
        var firstController = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondController = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = new Queue<Task>([firstController.Task, secondController.Task]);
        var surface = new FakeDashboardSurface { NextEnsure = () => attempts.Dequeue() };
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: false);
        Task first = coordinator.ShowFromTrayAsync();
        Assert.Equal(["shell", "ensure"], surface.Events.Where(e => e is "shell" or "ensure"));
        coordinator.HideToTray();
        Task second = coordinator.ShowFromTrayAsync();
        Assert.Same(second, coordinator.ShowFromTrayAsync());
        Assert.Equal(2, surface.EnsureCalls);
        Assert.Equal(2, surface.ShowCalls);
        secondController.SetResult();
        await second;
        // A stale native failure must not display an error, navigate or activate again.
        firstController.SetException(new InvalidOperationException("closed controller"));
        await first;
        Assert.Equal(1, surface.ResumeCalls);
        Assert.Equal(1, surface.NavigateAppCalls);
        Assert.Equal(1, surface.PublishCalls);
        Assert.Equal(0, surface.ErrorCalls);
    }

    [Fact]
    public async Task Browser_exit_during_first_ensure_cannot_present_a_half_built_replacement()
    {
        var surface = new FakeDashboardSurface { HoldEnsure = true };
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: false);
        Task open = coordinator.ShowFromTrayAsync();
        Task replacement = coordinator.HandleProcessFailureAsync(WebViewFailureKind.BrowserProcessExited);
        surface.CompleteEnsure();
        await Task.WhenAny(open, Task.Delay(25));
        Assert.False(open.IsCompleted);
        Assert.Equal(0, surface.PublishCalls);
        surface.CompleteRecovery();
        await Task.WhenAll(open, replacement);
        Assert.Equal(1, surface.PublishCalls);
        Assert.Equal(1, surface.ShowCalls);
    }

    [Fact]
    public async Task Hard_hide_skips_pending_soft_suspend_and_stale_recovery()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        Task recovery = coordinator.HandleProcessFailureAsync(WebViewFailureKind.BrowserProcessExited);
        coordinator.SetVisible(false);
        coordinator.HideToTray();
        Task opened = coordinator.ShowFromTrayAsync();
        Assert.True(opened.IsCompletedSuccessfully);
        surface.CompleteSuspend(success: true);
        surface.FailRecovery();
        await recovery;
        Assert.Equal(1, surface.RecoverCalls);
        Assert.Equal(0, surface.ErrorCalls);
        Assert.Equal(2, surface.ResumeCalls);
    }

    [Fact]
    public async Task Reopen_waits_for_pending_suspend_then_resumes_once()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        int resumesBeforeHide = surface.ResumeCalls;
        coordinator.SetVisible(false);
        Task suspend = surface.PendingSuspend;

        Task reopen = coordinator.ShowFromTrayAsync();
        await Task.Yield();

        Assert.Equal(resumesBeforeHide, surface.ResumeCalls);
        surface.CompleteSuspend(success: true);
        await Task.WhenAll(suspend, reopen);

        Assert.True(surface.Visible);
        Assert.Equal(resumesBeforeHide + 1, surface.ResumeCalls);
    }

    [Theory]
    [InlineData(false)] // Open Scheduler while an ordinary taskbar minimize is still suspending.
    [InlineData(true)]  // Open the parked resident under a cover, then passively uncover it.
    public async Task Deferred_restore_replays_pending_scheduler_once_on_the_visible_mounted_surface(bool coveredResident)
    {
        var core = new object();
        var surface = new FakeDashboardSurface { OwnerVisible = true, MountedDashboard = core };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        var opportunities = new List<(bool owner, bool child, bool presenting, object? mounted)>();
        surface.OnReplayPendingScheduler = () =>
            opportunities.Add((surface.OwnerVisible, surface.Visible, c.PresentingResident, surface.MountedDashboard));

        if (coveredResident)
        {
            c.HideToTray();
            surface.OnShow = () => surface.OwnerVisible = false;
            Assert.True(c.TryShowParkedDashboard());
            Assert.False(surface.OwnerVisible);
            surface.OwnerVisible = true; // Real cover has lifted; no second explicit click.
        }
        else
        {
            surface.OwnerVisible = false;
            c.SetVisible(false);
        }

        Task restore = c.ShowFromTrayAsync(activateWindow: !coveredResident);
        Assert.False(restore.IsCompleted);
        Assert.False(surface.Visible);
        Assert.Empty(opportunities);
        surface.CompleteSuspend(success: true);
        await restore;

        Assert.Equal((true, true, false, (object?)core), Assert.Single(opportunities));
        Assert.Equal(1, surface.ShowCalls);
    }

    [Theory]
    [InlineData("show")]
    [InlineData("joined-show")]
    [InlineData("suspending")]
    public async Task Covered_ordinary_scheduler_restore_publishes_and_replays_only_on_passive_uncover(string cover)
    {
        var core = new object();
        var surface = new FakeDashboardSurface { OwnerVisible = true, MountedDashboard = core };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        Assert.True(c.TryGetActiveEpoch(out var epoch));
        var publishes = new List<(bool owner, bool child)>();
        surface.OnPublish = () => publishes.Add((surface.OwnerVisible, surface.Visible));
        int replays = 0;
        var replay = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        surface.OnReplayPendingScheduler = () =>
        {
            replays++;
            replay.TrySetResult(surface.OwnerVisible && surface.Visible && ReferenceEquals(core, surface.MountedDashboard));
        };

        surface.OwnerVisible = false;
        c.SetVisible(false);
        if (cover == "joined-show")
        {
            surface.OwnerVisible = true;
            c.SetVisible(true); // A passive flight already waits for the old suspend when the shortcut joins.
        }
        if (cover != "suspending")
            surface.OnShow = () => { surface.OwnerVisible = false; c.SetVisible(false); };
        Task show = c.ShowFromTrayAsync();
        if (cover != "suspending")
            Assert.False(c.CanPresent(epoch), "A synchronous cover must win over the explicit show.");
        else
            surface.OwnerVisible = false; // No notification has reached the coordinator yet.
        surface.CompleteSuspend(true);
        await show;
        Assert.False(surface.Visible, "The suspended child must not become visible behind a covered owner.");
        Assert.Empty(publishes);
        Assert.Equal(0, replays);

        surface.OwnerVisible = true;
        c.SetVisible(true); // The only uncover; no second click or route checkpoint.
        Assert.True(await replay.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        c.SetVisible(true);
        Assert.Equal([(true, true)], publishes);
        Assert.Equal(1, replays);
        Assert.Equal(1, surface.ShowCalls);
    }

    [Fact]
    public async Task Reopen_during_suspend_entry_still_waits_for_suspend_completion()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        int resumesBeforeHide = surface.ResumeCalls;
        Task? reopen = null;
        surface.OnSuspendStarted = () => reopen = coordinator.ShowFromTrayAsync();

        coordinator.SetVisible(false);
        await Task.Yield();

        Assert.NotNull(reopen);
        Assert.Equal(resumesBeforeHide, surface.ResumeCalls);

        surface.CompleteSuspend(success: true);
        await reopen!;
        Assert.Equal(resumesBeforeHide + 1, surface.ResumeCalls);
    }

    [Fact]
    public async Task Taskbar_minimized_dashboard_remains_loaded_while_suspended()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        int navigationsBeforeHide = surface.NavigateAppCalls;
        coordinator.SetVisible(false);
        surface.CompleteSuspend(success: true);
        await surface.PendingSuspend;
        Assert.Equal(navigationsBeforeHide, surface.NavigateAppCalls);
    }

    [Fact]
    public async Task Repeated_reopen_clicks_share_one_restore()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        int ensuresBeforeHide = surface.EnsureCalls;
        int resumesBeforeHide = surface.ResumeCalls;
        coordinator.SetVisible(false);

        Task first = coordinator.ShowFromTrayAsync();
        Task second = coordinator.ShowFromTrayAsync();
        await Task.Yield();

        Assert.Equal(ensuresBeforeHide, surface.EnsureCalls);
        Assert.Equal(resumesBeforeHide, surface.ResumeCalls);

        surface.CompleteSuspend(success: true);
        await Task.WhenAll(first, second);

        Assert.Equal(ensuresBeforeHide + 1, surface.EnsureCalls);
        Assert.Equal(resumesBeforeHide + 1, surface.ResumeCalls);
        Assert.Equal(1, surface.ShowCalls);
    }

    [Fact]
    public async Task Reopen_after_hide_during_pending_open_still_restores_window()
    {
        var surface = new FakeDashboardSurface { HoldEnsure = true };
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: false);

        Task firstOpen = coordinator.ShowFromTrayAsync();
        coordinator.HideToTray();
        Task secondOpen = coordinator.ShowFromTrayAsync();
        surface.CompleteEnsure();
        surface.CompleteSuspend(success: false);
        await Task.WhenAll(firstOpen, secondOpen);

        Assert.True(surface.Visible);
        Assert.True(surface.ShowCalls > 0);
    }

    [Fact]
    public void Repeated_hide_requests_start_only_one_suspend()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);

        coordinator.SetVisible(false);
        coordinator.HideToTray();

        Assert.Equal(1, surface.SuspendCalls);
    }

    [Fact]
    public async Task Visibility_notifications_after_hard_hide_do_not_revive_a_pending_open()
    {
        var surface = new FakeDashboardSurface { HoldEnsure = true };
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: false);

        Task firstOpen = coordinator.ShowFromTrayAsync();
        coordinator.HideToTray();
        coordinator.SetVisible(true);
        surface.CompleteEnsure();
        surface.CompleteSuspend(success: false);
        await firstOpen;

        Assert.Equal(1, surface.ShowCalls); // Only the original immediate shell presentation.
        Assert.False(surface.Visible);
        Assert.Equal(0, surface.ResumeCalls);
    }

    [Fact]
    public async Task Reopen_resumes_webview_before_making_it_visible()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        coordinator.HideToTray();
        surface.CompleteSuspend(success: true);
        await surface.PendingSuspend;
        surface.Events.Clear();

        await coordinator.ShowFromTrayAsync();

        int resumeIndex = surface.Events.IndexOf("resume");
        int visibleIndex = surface.Events.IndexOf("webview:visible");
        Assert.True(resumeIndex >= 0, "Restore must resume WebView2.");
        Assert.True(visibleIndex > resumeIndex, "WebView2 must be resumed before it becomes visible.");
    }

    [Fact]
    public async Task Renderer_reload_is_capped_at_five_attempts()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        for (int i = 0; i < 7; i++)
            await coordinator.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
        Assert.Equal(5, surface.ReloadCalls);
        Assert.Equal(5, surface.LoadingCalls);
        Assert.Equal(2, surface.ErrorCalls);
    }

    [Fact]
    public async Task Successful_navigation_resets_renderer_retry_budget()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        for (int i = 0; i < 5; i++)
        {
            await coordinator.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
            coordinator.NotifyNavigationSucceeded();
        }
        await coordinator.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
        Assert.Equal(5, surface.ReloadCalls);
        Assert.Equal(1, surface.ErrorCalls);

        // Manual retry from the error page navigates successfully and refills the budget.
        coordinator.NotifyNavigationSucceeded();
        await coordinator.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
        Assert.Equal(6, surface.ReloadCalls);
    }

    [Fact]
    public async Task Browser_recovery_is_single_flight()
    {
        var surface = new FakeDashboardSurface();
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: true);
        Task first = coordinator.HandleProcessFailureAsync(WebViewFailureKind.BrowserProcessExited);
        Task second = coordinator.HandleProcessFailureAsync(WebViewFailureKind.BrowserProcessExited);
        Assert.Equal(1, surface.RecoverCalls);
        surface.CompleteRecovery();
        await Task.WhenAll(first, second);
    }

    [Fact]
    public async Task Failed_restore_shows_retryable_error_state()
    {
        var surface = new FakeDashboardSurface { FailEnsure = true };
        using var coordinator = new WebViewTrayCoordinator(surface);
        coordinator.Start(initiallyVisible: false);

        await coordinator.ShowFromTrayAsync();

        Assert.Equal(1, surface.ErrorCalls);
    }

    [Fact]
    public void Webview_binding_never_duplicates_handlers_for_same_core()
    {
        var first = new object();
        var second = new object();
        int attaches = 0, detaches = 0;
        using var binding = new WebViewLifecycleBinding<object>(_ => attaches++, _ => detaches++);
        binding.Attach(first);
        binding.Attach(first);
        Assert.Equal(1, attaches);
        Assert.Equal(0, detaches);
        binding.Attach(second);
        Assert.Equal(2, attaches);
        Assert.Equal(1, detaches);
        binding.Dispose();
        binding.Dispose();
        Assert.Equal(2, detaches);
    }

    [Fact]
    public async Task Explicit_hard_request_shows_owner_before_creating_controller_and_publishes_only_at_ready()
    {
        var surface = new FakeDashboardSurface();
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(false);
        CancellationToken epoch = default;
        Task? joined = null;
        surface.OnShow = () => { Assert.True(epoch.CanBeCanceled); joined = c.ShowFromTrayAsync(); };
        Task first = c.OpenHardTrayAsync(true, e => { epoch = e; surface.Events.Add("request"); }, () => true);
        await first;
        Assert.Same(first, joined);
        Assert.Equal(["request", "shell", "ensure"], surface.Events.Where(e => e is "request" or "shell" or "ensure"));
        Assert.Equal(0, surface.PublishCalls);
        Assert.Equal(0, surface.NavigateAppCalls); // Wiring in Ensure started the document.
        Assert.True(c.TryCompleteHardOpen(epoch, () => true));
        Assert.False(c.TryCompleteHardOpen(epoch, () => true));
        Assert.Equal(1, surface.ShowCalls);
        Assert.Equal(1, surface.PublishCalls);
    }

    [Fact]
    public async Task Same_generation_failure_during_show_cannot_attach_or_publish()
    {
        var surface = new FakeDashboardSurface();
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(false);
        bool healthy = true;
        surface.OnShow = () => healthy = false;
        CancellationToken epoch = default;
        await c.OpenHardTrayAsync(true, e => epoch = e, () => healthy);
        Assert.False(epoch.IsCancellationRequested);
        Assert.Equal(0, surface.EnsureCalls);
        Assert.False(c.TryCompleteHardOpen(epoch, () => true));
        Assert.Equal(0, surface.PublishCalls);
        c.AbortHardOpen(epoch);
        Assert.True(epoch.IsCancellationRequested); // It still owned the failure/deadline path.
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Same_generation_failure_or_navigation_during_publish_cannot_complete_request(bool failed)
    {
        var surface = new FakeDashboardSurface();
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(false);
        bool healthy = true, sameDocument = true;
        CancellationToken epoch = default;
        await c.OpenHardTrayAsync(true, e => epoch = e, () => healthy);
        surface.OnPublish = () => { if (failed) healthy = false; else sameDocument = false; };
        Assert.False(c.TryCompleteHardOpen(epoch, () => sameDocument));
        Assert.False(epoch.IsCancellationRequested);
        if (!failed)
        {
            surface.OnPublish = null;
            Assert.True(c.TryCompleteHardOpen(epoch, () => true)); // A matching new acknowledgement can finish.
        }
        else
        {
            Assert.False(c.TryCompleteHardOpen(epoch, () => true));
            c.AbortHardOpen(epoch);
            Assert.True(epoch.IsCancellationRequested); // Failure, never success, retains ownership.
        }
        Assert.Equal(1, surface.ShowCalls);
    }

    [Fact]
    public async Task Intentional_occlusion_during_show_defers_boot_until_visible_and_does_not_activate_again()
    {
        var surface = new FakeDashboardSurface();
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(false);
        CancellationToken epoch = default;
        surface.OnShow = () => { surface.OwnerVisible = false; c.SetVisible(false); };
        await c.OpenHardTrayAsync(true, e => epoch = e, () => true);
        Assert.False(c.CanPresent(epoch));
        Assert.False(c.TryCompleteHardOpen(epoch, () => true));
        Assert.Equal(0, surface.EnsureCalls);
        Assert.Equal(0, surface.ReleaseCalls);
        surface.CompleteSuspend(true);
        surface.OwnerVisible = true;
        await c.ShowFromTrayAsync(activateWindow: false); // Actual uncover without a tray click.
        Assert.True(c.TryCompleteHardOpen(epoch, () => true));
        Assert.Equal(1, surface.EnsureCalls);
        Assert.Equal(1, surface.ShowCalls);
        Assert.Equal(0, surface.ErrorCalls);
    }

    [Theory]
    [InlineData("close")]
    [InlineData("exit")]
    [InlineData("deadline")]
    public async Task Close_exit_and_timeout_revoke_the_original_flight_before_any_late_callback(string end)
    {
        var surface = new FakeDashboardSurface { HoldEnsure = true };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(false);
        CancellationToken old = default;
        Task first = c.OpenHardTrayAsync(true, e => old = e, () => true);
        if (end == "close") c.HideToTray();
        else if (end == "exit") c.Stop();
        else c.AbortHardOpen(old);
        Assert.True(old.IsCancellationRequested);
        Assert.Equal(1, surface.ReleaseCalls);
        Assert.False(c.TryCompleteHardOpen(old, () => true));
        CancellationToken retry = default;
        if (end != "exit")
        {
            surface.HoldEnsure = false;
            await c.OpenHardTrayAsync(end == "close", e => retry = e, () => true);
            Assert.NotEqual(old, retry);
            c.AbortHardOpen(old);
            Assert.False(retry.IsCancellationRequested);
            Assert.True(c.TryCompleteHardOpen(retry, () => true));
        }
        else await c.OpenHardTrayAsync(true, _ => Assert.Fail("Stopped runtime started a request"), () => true);
        surface.CompleteEnsure();
        await first;
        Assert.Equal(end == "exit" ? 0 : 1, surface.PublishCalls);
        Assert.Equal(end == "close" ? 2 : 1, surface.ShowCalls);
        Assert.Equal(0, surface.ErrorCalls);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("fault")]
    [InlineData("late-success")]
    public async Task Resident_open_is_immediate_without_navigation_and_late_sleep_cannot_hide_it(string outcome)
    {
        var pending = new TaskCompletionSource<bool>();
        var surface = new FakeDashboardSurface { MountedDashboard = new(), Suspend = () => pending.Task };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        Assert.True(c.TryGetActiveEpoch(out var original));
        int initialPublish = surface.PublishCalls;
        surface.OnHide = () => { c.SetVisible(false); c.SetVisible(true); };
        c.HideToTray();
        c.HideToTray();
        Assert.False(original.IsCancellationRequested);
        Assert.False(surface.Visible);
        Assert.Equal(0, surface.ReleaseCalls);
        Assert.Equal(1, surface.SuspendCalls);
        Assert.Equal(initialPublish, surface.PublishCalls);
        surface.Events.Clear();
        Task open = c.ShowFromTrayAsync();
        Assert.True(open.IsCompletedSuccessfully); // Sleep intentionally has NOT completed.
        Assert.Equal(["resume", "shell", "webview:visible", "publish"], surface.Events);
        Assert.Equal(1, surface.EnsureCalls);
        Assert.Equal(1, surface.NavigateAppCalls); // Only initial launch, never warm restore.
        var lateResume = new TaskCompletionSource();
        surface.OnResume = () => lateResume.TrySetResult();
        if (outcome == "fault") pending.SetException(new InvalidOperationException("suspend refused"));
        else pending.SetResult(outcome == "late-success");
        if (outcome == "late-success") await lateResume.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(surface.Visible);
        Assert.Equal(outcome == "late-success" ? 3 : 2, surface.ResumeCalls);
        Assert.Equal(1, surface.ShowCalls);
        Assert.Equal(initialPublish + 1, surface.PublishCalls);
        Assert.Equal(0, surface.ErrorCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task New_close_wins_over_the_previous_sleep_and_false_is_not_polled(bool firstSucceeded)
    {
        var first = new TaskCompletionSource<bool>();
        var second = new TaskCompletionSource<bool>();
        var nextRequested = new TaskCompletionSource();
        var sleeps = new Queue<Task<bool>>([first.Task, second.Task]);
        var surface = new FakeDashboardSurface { MountedDashboard = new(), Suspend = () => {
            if (sleeps.Count == 1) nextRequested.TrySetResult();
            return sleeps.Dequeue();
        }};
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        c.HideToTray();
        Assert.True(c.ShowFromTrayAsync().IsCompletedSuccessfully);
        c.HideToTray();
        Assert.False(surface.Visible);
        Assert.Equal(1, surface.SuspendCalls);
        first.SetResult(firstSucceeded);
        if (!firstSucceeded) await nextRequested.Task.WaitAsync(TimeSpan.FromSeconds(3));
        second.SetResult(false);
        Assert.Equal(firstSucceeded ? 1 : 2, surface.SuspendCalls);
        Assert.Equal(2, surface.ResumeCalls);
        Assert.Equal(1, surface.ShowCalls);
        Assert.Equal(2, surface.PublishCalls);
        Assert.False(surface.Visible);
    }

    [Fact]
    public async Task A_new_X_during_the_warm_owner_show_cannot_publish_or_expose_the_child()
    {
        var surface = new FakeDashboardSurface { MountedDashboard = new(), Suspend = () => Task.FromResult(true) };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        c.HideToTray();
        surface.OnShow = () => c.HideToTray();
        await c.ShowFromTrayAsync();
        Assert.False(surface.Visible);
        Assert.False(surface.OwnerVisible);
        Assert.Equal(1, surface.PublishCalls);
        Assert.Equal(0, surface.ReleaseCalls);
    }

    [Fact]
    public async Task Resident_duplicate_from_Resume_and_passive_restore_after_X_never_enter_cold_boot()
    {
        var surface = new FakeDashboardSurface { MountedDashboard = new(), Suspend = () => Task.FromResult(true) };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        c.HideToTray();
        await c.ShowFromTrayAsync(activateWindow: false); // A queued passive restore is not a user click.
        Assert.False(surface.Visible);
        surface.OnResume = () =>
        {
            surface.OnResume = null;
            _ = c.ShowFromTrayAsync(); // A second genuine click may arrive while the owner is still hidden.
        };
        await c.ShowFromTrayAsync();
        Assert.Equal(1, surface.ShowCalls);
        Assert.Equal(1, surface.EnsureCalls);
        Assert.Equal(2, surface.ResumeCalls);
        Assert.Equal(2, surface.PublishCalls);
    }

    [Fact]
    public void Passive_visibility_during_hidden_Resume_cannot_cancel_the_deliberate_warm_show()
    {
        var surface = new FakeDashboardSurface { MountedDashboard = new(), Suspend = () => Task.FromResult(true) };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        c.HideToTray();
        surface.OnResume = () => c.SetVisible(false); // The HWND isn't visible yet by design.
        Assert.True(c.TryShowParkedDashboard());
        Assert.True(surface.Visible);
        Assert.Equal(1, surface.ShowCalls);
        Assert.Equal(2, surface.PublishCalls);
    }

    [Fact]
    public void A_confirmed_dead_core_during_the_warm_show_allows_cold_recovery_on_that_click()
    {
        var core = new object();
        var surface = new FakeDashboardSurface { MountedDashboard = core, Suspend = () => Task.FromResult(true) };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        c.HideToTray();
        surface.OnShow = () => surface.MountedDashboard = null;
        Assert.False(c.TryShowParkedDashboard());
        Assert.Equal(1, surface.ReleaseCalls);
        Assert.Equal(1, surface.PublishCalls);
        Assert.False(c.TryGetActiveEpoch(out _));
    }

    [Fact]
    public void Dead_parked_dashboard_is_retired_without_recovery_until_next_explicit_open()
    {
        var core = new object();
        var surface = new FakeDashboardSurface { MountedDashboard = core, Suspend = () => Task.FromResult(true) };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        c.HideToTray();
        surface.MountedDashboard = null; // Real ProcessFailed invalidates native bindings first.
        c.DiscardParkedDashboard(new object());
        Assert.Equal(0, surface.ReleaseCalls);
        c.DiscardParkedDashboard(core);
        c.SetVisible(true);
        Assert.Equal(1, surface.ReleaseCalls);
        Assert.Equal(1, surface.EnsureCalls);
        Assert.Equal(0, surface.RecoverCalls);
        Assert.Equal(0, surface.ReloadCalls);
        Assert.False(surface.Visible);
    }

    [Fact]
    public async Task Exit_releases_the_parked_core_without_reviving_a_late_suspend()
    {
        var pending = new TaskCompletionSource<bool>();
        var surface = new FakeDashboardSurface { MountedDashboard = new(), Suspend = () => pending.Task };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        c.HideToTray();
        Assert.Equal(0, surface.ReleaseCalls);
        c.Stop();
        pending.SetResult(true);
        await c.ShowFromTrayAsync();
        Assert.Equal(1, surface.ReleaseCalls);
        Assert.Equal(1, surface.ResumeCalls);
        Assert.False(surface.Visible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resident_reopen_has_no_panel_before_or_after_a_healthy_async_probe(bool parked)
    {
        var response = new TaskCompletionSource<bool>();
        object core = new();
        var surface = new FakeDashboardSurface {
            MountedDashboard = core, Probe = () => response.Task, Suspend = () => Task.FromResult(true)
        };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        int published = surface.PublishCalls;
        int schedulerReplays = 0;
        surface.OnReplayPendingScheduler = () => schedulerReplays++;
        HideResident(c, surface, parked);
        Assert.Equal(0, surface.ProbeCalls);
        Task restore = c.ShowFromTrayAsync();
        Assert.True(surface.OwnerVisible);
        Assert.Equal(1, surface.ShowCalls);
        Assert.Equal(1, surface.ProbeCalls);
        Assert.False(surface.Visible);
        Assert.Equal(0, surface.LoadingCalls);
        Assert.Equal(0, surface.ErrorCalls);
        Assert.Equal(published, surface.PublishCalls);
        Assert.Equal(0, schedulerReplays);
        Assert.False(restore.IsCompleted);
        response.SetResult(true);
        await restore;
        Assert.True(surface.Visible);
        Assert.Same(core, surface.MountedDashboard);
        Assert.Equal(0, surface.LoadingCalls);
        Assert.Equal(0, surface.ErrorCalls);
        Assert.Equal(0, surface.ReloadCalls);
        Assert.Equal(0, surface.ReleaseCalls);
        Assert.Equal(published + 1, surface.PublishCalls);
        Assert.Equal(1, schedulerReplays);
        Assert.Equal(1, surface.NavigateAppCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unresponsive_advisory_during_a_warm_wake_leaves_the_probe_in_charge(bool parked)
    {
        var clock = new ManualDeadlines();
        var response = new TaskCompletionSource<bool>();
        var surface = new FakeDashboardSurface {
            MountedDashboard = new(), Probe = () => response.Task, Suspend = () => Task.FromResult(true)
        };
        using var c = new WebViewTrayCoordinator(surface, deadlineDelay: clock.Delay);
        c.Start(true);
        HideResident(c, surface, parked);
        Task? duringResume = null;
        surface.OnResume = () => duringResume = c.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
        Task restore = c.ShowFromTrayAsync();
        Assert.NotNull(duringResume);
        await duringResume!;
        await c.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
        Assert.Equal(0, surface.ReloadCalls);
        Assert.Equal(0, surface.LoadingCalls);
        Assert.False(restore.IsCompleted);
        Assert.Equal(1, clock.Count(2));

        response.SetResult(true);
        await restore;
        Assert.True(surface.Visible);
        Assert.Equal(0, surface.RetryCalls);
        Assert.True(clock.IsCanceled(2));

        await c.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
        Assert.Equal(1, surface.ReloadCalls); // Outside the probe, the prior recovery policy/budget still applies.
        Assert.Equal(1, surface.LoadingCalls);
    }

    [Fact]
    public async Task Renderer_exit_during_a_warm_probe_keeps_the_existing_reload_and_mount_deadline()
    {
        var clock = new ManualDeadlines();
        var oldResponse = new TaskCompletionSource<bool>();
        object core = new();
        var surface = new FakeDashboardSurface { MountedDashboard = core, Probe = () => oldResponse.Task };
        using var c = new WebViewTrayCoordinator(surface, deadlineDelay: clock.Delay);
        c.Start(true);
        c.HideToTray();
        Task restore = c.ShowFromTrayAsync();
        await c.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
        oldResponse.SetResult(true);
        await restore;

        Assert.Equal(1, surface.ReloadCalls);
        Assert.Equal(1, surface.LoadingCalls);
        Assert.Equal(1, clock.Count(4));
        Assert.False(surface.Visible);
        Assert.Equal(1, surface.PublishCalls);
        c.NotifyDashboardNavigationStarted(core, 2);
        c.NotifyDashboardMounted(core, 1);
        Assert.False(surface.Visible);
        c.NotifyDashboardMounted(core, 2);
        Assert.True(surface.Visible);
        Assert.True(clock.IsCanceled(4));
        Assert.Equal(0, surface.RetryCalls);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Warm_resume_transfers_presentation_to_a_replacement_document(bool parked, bool browserExited)
    {
        var clock = new ManualDeadlines();
        object original = new();
        object replacement = browserExited ? new object() : original;
        var surface = new FakeDashboardSurface { MountedDashboard = original, Suspend = () => Task.FromResult(true) };
        using var c = new WebViewTrayCoordinator(surface, deadlineDelay: clock.Delay);
        c.Start(true);
        HideResident(c, surface, parked);
        Task recovery = Task.CompletedTask;
        surface.OnResume = () =>
        {
            surface.OnResume = null;
            surface.MountedDashboard = null;
            if (browserExited)
                recovery = c.HandleProcessFailureAsync(WebViewFailureKind.BrowserProcessExited);
            else
            {
                surface.PendingDashboard = original;
                c.NotifyDashboardNavigationStarted(original, 2);
            }
        };

        await c.ShowFromTrayAsync();
        Assert.Equal(0, surface.ProbeCalls);
        Assert.Equal(0, surface.ReleaseCalls);
        Assert.Equal(1, clock.Count(4));
        Assert.False(surface.Visible);
        if (browserExited)
        {
            surface.PendingDashboard = replacement;
            c.NotifyDashboardNavigationStarted(replacement, 2);
            surface.CompleteRecovery();
            await recovery;
        }
        surface.MountedDashboard = replacement;
        c.NotifyDashboardMounted(replacement, 1);
        Assert.False(surface.Visible);
        c.NotifyDashboardMounted(replacement, 2);
        Assert.True(surface.Visible);
        Assert.True(clock.IsCanceled(4));
        Assert.Equal(browserExited ? 1 : 0, surface.LoadingCalls);
        Assert.Equal(0, surface.RetryCalls);
    }

    private static void HideResident(WebViewTrayCoordinator coordinator, FakeDashboardSurface surface, bool parked)
    {
        if (parked) coordinator.HideToTray();
        else
        {
            surface.OwnerVisible = false;
            coordinator.SetVisible(false);
        }
    }

    [Fact]
    public async Task Resident_probe_rejection_retires_the_controller_and_exposes_a_retry()
    {
        var surface = new FakeDashboardSurface {
            MountedDashboard = new(), Probe = () => Task.FromResult(false)
        };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        c.HideToTray();
        await c.ShowFromTrayAsync();
        Assert.Equal(1, surface.ProbeCalls);
        Assert.False(surface.Visible);
        Assert.Equal(1, surface.ReleaseCalls);
        Assert.Equal(1, surface.ErrorCalls);
        Assert.Equal(1, surface.EnsureCalls); // No unsolicited creation.
    }

    [Fact]
    public async Task Synchronous_probe_delivers_scheduler_only_after_owner_and_child_are_ready()
    {
        var surface = new FakeDashboardSurface { MountedDashboard = new() };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        var ready = new List<bool>();
        surface.OnReplayPendingScheduler = () => ready.Add(surface.OwnerVisible && surface.Visible && !c.PresentingResident);
        c.HideToTray();
        await c.ShowFromTrayAsync();
        Assert.True(Assert.Single(ready));
    }

    [Fact]
    public async Task Silent_renderer_gets_one_retry_and_late_probe_cannot_touch_the_new_generation()
    {
        var clock = new ManualDeadlines();
        var oldReply = new TaskCompletionSource<bool>();
        var surfaced = new TaskCompletionSource();
        var surface = new FakeDashboardSurface {
            MountedDashboard = new(), Probe = () => oldReply.Task, OnError = () => surfaced.TrySetResult()
        };
        using var c = new WebViewTrayCoordinator(surface, deadlineDelay: clock.Delay);
        c.Start(true);
        Assert.True(c.TryGetActiveEpoch(out var oldEpoch));
        c.HideToTray();
        await c.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
        Assert.Equal(0, surface.ProbeCalls);
        Assert.Equal(0, surface.ReloadCalls);
        Assert.Equal(1, surface.EnsureCalls);

        Task first = c.ShowFromTrayAsync();
        Assert.Same(first, c.ShowFromTrayAsync());
        Assert.False(surface.Visible);
        Assert.Equal(1, surface.ProbeCalls);
        Assert.Equal(0, surface.LoadingCalls);
        Assert.Equal(0, surface.ErrorCalls);
        await c.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
        Assert.False(first.IsCompleted);
        Assert.Equal(0, surface.ReloadCalls);
        clock.Tick(2);
        await Task.WhenAll(first, surfaced.Task);
        Assert.Equal(0, surface.LoadingCalls);
        Assert.Equal(1, surface.ErrorCalls);
        Assert.Equal(1, surface.RetryCalls);
        Assert.Equal(1, surface.ReleaseCalls);
        Assert.True(oldEpoch.IsCancellationRequested);
        Assert.True(surface.OwnerVisible);

        object replacement = new();
        surface.MountedDashboard = replacement;
        CancellationToken retry = default;
        await c.OpenHardTrayAsync(false, token => retry = token, () => true);
        Assert.True(c.TryCompleteHardOpen(retry, () => ReferenceEquals(surface.MountedDashboard, replacement)));
        oldReply.SetResult(false);
        Assert.Equal(2, surface.EnsureCalls);
        Assert.Equal(2, surface.PublishCalls);
        Assert.Equal(1, surface.RetryCalls);
        Assert.True(surface.Visible);
        Assert.False(retry.IsCancellationRequested);
    }

    [Fact]
    public async Task Late_answer_after_a_new_close_cannot_show_or_recover_the_parked_dashboard()
    {
        var clock = new ManualDeadlines();
        var reply = new TaskCompletionSource<bool>();
        var surface = new FakeDashboardSurface { MountedDashboard = new(), Probe = () => reply.Task };
        using var c = new WebViewTrayCoordinator(surface, deadlineDelay: clock.Delay);
        c.Start(true);
        c.HideToTray();
        Task open = c.ShowFromTrayAsync();
        c.HideToTray();
        clock.Tick(2, includeCanceled: true);
        reply.SetResult(true);
        await open;
        Assert.False(surface.Visible);
        Assert.True(c.IsParked);
        Assert.Equal(0, surface.ErrorCalls);
        Assert.Equal(0, surface.ReleaseCalls);
        Assert.Equal(1, surface.PublishCalls);
        Assert.Equal(1, surface.EnsureCalls);
    }

    [Fact]
    public async Task Uncover_checks_a_resident_even_if_suspend_completed_synchronously()
    {
        var reply = new TaskCompletionSource<bool>();
        var surface = new FakeDashboardSurface {
            MountedDashboard = new(), Probe = () => reply.Task, Suspend = () => Task.FromResult(true)
        };
        using var c = new WebViewTrayCoordinator(surface);
        c.Start(true);
        c.HideToTray();
        surface.OnShow = () => surface.OwnerVisible = false;
        await c.ShowFromTrayAsync();
        Assert.Equal(0, surface.ProbeCalls);
        surface.OwnerVisible = true;
        Task open = c.ShowFromTrayAsync(false);
        Assert.Equal(1, surface.ProbeCalls);
        Assert.False(surface.Visible);
        reply.SetResult(true);
        await open;
        Assert.True(surface.Visible);
        Assert.Equal(2, surface.PublishCalls);
    }

    [Fact]
    public async Task Pending_soft_suspend_cannot_block_a_reopen_or_restart_another_core()
    {
        var clock = new ManualDeadlines();
        var resume = new TaskCompletionSource();
        var surface = new FakeDashboardSurface { MountedDashboard = new() };
        using var c = new WebViewTrayCoordinator(surface, deadlineDelay: clock.Delay);
        c.Start(true);

        surface.OwnerVisible = false;
        c.SetVisible(false);
        Task open = c.ShowFromTrayAsync();
        Assert.Equal(0, surface.ProbeCalls);
        Assert.False(surface.Visible);
        clock.Tick(1);
        await open;
        Assert.Equal(1, surface.ProbeCalls);
        Assert.Equal(2, surface.ResumeCalls);
        Assert.True(surface.Visible);

        Task? advisory = null;
        surface.OnResume = () =>
        {
            advisory = c.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
            resume.TrySetResult();
        };
        surface.CompleteSuspend(true);
        await resume.Task;
        Assert.NotNull(advisory);
        await advisory!;
        Assert.Equal(0, surface.ReloadCalls);
        Assert.Equal(0, surface.LoadingCalls);
        Assert.Equal(3, surface.ResumeCalls);
        Assert.Equal(1, surface.ShowCalls);
        Assert.Equal(2, surface.PublishCalls);
    }

    [Fact]
    public async Task Ignored_unresponsive_duplicate_cannot_cancel_the_current_probe()
    {
        var clock = new ManualDeadlines();
        var reply = new TaskCompletionSource<bool>();
        object core = new();
        var surface = new FakeDashboardSurface { MountedDashboard = core, Probe = () => reply.Task };
        using var c = new WebViewTrayCoordinator(surface, deadlineDelay: clock.Delay);
        c.Start(true);
        await c.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
        c.NotifyDashboardNavigationStarted(core, 1);
        c.NotifyDashboardMounted(core, 1);
        c.HideToTray();
        Task open = c.ShowFromTrayAsync();
        await c.HandleProcessFailureAsync(WebViewFailureKind.RendererUnresponsive);
        Assert.False(open.IsCompleted);
        reply.SetResult(true);
        await open;
        Assert.Equal(1, surface.ReloadCalls);
        Assert.True(surface.Visible);
        Assert.Equal(0, surface.ErrorCalls);
    }

    [Fact]
    public async Task A_new_navigation_during_probe_owns_its_mount_and_ignores_the_previous_reply()
    {
        var clock = new ManualDeadlines();
        var reply = new TaskCompletionSource<bool>();
        object core = new();
        var surface = new FakeDashboardSurface { MountedDashboard = core, Probe = () => reply.Task };
        using var c = new WebViewTrayCoordinator(surface, deadlineDelay: clock.Delay);
        c.Start(true);
        c.HideToTray();
        Task open = c.ShowFromTrayAsync();
        c.NotifyDashboardNavigationStarted(core, 4);
        reply.SetResult(false);
        await open;
        Assert.False(surface.Visible);
        Assert.Equal(0, surface.RetryCalls);
        Assert.True(clock.IsCanceled(2));
        c.NotifyDashboardMounted(core, 3);
        Assert.False(surface.Visible);
        c.NotifyDashboardMounted(core, 4);
        Assert.True(surface.Visible);
        clock.Tick(4, includeCanceled: true);
        Assert.Equal(0, surface.RetryCalls);
        Assert.Equal(0, surface.ReleaseCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reload_deadline_requires_mount_of_the_document_from_the_current_attempt(bool correctMount)
    {
        var clock = new ManualDeadlines();
        var surfaced = new TaskCompletionSource();
        object core = new();
        var surface = new FakeDashboardSurface { MountedDashboard = core, OnError = () => surfaced.TrySetResult() };
        using var c = new WebViewTrayCoordinator(surface, deadlineDelay: clock.Delay);
        c.Start(true);
        await c.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
        c.NotifyDashboardNavigationStarted(core, 10);
        await c.HandleProcessFailureAsync(WebViewFailureKind.Renderer);
        c.NotifyDashboardNavigationStarted(core, 11);
        Assert.Equal(1, clock.Count(4)); // Multiple failures must not keep extending the total wait.
        c.NotifyNavigationSucceeded();
        c.NotifyDashboardMounted(core, 10);
        c.NotifyDashboardMounted(new object(), 11);
        Assert.False(clock.IsCanceled(4));
        if (correctMount) c.NotifyDashboardMounted(core, 11);
        Assert.Equal(correctMount, clock.IsCanceled(4));
        clock.Tick(4, includeCanceled: true);
        if (!correctMount) await surfaced.Task;
        Assert.Equal(correctMount ? 0 : 1, surface.RetryCalls);
        Assert.Equal(correctMount ? 0 : 1, surface.ReleaseCalls);
    }

    private sealed class ManualDeadlines
    {
        private readonly List<(TimeSpan Budget, CancellationToken Token, TaskCompletionSource Tick)> _waits = [];
        internal Task Delay(TimeSpan budget, CancellationToken token)
        {
            var tick = new TaskCompletionSource();
            _waits.Add((budget, token, tick));
            return tick.Task; // Simulates a tick already queued when the dispatcher cancels the lease.
        }
        internal int Count(double seconds) => _waits.Count(w => w.Budget == TimeSpan.FromSeconds(seconds));
        internal bool IsCanceled(double seconds) => _waits.Single(w => w.Budget == TimeSpan.FromSeconds(seconds)).Token.IsCancellationRequested;
        internal void Tick(double seconds, bool includeCanceled = false)
        {
            foreach (var wait in _waits.Where(w => w.Budget == TimeSpan.FromSeconds(seconds) &&
                         (includeCanceled || !w.Token.IsCancellationRequested)).ToArray()) wait.Tick.TrySetResult();
        }
    }

    private sealed class FakeDashboardSurface : IDashboardSurface
    {
        private readonly TaskCompletionSource<bool> _ensure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _suspend = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _recovery = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool DashboardReady => true;
        public object? MountedDashboard { get; set; }
        public object? PendingDashboard { get; set; }
        public object? CurrentDashboard => MountedDashboard ?? PendingDashboard;
        public Func<Task<bool>>? Suspend { get; init; }
        public Func<Task<bool>>? Probe { get; init; }
        public int ProbeCalls { get; private set; }
        public Task<bool> ProbeRendererAsync(object core, CancellationToken _)
        {
            ProbeCalls++;
            return ReferenceEquals(core, MountedDashboard) ? Probe?.Invoke() ?? Task.FromResult(true) : Task.FromResult(false);
        }
        public Action? OnResume { get; set; }
        public bool OwnerVisible { get; set; } = true; // Normal startup has an already visible owner.
        public bool Visible { get; private set; } = true;
        public bool Resumed { get; private set; }
        public int ResumeCalls { get; private set; }
        public int NavigateAppCalls { get; private set; }
        public int ReloadCalls { get; private set; }
        public int LoadingCalls { get; private set; }
        public int ErrorCalls { get; private set; }
        public int RetryCalls { get; private set; }
        public Action? OnError { get; init; }
        public Exception? LastLoadException { get; private set; }
        public int RecoverCalls { get; private set; }
        public int EnsureCalls { get; private set; }
        public int SuspendCalls { get; private set; }
        public int ShowCalls { get; private set; }
        public bool FailEnsure { get; set; }
        public bool HoldEnsure { get; set; }
        public List<string> Events { get; } = new();
        public Action? OnSuspendStarted { get; set; }
        public Task PendingSuspend => _suspend.Task;
        public Action? OnHide { get; set; }
        public Action? OnShow { get; set; }
        public Action? OnPublish { get; set; }
        public Action? OnReplayPendingScheduler { get; set; }
        public void ReplayPendingScheduler() => OnReplayPendingScheduler?.Invoke();
        public Func<Task>? NextEnsure { get; set; }
        public int ReleaseCalls { get; private set; }
        public int PublishCalls { get; private set; }
        public void ReleaseDashboard() => ReleaseCalls++;
        public void HideWindow() { OwnerVisible = false; Visible = false; OnHide?.Invoke(); }
        public void ShowAndActivateWindow() { Events.Add("shell"); OwnerVisible = true; ShowCalls++; OnShow?.Invoke(); }
        public Task EnsureWebViewAsync(CancellationToken _)
        {
            Events.Add("ensure"); EnsureCalls++;
            if (NextEnsure != null) return NextEnsure();
            if (FailEnsure) throw new InvalidOperationException("webview initialization failed");
            return HoldEnsure ? _ensure.Task : Task.CompletedTask;
        }
        public void SetWebViewVisible(bool visible)
        {
            Events.Add(visible ? "webview:visible" : "webview:hidden");
            Visible = visible;
        }
        public Task<bool> SuspendAsync(CancellationToken _)
        {
            SuspendCalls++;
            OnSuspendStarted?.Invoke();
            return Suspend?.Invoke() ?? _suspend.Task;
        }
        public void Resume()
        {
            Events.Add("resume");
            Resumed = true;
            ResumeCalls++;
            OnResume?.Invoke();
        }
        public void NavigateApp() => NavigateAppCalls++;
        public void Reload() => ReloadCalls++;
        public void ShowLoading() => LoadingCalls++;
        public void ShowLoadError() { ErrorCalls++; OnError?.Invoke(); }
        public void ShowLoadError(Exception cause)
        {
            LastLoadException = cause;
            ShowLoadError();
        }
        public void ShowRendererRetry() { RetryCalls++; ShowLoadError(); }
        public Task RecoverBrowserAsync(CancellationToken _) { RecoverCalls++; return _recovery.Task; }
        public void PublishFreshState(bool newDocument = false) { Events.Add("publish"); PublishCalls++; OnPublish?.Invoke(); }
        public void FailRecovery() => _recovery.TrySetException(new InvalidOperationException("late failure"));
        public void CompleteSuspend(bool success) => _suspend.TrySetResult(success);
        public void CompleteEnsure() => _ensure.TrySetResult(true);
        public void CompleteRecovery() => _recovery.TrySetResult(true);
    }
}

using VoltManager.Services;

namespace VoltManager.Tests;

public sealed class WebViewTrayCoordinatorTests
{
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

    private sealed class FakeDashboardSurface : IDashboardSurface
    {
        private readonly TaskCompletionSource<bool> _ensure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _suspend = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _recovery = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool DashboardReady => true;
        public bool OwnerVisible { get; set; }
        public bool Visible { get; private set; } = true;
        public bool Resumed { get; private set; }
        public int ResumeCalls { get; private set; }
        public int NavigateAppCalls { get; private set; }
        public int ReloadCalls { get; private set; }
        public int LoadingCalls { get; private set; }
        public int ErrorCalls { get; private set; }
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
            return _suspend.Task;
        }
        public void Resume()
        {
            Events.Add("resume");
            Resumed = true;
            ResumeCalls++;
        }
        public void NavigateApp() => NavigateAppCalls++;
        public void Reload() => ReloadCalls++;
        public void ShowLoading() => LoadingCalls++;
        public void ShowLoadError() => ErrorCalls++;
        public Task RecoverBrowserAsync(CancellationToken _) { RecoverCalls++; return _recovery.Task; }
        public void PublishFreshState(bool newDocument = false) { PublishCalls++; OnPublish?.Invoke(); }
        public void FailRecovery() => _recovery.TrySetException(new InvalidOperationException("late failure"));
        public void CompleteSuspend(bool success) => _suspend.TrySetResult(success);
        public void CompleteEnsure() => _ensure.TrySetResult(true);
        public void CompleteRecovery() => _recovery.TrySetResult(true);
    }
}

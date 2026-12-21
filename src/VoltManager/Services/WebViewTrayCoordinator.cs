namespace VoltManager.Services;

internal interface IDashboardSurface
{
    bool DashboardReady { get; }
    object? MountedDashboard { get; }
    bool OwnerVisible { get; }
    void HideWindow();
    void ReleaseDashboard();
    void ShowAndActivateWindow();
    Task EnsureWebViewAsync(CancellationToken cancellationToken);
    void SetWebViewVisible(bool visible);
    Task<bool> SuspendAsync(CancellationToken cancellationToken);
    void Resume();
    void NavigateApp();
    void ReplayPendingScheduler();
    void Reload();
    void ShowLoading();
    void ShowLoadError();
    Task RecoverBrowserAsync(CancellationToken cancellationToken);
    void PublishFreshState(bool newDocument = false);
}

internal enum WebViewFailureKind
{
    Renderer,
    RendererUnresponsive,
    BrowserProcessExited,
}

/// <summary>Owned by the WPF dispatcher. Park a usable document in place; only retire an
/// interrupted, failed or explicitly stopped controller generation.</summary>
internal sealed class WebViewTrayCoordinator : IDisposable
{
    private static readonly TimeSpan[] BrowserRecoveryDelays =
        [TimeSpan.Zero, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1)];
    private readonly IDashboardSurface _surface;
    private readonly Func<TimeSpan, CancellationToken, Task> _recoveryDelay;
    private readonly RestartableLifecycle _lifecycle = new();
    private WebViewFailureBudget _rendererBudget = new();
    private bool _rendererBudgetExhausted;
    private Task? _recoveryTask, _showTask, _suspendTask;
    private Func<bool>? _hardOpen; // Request-local health, independent of owner visibility.
    private bool _started, _visible, _showingShell, _activatedForShow, _disposed;
    private long _visibilityRevision, _warmForegroundRevision = -1;
    private object? _parkedCore;
    internal bool IsParked => _parkedCore != null;
    internal bool PresentingResident { get; private set; }
#if VOLTMANAGER_VALIDATION_HOOKS
    internal Action<bool>? ValidationRestoreRequest { get; set; }
#endif

    public WebViewTrayCoordinator(IDashboardSurface surface,
        Func<TimeSpan, CancellationToken, Task>? recoveryDelay = null)
    {
        _surface = surface;
        _recoveryDelay = recoveryDelay ?? ((delay, token) => Task.Delay(delay, token));
    }

    public void Start(bool initiallyVisible)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;
        _started = true;
        _surface.SetWebViewVisible(false);
        if (initiallyVisible) _ = ShowFromTrayAsync(activateWindow: false);
    }

    internal bool TryGetActiveEpoch(out CancellationToken epoch)
    {
        if (_started && _lifecycle.IsStarted) { epoch = _lifecycle.Start(); return true; }
        epoch = new CancellationToken(canceled: true);
        return false;
    }

    internal long VisibilityRevision => Interlocked.Read(ref _visibilityRevision);

    internal bool CanPresent(CancellationToken epoch) => _visible && _lifecycle.IsCurrent(epoch);

    public void HideToTray(Action? beforeHardHide = null)
    {
        if (!_started || IsParked) return;
        if (_hardOpen == null && _recoveryTask is not { IsCompleted: false } &&
            TryGetActiveEpoch(out var epoch) && _surface.MountedDashboard is { } core)
        {
            _parkedCore = core; // Set intent BEFORE any synchronous WPF visibility callbacks.
            _visible = false;
            long revision = ++_visibilityRevision;
            _showTask = null;
            bool Current() => revision == _visibilityRevision && ReferenceEquals(core, _parkedCore);
            _surface.SetWebViewVisible(false);
            if (Current()) _surface.HideWindow();
            if (Current()) RequestSuspend(epoch);
            return;
        }

        beforeHardHide?.Invoke();
        EndDashboardGeneration();
        _surface.HideWindow();
    }

    // An exited renderer/browser can invalidate the binding immediately in its native event.
    // The WPF caller disposes outside that callback, but only if this exact park still owns it.
    internal void DiscardParkedDashboard(object deadCore)
    {
        if (ReferenceEquals(_parkedCore, deadCore)) EndDashboardGeneration();
    }

    internal bool TryShowParkedDashboard()
    {
        if (_parkedCore is not { } core || !TryGetActiveEpoch(out var epoch)) return false;
        if (!ReferenceEquals(core, _surface.MountedDashboard))
        {
            EndDashboardGeneration();
            return false; // The current deliberate click can take the cold path.
        }
        _parkedCore = null;
        _visible = true;
        long revision = ++_visibilityRevision;
        bool Current() => CanPresent(epoch) && revision == _visibilityRevision;
        PresentingResident = true;
        try
        {
            // Hide/show events during Resume still describe the intentionally hidden owner.
            // Recheck the real owner immediately after showing; don't wait for an old sleep.
            _showingShell = true;
            try
            {
                try { _surface.Resume(); }
                catch (Exception ex) { Logger.Warn("WebView resume deferred to visibility: " + ex.Message); }
                if (Current()) PresentShell(); // Making the controller visible also resumes it.
            }
            finally { _showingShell = false; }
            if (!Current()) return true;
            if (!ReferenceEquals(core, _surface.MountedDashboard)) { EndDashboardGeneration(); return false; }
            if (!_surface.OwnerVisible) { SetVisible(false); return true; }
            _surface.SetWebViewVisible(true);
            if (Current() && _surface.OwnerVisible && ReferenceEquals(core, _surface.MountedDashboard))
            {
                _warmForegroundRevision = revision;
                _surface.PublishFreshState();
            }
            return true;
        }
        catch (Exception ex)
        {
            if (!Current()) return true;
            Logger.Warn("Resident dashboard restore interrupted: " + ex.Message);
            if (!ReferenceEquals(core, _surface.MountedDashboard)) { EndDashboardGeneration(); return false; }
            // A non-fatal host/publication error isn't evidence that the controller died.
            if (!_surface.OwnerVisible) HideToTray();
            return true;
        }
        finally { PresentingResident = false; }
    }

    private void EndDashboardGeneration()
    {
        _hardOpen = null;
        _parkedCore = null;
        _visible = false;
        ++_visibilityRevision;
        bool hadControllerGeneration = _lifecycle.Stop();
        _recoveryTask = _showTask = _suspendTask = null;
        _activatedForShow = false;
        _surface.SetWebViewVisible(false);
        if (hadControllerGeneration) _surface.ReleaseDashboard();
    }

    internal Task OpenHardTrayAsync(bool activateWindow, Action<CancellationToken> installRequest, Func<bool> healthy)
    {
        if (!_started || _lifecycle.IsStarted) return Task.CompletedTask;
        _hardOpen = healthy;
        return StartShowAsync(activateWindow, installRequest);
    }

    internal void AbortHardOpen(CancellationToken epoch)
    {
        if (_hardOpen != null && _lifecycle.IsCurrent(epoch)) EndDashboardGeneration();
    }

    internal bool TryCompleteHardOpen(CancellationToken epoch, Func<bool> currentDocument)
    {
        var request = _hardOpen;
        bool Current() => request != null && ReferenceEquals(request, _hardOpen) && CanPresent(epoch) &&
            _surface.OwnerVisible && request() && currentDocument();
        if (!Current()) return false;
        _surface.PublishFreshState(newDocument: true);
        // Publishing can synchronously close, fail, navigate or request a new destination.
        if (!Current()) return false;
        _hardOpen = null;
        return true;
    }

    public Task ShowFromTrayAsync(bool activateWindow = true)
    {
        if (IsParked)
        {
            if (!activateWindow || TryShowParkedDashboard()) return Task.CompletedTask;
        }
        else if (PresentingResident) return Task.CompletedTask;
        return StartShowAsync(activateWindow);
    }

    private Task StartShowAsync(bool activateWindow, Action<CancellationToken>? installRequest = null)
    {
        if (!_started) return Task.CompletedTask;
        if (!_lifecycle.IsStarted)
        {
            _rendererBudget = new();
            _rendererBudgetExhausted = false;
        }
        CancellationToken epoch = _lifecycle.Start();
        _visible = true;
        long revision = _visibilityRevision;
        var request = _hardOpen;
        if (_showTask is { IsCompleted: false } existing)
        {
            if (activateWindow && !_activatedForShow)
            {
                PresentShell();
                ReconcileRestoreVisibility(epoch, revision, request);
            }
            return existing;
        }

        // Publish the flight BEFORE Show(), Ensure or a suspend callback can reenter.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _showTask = completion.Task;
        _activatedForShow = false;
#if VOLTMANAGER_VALIDATION_HOOKS
        ValidationRestoreRequest?.Invoke(request != null);
#endif
        try
        {
            installRequest?.Invoke(epoch); // Both deadlines, route and request identity precede even a reentrant Show().
            if (CanRestore(epoch, revision, request) && activateWindow && !_activatedForShow) PresentShell();
            _ = RestoreVisibleAsync(completion, epoch, revision, request);
        }
        catch (Exception ex) { completion.TrySetException(ex); }
        return completion.Task;
    }

    private bool CanRestore(CancellationToken epoch, long revision, Func<bool>? request)
        => CanPresent(epoch) && revision == _visibilityRevision &&
           (request == null || ReferenceEquals(request, _hardOpen) && request());

    private bool ReconcileRestoreVisibility(CancellationToken epoch, long revision, Func<bool>? request)
    {
        if (!CanRestore(epoch, revision, request)) return false;
        if (_surface.OwnerVisible) return true;
        // Show can suppress a synchronous cover notification; a cover can also outlast a pending suspend.
        // Record the real hidden state so the next passive uncover actually starts a fresh restore.
        SetVisible(false);
        return false;
    }

    private void PresentShell()
    {
        _activatedForShow = true;
        _showingShell = true;
        try { _surface.ShowAndActivateWindow(); }
        finally { _showingShell = false; }
    }

    public void SetVisible(bool visible)
    {
        // A visibility notification has no authority to open a dormant dashboard.
        if (IsParked || _showingShell || !TryGetActiveEpoch(out var epoch) || _visible == visible) return;
        if (visible) { _ = ShowFromTrayAsync(activateWindow: false); return; }

        _visible = false;
        ++_visibilityRevision;
        _showTask = null;
        _surface.SetWebViewVisible(false);
        RequestSuspend(epoch);
    }

    private void RequestSuspend(CancellationToken epoch)
    {
        if (_suspendTask is { IsCompleted: false }) return;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _suspendTask = completion.Task;
        _ = SuspendHiddenAsync(completion, epoch, _visibilityRevision, _surface.MountedDashboard);
    }

    private async Task SuspendHiddenAsync(TaskCompletionSource completion, CancellationToken epoch, long revision, object? core)
    {
        bool suspended = false;
        try { suspended = await _surface.SuspendAsync(epoch).WaitAsync(epoch); }
        catch (Exception) when (epoch.IsCancellationRequested) { }
        catch (Exception ex) { Logger.Warn("WebView TrySuspend failed: " + ex.Message); }

        if (ReferenceEquals(completion.Task, _suspendTask)) _suspendTask = null;
        completion.TrySetResult();
        if (revision == _visibilityRevision || !_lifecycle.IsCurrent(epoch) || core == null ||
            !ReferenceEquals(core, _surface.MountedDashboard)) return;
        if (suspended && _visible && _warmForegroundRevision == _visibilityRevision && _surface.OwnerVisible)
        {
            // Late success after a warm show: correct only this core, without showing/activating again.
            try { _surface.Resume(); }
            catch (Exception ex) { Logger.Warn("WebView late resume failed: " + ex.Message); }
        }
        else if (!suspended && ReferenceEquals(core, _parkedCore))
            RequestSuspend(epoch); // A newer X lost its turn to the old in-flight attempt. Try it once.
    }

    private async Task RestoreVisibleAsync(TaskCompletionSource completion, CancellationToken epoch, long revision, Func<bool>? request)
    {
        bool MayPresent() => ReconcileRestoreVisibility(epoch, revision, request);
        try
        {
            if (!MayPresent()) return; // A close/failure/minimize during Show already revoked this flight.
            await (_suspendTask ?? Task.CompletedTask).WaitAsync(epoch);
            if (!MayPresent()) return;
            Task? recoveryAtStart = _recoveryTask;
            if (recoveryAtStart is { IsCompleted: false })
                await recoveryAtStart.WaitAsync(epoch);
            else
            {
                await _surface.EnsureWebViewAsync(epoch).WaitAsync(epoch);
                if (!MayPresent()) return;
                // The controller can exit while its Ensure/cache barrier is pending.
                // Do not resume a half-wired replacement or let the old open publish.
                if (_recoveryTask is { } replacement && !ReferenceEquals(replacement, recoveryAtStart))
                    await replacement.WaitAsync(epoch);
            }
            if (!MayPresent() || !_surface.DashboardReady) return;
            _surface.Resume();
            if (!MayPresent()) return;
            _surface.SetWebViewVisible(true);
            // WireWebViewCore already navigated the fresh controller. Only the matching
            // route acknowledgement publishes this open's initial snapshot.
            if (!MayPresent() || request != null) return;
            _surface.NavigateApp();
            if (MayPresent()) _surface.PublishFreshState();
            // A minimized or covered document may have rejected the shortcut before this restore.
            // An already mounted router will not emit another checkpoint merely because it became visible.
            if (MayPresent() && _surface.MountedDashboard != null)
                _surface.ReplayPendingScheduler();
        }
        catch (Exception) when (!CanRestore(epoch, revision, request)) { }
        catch (Exception ex)
        {
            Logger.Error("WebView restore failed", ex);
            _surface.ShowLoadError();
        }
        finally { completion.TrySetResult(); }
    }

    public Task HandleProcessFailureAsync(WebViewFailureKind kind)
    {
        if (!TryGetActiveEpoch(out var epoch)) return Task.CompletedTask;
        if (kind is WebViewFailureKind.Renderer or WebViewFailureKind.RendererUnresponsive)
        {
            if (kind == WebViewFailureKind.RendererUnresponsive && !_rendererBudget.TryTakeUnresponsiveReload())
                return Task.CompletedTask;
            if (_rendererBudget.TryTakeRendererReload()) { _surface.ShowLoading(); _surface.Reload(); }
            else { _rendererBudgetExhausted = true; _surface.ShowLoadError(); }
            return Task.CompletedTask;
        }

        if (_recoveryTask is { IsCompleted: false } existing) return existing;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _recoveryTask = completion.Task;
        _surface.ShowLoading();
        _ = RecoverBrowserAsync(completion, epoch);
        return completion.Task;
    }

    private async Task RecoverBrowserAsync(TaskCompletionSource completion, CancellationToken epoch)
    {
        try
        {
            for (int attempt = 0; attempt < BrowserRecoveryDelays.Length; attempt++)
            {
                try
                {
                    if (BrowserRecoveryDelays[attempt] > TimeSpan.Zero)
                        await _recoveryDelay(BrowserRecoveryDelays[attempt], epoch).WaitAsync(epoch);
                    epoch.ThrowIfCancellationRequested();
                    await _surface.RecoverBrowserAsync(epoch).WaitAsync(epoch);
                    return;
                }
                catch (Exception) when (epoch.IsCancellationRequested) { return; }
                catch (Exception ex) when (attempt + 1 < BrowserRecoveryDelays.Length)
                {
                    Logger.Warn($"WebView browser recovery attempt {attempt + 1} failed: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            if (!_lifecycle.IsCurrent(epoch)) return;
            Logger.Error("WebView re-init after browser exit failed", ex);
            if (_visible || _hardOpen != null) _surface.ShowLoadError();
        }
        finally { completion.TrySetResult(); }
    }

    public void NotifyNavigationSucceeded()
    {
        if (!_rendererBudgetExhausted) return;
        _rendererBudgetExhausted = false;
        _rendererBudget.ResetRendererReloadBudget();
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        EndDashboardGeneration();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _lifecycle.Dispose();
    }
}

using VoltManager.Host;

namespace VoltManager.WebView;

internal interface IDashboardSurface
{
    bool DashboardReady { get; }
    object? CurrentDashboard { get; }
    object? MountedDashboard { get; }
    bool OwnerVisible { get; }
    void HideWindow();
    void ReleaseDashboard();
    void ShowAndActivateWindow();
    Task EnsureWebViewAsync(CancellationToken cancellationToken);
    void SetWebViewVisible(bool visible);
    Task<bool> SuspendAsync(CancellationToken cancellationToken);
    Task<bool> ProbeRendererAsync(object dashboard, CancellationToken cancellationToken);
    void Resume();
    void NavigateApp();
    void ReplayPendingScheduler();
    void Reload();
    void ShowLoading();
    void ShowLoadError();
    void ShowLoadError(Exception initializationFailure) => ShowLoadError();
    void ShowRendererRetry();
    void ShowRendererRetry(Exception initializationFailure) => ShowRendererRetry();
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
    private static readonly TimeSpan SuspendWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RendererReplyWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReloadMountWait = TimeSpan.FromSeconds(4);
    private readonly IDashboardSurface _surface;
    private readonly Func<TimeSpan, CancellationToken, Task> _recoveryDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _deadlineDelay;
    private readonly RestartableLifecycle _lifecycle = new();
    private WebViewFailureBudget _rendererBudget = new();
    private bool _rendererBudgetExhausted;
    private Task? _recoveryTask, _showTask, _suspendTask, _residentTask;
    private CancellationTokenSource? _residentProbe, _reloadDeadline;
    private (object Core, ulong Navigation)? _reloadDocument;
    private Func<bool>? _hardOpen; // Request-local health, independent of owner visibility.
    private bool _started, _visible, _showingShell, _activatedForShow, _resumingResident, _disposed;
    private long _visibilityRevision, _warmForegroundRevision = -1;
    private object? _parkedCore;
    internal bool IsParked => _parkedCore != null;
    internal bool PresentingResident { get; private set; }
    private bool WarmWakeInProgress => PresentingResident || _resumingResident || _residentProbe != null;

    public WebViewTrayCoordinator(IDashboardSurface surface,
        Func<TimeSpan, CancellationToken, Task>? recoveryDelay = null,
        Func<TimeSpan, CancellationToken, Task>? deadlineDelay = null)
    {
        _surface = surface;
        _recoveryDelay = recoveryDelay ?? Task.Delay;
        _deadlineDelay = deadlineDelay ?? Task.Delay;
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
            CancelResidentProbe();
            CancelReloadDeadline();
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
            if (!ReferenceEquals(core, _surface.MountedDashboard) && _reloadDeadline == null)
            {
                EndDashboardGeneration();
                return false;
            }
            if (!_surface.OwnerVisible) { SetVisible(false); return true; }
            if (_reloadDeadline != null) return true; // An event during Resume already transferred ownership.
            _warmForegroundRevision = revision; // Also repair a late suspend while the probe is still pending.
            PresentingResident = false;
            _ = CheckResidentAsync(core, epoch, revision);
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

    private Task CheckResidentAsync(object core, CancellationToken epoch, long revision)
    {
        if (_residentTask is { IsCompleted: false } existing) return existing;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = CancellationTokenSource.CreateLinkedTokenSource(epoch);
        _residentTask = completion.Task;
        _residentProbe = probe;
        _ = CheckAsync();
        return completion.Task;

        async Task CheckAsync()
        {
            using (probe)
            {
                bool OwnsProbe() => ReferenceEquals(_residentProbe, probe) && CanPresent(epoch) &&
                    revision == _visibilityRevision && _surface.OwnerVisible &&
                    ReferenceEquals(core, _surface.CurrentDashboard);
                try
                {
                    if (!OwnsProbe()) return;
                    Task<bool> reply = _surface.ProbeRendererAsync(core, probe.Token);
                    // A healthy WebView replies asynchronously too. Keep this warm check silent.
                    bool returned = await CompletesWithinAsync(reply, RendererReplyWait, probe.Token);
                    if (!OwnsProbe()) return;
                    if (!returned || !await reply || !ReferenceEquals(core, _surface.MountedDashboard))
                    {
                        Logger.Warn("Resident dashboard did not answer its renderer check.");
                        FailRendererRecovery(epoch);
                        return;
                    }
                    _surface.SetWebViewVisible(true);
                    if (!OwnsProbe() || !ReferenceEquals(core, _surface.MountedDashboard)) return;
                    _surface.PublishFreshState();
                    if (OwnsProbe() && ReferenceEquals(core, _surface.MountedDashboard))
                        _surface.ReplayPendingScheduler();
                }
                catch (Exception ex) when (OwnsProbe())
                {
                    Logger.Warn("Resident dashboard renderer check failed: " + ex.Message);
                    FailRendererRecovery(epoch);
                }
                catch (Exception) when (!OwnsProbe()) { }
                finally
                {
                    if (ReferenceEquals(_residentProbe, probe)) _residentProbe = null;
                    if (ReferenceEquals(_residentTask, completion.Task)) _residentTask = null;
                    completion.TrySetResult();
                }
            }
        }
    }

    private async Task<bool> CompletesWithinAsync(Task operation, TimeSpan budget, CancellationToken cancellationToken)
    {
        if (operation.IsCompleted) { await operation; return true; }
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // The native WebView task may complete even after a timeout or retirement.
        _ = operation.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            Task delay = _deadlineDelay(budget, timer.Token);
            if (await Task.WhenAny(operation, delay).WaitAsync(cancellationToken) != operation)
            {
                await delay;
                return false;
            }
            await operation;
            return true;
        }
        finally { timer.Cancel(); }
    }

    private static void CancelDeadline(ref CancellationTokenSource? deadline)
    {
        var active = deadline;
        deadline = null;
        active?.Cancel();
    }

    private void CancelResidentProbe()
    {
        _residentTask = null;
        CancelDeadline(ref _residentProbe);
    }

    private void FailRendererRecovery(CancellationToken epoch, Exception? initializationFailure = null)
    {
        if (!_lifecycle.IsCurrent(epoch) || IsParked) return;
        if (_hardOpen != null)
        {
            // The hard tray request already owns its retry/route.
            if (initializationFailure == null) _surface.ShowLoadError();
            else _surface.ShowLoadError(initializationFailure);
            return;
        }
        long failedRevision = _visibilityRevision + 1;
        EndDashboardGeneration();
        if (!_started || _visibilityRevision != failedRevision || _lifecycle.IsStarted) return;
        if (initializationFailure == null) _surface.ShowRendererRetry();
        else _surface.ShowRendererRetry(initializationFailure);
    }

    private void EndDashboardGeneration()
    {
        _hardOpen = null;
        _parkedCore = null;
        _visible = false;
        CancelResidentProbe();
        CancelReloadDeadline();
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
            if (!activateWindow) return Task.CompletedTask;
            if (TryShowParkedDashboard()) return _residentTask ?? Task.CompletedTask;
        }
        else if (_residentTask is { IsCompleted: false } pending) return pending;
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
        CancelResidentProbe();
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
        if (!_lifecycle.IsCurrent(epoch) || core == null ||
            !ReferenceEquals(core, _surface.MountedDashboard)) return;
        if (suspended && _visible && _warmForegroundRevision == _visibilityRevision && _surface.OwnerVisible)
        {
            // Late success after a warm show: correct only this core, without showing/activating again.
            try { ResumeResident(); }
            catch (Exception ex) { Logger.Warn("WebView late resume failed: " + ex.Message); }
        }
        else if (!suspended && revision != _visibilityRevision && ReferenceEquals(core, _parkedCore))
            RequestSuspend(epoch); // A newer X lost its turn to the old in-flight attempt. Try it once.
    }

    private async Task RestoreVisibleAsync(TaskCompletionSource completion, CancellationToken epoch, long revision, Func<bool>? request)
    {
        bool MayPresent() => ReconcileRestoreVisibility(epoch, revision, request);
        try
        {
            if (!MayPresent()) return; // A close/failure/minimize during Show already revoked this flight.
            Task pendingSuspend = _suspendTask ?? Task.CompletedTask;
            bool wakingResident = revision > 0 && _surface.MountedDashboard != null;
            if (!await CompletesWithinAsync(pendingSuspend, SuspendWait, epoch))
                Logger.Warn("WebView suspension did not finish before reopening; checking the resumed renderer.");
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
            if (wakingResident) _warmForegroundRevision = revision;
            object? resident = wakingResident && request == null ? _surface.MountedDashboard : null;
            if (resident != null)
            {
                ResumeResident();
                if (MayPresent() && ReferenceEquals(resident, _surface.MountedDashboard))
                    await CheckResidentAsync(resident, epoch, revision);
                return; // A replacement or new navigation owns its own mount.
            }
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
            _surface.ShowLoadError(ex);
        }
        finally { completion.TrySetResult(); }
    }

    private void ResumeResident()
    {
        bool alreadyResuming = _resumingResident;
        _resumingResident = true;
        try { _surface.Resume(); }
        finally { _resumingResident = alreadyResuming; }
    }

    public Task HandleProcessFailureAsync(WebViewFailureKind kind)
    {
        if (!TryGetActiveEpoch(out var epoch)) return Task.CompletedTask;
        if (kind is WebViewFailureKind.Renderer or WebViewFailureKind.RendererUnresponsive)
        {
            if (IsParked) return Task.CompletedTask; // Sleep can make an intact renderer look unresponsive.
            if (kind == WebViewFailureKind.RendererUnresponsive)
            {
                // A just-resumed renderer can report a stale warning. Let the bounded check
                // distinguish that from a real failure; only exits bypass the check.
                if (WarmWakeInProgress || !_rendererBudget.TryTakeUnresponsiveReload())
                    return Task.CompletedTask;
            }
            CancelResidentProbe();
            _reloadDocument = null; // Only a new NavigationStarting/RouterMounted pair can satisfy this reload.
            if (_rendererBudget.TryTakeRendererReload())
            {
                ArmReloadDeadline(epoch);
                _surface.ShowLoading();
                _surface.Reload();
            }
            else
            {
                _rendererBudgetExhausted = true;
                CancelReloadDeadline();
                _surface.ShowLoadError();
            }
            return Task.CompletedTask;
        }

        bool warmRecovery = WarmWakeInProgress || _reloadDeadline != null;
        CancelResidentProbe();
        if (warmRecovery)
        {
            _reloadDocument = null;
            ArmReloadDeadline(epoch); // Keep the same deadline if a reload was already running.
        }
        if (_recoveryTask is { IsCompleted: false } existing) return existing;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _recoveryTask = completion.Task;
        _surface.ShowLoading();
        _ = RecoverBrowserAsync(completion, epoch);
        return completion.Task;
    }

    internal void NotifyDashboardNavigationStarted(object core, ulong navigation)
    {
        if (!ReferenceEquals(core, _surface.CurrentDashboard)) return;
        if (WarmWakeInProgress && TryGetActiveEpoch(out var epoch))
        {
            CancelResidentProbe();
            ArmReloadDeadline(epoch);
        }
        if (_reloadDeadline != null) _reloadDocument = (core, navigation);
    }

    internal void NotifyDashboardMounted(object core, ulong navigation)
    {
        if (_reloadDocument is not { } expected || expected.Navigation != navigation ||
            !ReferenceEquals(expected.Core, core) || !ReferenceEquals(core, _surface.CurrentDashboard)) return;
        CancelReloadDeadline();
        if (!_visible || !_surface.OwnerVisible || _hardOpen != null) return;
        // A new document can finish a reload that replaced a warm probe before it was shown.
        _surface.SetWebViewVisible(true);
    }

    private void CancelReloadDeadline()
    {
        _reloadDocument = null;
        CancelDeadline(ref _reloadDeadline);
    }

    internal void ArmManualReloadDeadline(CancellationToken epoch)
    {
        if (!_lifecycle.IsCurrent(epoch)) return;
        CancelReloadDeadline(); // The user explicitly requested a new attempt.
        ArmReloadDeadline(epoch);
    }

    private void ArmReloadDeadline(CancellationToken epoch)
    {
        if (_reloadDeadline != null || _hardOpen != null || IsParked) return;
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(epoch);
        _reloadDeadline = deadline;
        _ = WatchAsync();

        async Task WatchAsync()
        {
            using (deadline)
            {
                try
                {
                    await _deadlineDelay(ReloadMountWait, deadline.Token).WaitAsync(deadline.Token);
                    if (!ReferenceEquals(_reloadDeadline, deadline) || !_lifecycle.IsCurrent(epoch)) return;
                    Logger.Warn("Reloaded dashboard did not mount before its deadline.");
                    FailRendererRecovery(epoch);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
                finally { if (ReferenceEquals(_reloadDeadline, deadline)) _reloadDeadline = null; }
            }
        }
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
            if (_reloadDeadline != null) FailRendererRecovery(epoch, ex);
            else if (_visible || _hardOpen != null) _surface.ShowLoadError(ex);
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

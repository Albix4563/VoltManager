namespace VoltManager.Services;

internal interface IDashboardSurface
{
    bool DashboardReady { get; }
    bool OwnerVisible { get; }
    void HideWindow();
    void ReleaseDashboard();
    void ShowAndActivateWindow();
    Task EnsureWebViewAsync(CancellationToken cancellationToken);
    void SetWebViewVisible(bool visible);
    Task<bool> SuspendAsync(CancellationToken cancellationToken);
    void Resume();
    void NavigateApp();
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

/// <summary>Owned by the WPF dispatcher. A hard tray boundary ends the entire controller
/// generation; ordinary window occlusion only suspends the current document.</summary>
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
    private long _visibilityRevision;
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

    internal long VisibilityRevision => _visibilityRevision;

    internal bool CanPresent(CancellationToken epoch) => _visible && _lifecycle.IsCurrent(epoch);

    public void HideToTray()
    {
        if (!_started) return;
        EndDashboardGeneration(); // Hide() can synchronously re-enter through WPF visibility events.
        _surface.HideWindow();
    }

    private void EndDashboardGeneration()
    {
        _hardOpen = null;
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

    public Task ShowFromTrayAsync(bool activateWindow = true) => StartShowAsync(activateWindow);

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
        if (_showTask is { IsCompleted: false } existing)
        {
            if (activateWindow && !_activatedForShow) PresentShell();
            return existing;
        }

        // Publish the flight BEFORE Show(), Ensure or a suspend callback can reenter.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _showTask = completion.Task;
        _activatedForShow = false;
        long revision = _visibilityRevision;
        var request = _hardOpen;
#if VOLTMANAGER_VALIDATION_HOOKS
        ValidationRestoreRequest?.Invoke(request != null);
#endif
        try
        {
            installRequest?.Invoke(epoch); // Both deadlines, route and request identity precede even a reentrant Show().
            if (CanRestore(epoch, revision, request) && activateWindow && !_activatedForShow) PresentShell();
            if (CanRestore(epoch, revision, request) && request != null && !_surface.OwnerVisible)
                SetVisible(false); // A synchronous minimize/cover during Show must win.
            _ = RestoreVisibleAsync(completion, epoch, revision, request);
        }
        catch (Exception ex) { completion.TrySetException(ex); }
        return completion.Task;
    }

    private bool CanRestore(CancellationToken epoch, long revision, Func<bool>? request)
        => CanPresent(epoch) && revision == _visibilityRevision &&
           (request == null || ReferenceEquals(request, _hardOpen) && request());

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
        if (_showingShell || !TryGetActiveEpoch(out var epoch) || _visible == visible) return;
        if (visible) { _ = ShowFromTrayAsync(activateWindow: false); return; }

        _visible = false;
        ++_visibilityRevision;
        _showTask = null;
        _surface.SetWebViewVisible(false);
        if (_suspendTask is { IsCompleted: false }) return;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _suspendTask = completion.Task;
        _ = SuspendHiddenAsync(completion, epoch);
    }

    private async Task SuspendHiddenAsync(TaskCompletionSource completion, CancellationToken epoch)
    {
        try
        {
            await _surface.SuspendAsync(epoch).WaitAsync(epoch);
        }
        catch (Exception) when (epoch.IsCancellationRequested) { }
        catch (Exception ex) { Logger.Warn("WebView TrySuspend failed: " + ex.Message); }
        finally { completion.TrySetResult(); }
    }

    private async Task RestoreVisibleAsync(TaskCompletionSource completion, CancellationToken epoch, long revision, Func<bool>? request)
    {
        bool Current() => CanRestore(epoch, revision, request);
        try
        {
            if (!Current()) return; // A close/failure/minimize during Show already revoked this flight.
            await (_suspendTask ?? Task.CompletedTask).WaitAsync(epoch);
            if (!Current()) return;
            Task? recoveryAtStart = _recoveryTask;
            if (recoveryAtStart is { IsCompleted: false })
                await recoveryAtStart.WaitAsync(epoch);
            else
            {
                await _surface.EnsureWebViewAsync(epoch).WaitAsync(epoch);
                if (!Current()) return;
                // The controller can exit while its Ensure/cache barrier is pending.
                // Do not resume a half-wired replacement or let the old open publish.
                if (_recoveryTask is { } replacement && !ReferenceEquals(replacement, recoveryAtStart))
                    await replacement.WaitAsync(epoch);
            }
            if (!Current() || !_surface.DashboardReady) return;
            _surface.Resume();
            if (!Current()) return;
            _surface.SetWebViewVisible(true);
            // WireWebViewCore already navigated the fresh controller. Only the matching
            // route acknowledgement publishes this open's initial snapshot.
            if (!Current() || request != null) return;
            _surface.NavigateApp();
            if (Current()) _surface.PublishFreshState();
        }
        catch (Exception) when (!Current()) { }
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

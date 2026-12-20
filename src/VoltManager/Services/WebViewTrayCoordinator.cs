namespace VoltManager.Services;

internal interface IDashboardSurface
{
    bool DashboardReady { get; }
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
    private bool _started, _staging, _visible, _showingShell, _activatedForShow, _disposed;
    private long _visibilityRevision;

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
        _staging = _visible = false;
        ++_visibilityRevision;
        bool hadControllerGeneration = _lifecycle.Stop();
        _recoveryTask = _showTask = _suspendTask = null;
        _activatedForShow = false;
        _surface.SetWebViewVisible(false);
        if (hadControllerGeneration) _surface.ReleaseDashboard();
    }

    // A genuine tray open owns a controller generation but is not physically visible.
    // The WPF surface starts initialization only after it has installed its request/deadlines.
    internal bool TryStartHiddenOpen(out CancellationToken epoch)
    {
        epoch = default;
        if (!_started || _lifecycle.IsStarted) return false;
        _rendererBudget = new();
        _rendererBudgetExhausted = false;
        _staging = true;
        epoch = _lifecycle.Start();
        return true;
    }

    internal void PresentWaitingShell(CancellationToken epoch)
    {
        if (_staging && _lifecycle.IsCurrent(epoch)) PresentShell();
    }

    internal void AbortHiddenOpen(CancellationToken epoch)
    {
        if (_lifecycle.IsCurrent(epoch)) EndDashboardGeneration();
    }

    internal bool CommitHiddenOpen(CancellationToken epoch, bool showShell, bool surfaceVisible, Func<bool>? stillReady = null)
    {
        if (!_staging || !_lifecycle.IsCurrent(epoch) || stillReady?.Invoke() == false) return false;
        if (surfaceVisible)
        {
            // A new hard-open controller was never suspended. Do not call browser Resume or
            // replay its memory policy. Prepare its child before showing the actual window.
            _surface.SetWebViewVisible(true);
            if (!_staging || !_lifecycle.IsCurrent(epoch)) return false;
            if (stillReady?.Invoke() == false) { _surface.SetWebViewVisible(false); return false; }
        }
        _staging = false;
        _visible = true;
        if (!surfaceVisible) SetVisible(false); // The user minimized/covered the fallback; don't steal it back.
        else
        {
            if (showShell) PresentShell();
            if (CanPresent(epoch)) _surface.PublishFreshState(newDocument: true);
        }
        return _lifecycle.IsCurrent(epoch);
    }

    public Task ShowFromTrayAsync(bool activateWindow = true)
    {
        if (!_started || _staging) return Task.CompletedTask;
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
        try
        {
            if (activateWindow) PresentShell(); // Native window now, never after Chromium startup.
            _ = RestoreVisibleAsync(completion, epoch, revision);
        }
        catch (Exception ex) { completion.TrySetException(ex); }
        return completion.Task;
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
        if (_staging || _showingShell || !TryGetActiveEpoch(out var epoch) || _visible == visible) return;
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

    private async Task RestoreVisibleAsync(TaskCompletionSource completion, CancellationToken epoch, long revision)
    {
        bool Current() => CanPresent(epoch) && revision == _visibilityRevision;
        try
        {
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
            _surface.SetWebViewVisible(true);
            _surface.NavigateApp();
            _surface.PublishFreshState();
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
            if (_visible || _staging) _surface.ShowLoadError();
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

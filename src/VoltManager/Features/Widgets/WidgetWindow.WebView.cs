using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Drawing = System.Drawing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Bridge;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Services;

namespace VoltManager;

public partial class WidgetWindow
{
    private Task<CoreWebView2Environment> _envTask;
    private HostBridge? _bridge;
    private readonly WebViewFailureBudget _failureBudget = new();
    private readonly CancellationTokenSource _webViewLifetime = new();
    private readonly WebViewLifecycleBinding<CoreWebView2> _webViewLifecycleBinding;
    private Task? _browserRecoveryTask;
    private bool _hostEventsWired;
    private bool _initializing;
    private readonly WebViewNavigationReadiness<CoreWebView2> _navigationReady = new();
    private static readonly string DocumentVersion = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    private async Task InitWebViewAsync()
    {
        if (_closed || _initializing) return;
        _initializing = true;
        WebView2 control = WebView;
        try
        {
            await InitializeWebViewControlAsync(control, _envTask, _webViewLifetime.Token);
        }
        catch (Exception ex)
        {
            if (!_closed && ReferenceEquals(WebView, control))
            {
                Logger.Error("Widget WebView2 initialization failed", ex);
                Close();
            }
        }
    }

    private async Task InitializeWebViewControlAsync(
        WebView2 webView,
        Task<CoreWebView2Environment> environmentTask,
        CancellationToken cancellationToken)
    {
        SetWebViewBackgroundForAppearance();
        CoreWebView2Environment environment = await environmentTask.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_closed || !ReferenceEquals(WebView, webView)) return;
        await WebViewDiskCacheMaintenance.InitializeDefaultControllerAsync(webView, environment);
        cancellationToken.ThrowIfCancellationRequested();
        if (_closed || !ReferenceEquals(WebView, webView)) return;

        var core = webView.CoreWebView2
            ?? throw new InvalidOperationException("Widget CoreWebView2 not ready.");
        WebViewHostSetup.Configure(core);
        webView.AllowExternalDrop = true;
        // Widgets are tiny surfaces — keep the renderer on a low memory target.
        try { core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low; } catch { /* best-effort: older WebView runtimes may not support this hint. */ }

        _bridge?.Dispose();
        _bridge = _context.CreateBridge(webView, false, _type);
        _bridge.Attach();
        _bridge.SetSurfaceVisible(HasVisibleResourceSurface);
        _bridge.WidgetDragRequested += BeginNativeDrag;
        _bridge.WidgetResizeRequested += BeginNativeResize;
        _bridge.WidgetTopmostRequested += SetTopmostFromWidget;
        _bridge.WidgetCloseRequested += () => _manager.SetEnabled(_type, false);
        _bridge.FreshStateRequested += PublishWidgetFreshState;

        if (!_hostEventsWired)
        {
            if (_type == "usage") _context.Monitor.MetricsUpdated += OnMetricsUpdated;
            if (_type is "power" or "plans") _context.PowerRequests.ActivePlanChanged += OnActivePlanChanged;
            if (_type == "power") _context.PowerRequests.CpuAutomationStateChanged += OnCpuAutomationStateChanged;
            if (_type is "plans" or "actions") _context.Awake.StateChanged += OnKeepAwakeStateChanged;
            _hostEventsWired = true;
        }

        _webViewLifecycleBinding.Attach(core);
        if (!_webViewLifecycleBinding.IsCurrent(core) ||
            !await _navigationReady.WaitAsync(core, () => _context.PrepareWebViewCacheAsync(webView))) return;
        cancellationToken.ThrowIfCancellationRequested();
        if (!_closed && ReferenceEquals(WebView, webView))
            NavigateWidgetIfReady(core); // WidgetUrl reads the latest size/orientation, not a queued placement.
    }

    private void NavigateWidgetIfReady(CoreWebView2? core)
    {
        if (core != null && !_closed && _webViewLifecycleBinding.IsCurrent(core) && _navigationReady.CanNavigate(core))
            core.Navigate(WidgetUrl());
    }

    private void AttachWidgetCore(CoreWebView2 core)
    {
        core.ProcessFailed += OnWidgetProcessFailed;
        core.NavigationStarting += OnWidgetNavigationStarting;
        core.NewWindowRequested += OnWidgetNewWindowRequested;
        core.NavigationCompleted += OnWidgetNavigationCompleted;
    }

    private void DetachWidgetCore(CoreWebView2 core)
    {
        try { core.ProcessFailed -= OnWidgetProcessFailed; } catch { /* best-effort: WebView cleanup may race with disposal. */ }
        try { core.NavigationStarting -= OnWidgetNavigationStarting; } catch { /* best-effort: WebView cleanup may race with disposal. */ }
        try { core.NewWindowRequested -= OnWidgetNewWindowRequested; } catch { /* best-effort: WebView cleanup may race with disposal. */ }
        try { core.NavigationCompleted -= OnWidgetNavigationCompleted; } catch { /* best-effort: WebView cleanup may race with disposal. */ }
    }

    private void OnWidgetNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!args.IsSuccess || !_webViewLifecycleBinding.IsCurrent(sender)) return;
        _metricsPublisher.ResetCadence();
        PublishWidgetFreshState();
        // Navigation resumes WebView2 even when coverage was detected before initialization.
        if (!HasVisibleResourceSurface) _ = TrySuspendWebViewAsync();
    }

    private void PublishWidgetFreshState()
    {
        OnMetricsUpdated(_context.Monitor.Latest);
        if (_type is "power" or "plans") OnActivePlanChanged(_context.PowerRequests.ActivePlan);
        if (_type == "power") OnCpuAutomationStateChanged(_context.PowerRequests.CpuAutomationState);
        if (_type is "plans" or "actions") OnKeepAwakeStateChanged(_context.Awake.GetState());
        // Initialize this document only: broadcasting on every widget load was O(n²).
        _bridge?.PushEvent(BridgeEventNames.ThemeChanged, _context.Theme.GetWebTheme());
        _bridge?.PushEvent(BridgeEventNames.LanguageChanged, new { language = _context.Loc.CurrentLanguage, locale = _context.Loc.CurrentCulture.Name });
        _bridge?.PushEvent(BridgeEventNames.FontChanged, new { font = _context.Settings.ReadSnapshot.Font });
        PushAppearanceEvent();
        PushResourceProfile(_context.ResourcePressureState());
    }

    /// <summary>
    /// Widgets share one renderer with the dashboard (--process-per-site), so a renderer
    /// death would leave every widget blank instead of just one. Re-navigate to self-heal,
    /// capped so a renderer that keeps dying cannot spin forever.
    /// </summary>
    private void OnWidgetProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (_closed || sender is not CoreWebView2 core || !_webViewLifecycleBinding.IsCurrent(sender)) return;
        Logger.Warn($"Widget '{_type}' WebView2 process failed: {e.ProcessFailedKind} (reason: {e.Reason})");
        WebViewProcessFailureAction action = WebViewProcessFailureClassifier.Classify(e.ProcessFailedKind, e.Reason);
        switch (action)
        {
            case WebViewProcessFailureAction.RecoverBrowser:
                StartWidgetBrowserRecovery();
                break;
            case WebViewProcessFailureAction.ReloadRenderer:
                ReloadWidgetAfterRendererFailure(core, requireUnresponsiveBudget: false);
                break;
            case WebViewProcessFailureAction.ReloadRendererOnce:
                ReloadWidgetAfterRendererFailure(core, requireUnresponsiveBudget: true);
                break;
            case WebViewProcessFailureAction.LogOnly:
                break;
        }
    }

    private void ReloadWidgetAfterRendererFailure(CoreWebView2 failedCore, bool requireUnresponsiveBudget)
    {
        // If the initial navigation is still waiting, it will load the latest document itself.
        if (!_navigationReady.CanNavigate(failedCore)) return;
        if (requireUnresponsiveBudget && !_failureBudget.TryTakeUnresponsiveReload())
            return;
        if (!_failureBudget.TryTakeRendererReload())
        {
            Logger.Error($"Widget '{_type}' renderer kept failing; giving up auto-reload.");
            return;
        }
        _ = Dispatcher.InvokeAsync(() =>
        {
            try { NavigateWidgetIfReady(failedCore); }
            catch (Exception ex) { Logger.Warn("Widget reload after process failure failed: " + ex.Message); }
        });
    }

    private void StartWidgetBrowserRecovery()
    {
        if (_closed) return;
        _navigationReady.Reset();
        _webViewLifecycleBinding.Detach();
        if (_browserRecoveryTask is { IsCompleted: false }) return;
        _browserRecoveryTask = RecoverWidgetBrowserAsync(_webViewLifetime.Token);
    }

    private async Task RecoverWidgetBrowserAsync(CancellationToken cancellationToken)
    {
        TimeSpan[] delays = [TimeSpan.Zero, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1)];
        Exception? lastFailure = null;
        for (int attempt = 0; attempt < delays.Length; attempt++)
        {
            try
            {
                if (delays[attempt] > TimeSpan.Zero)
                    await Task.Delay(delays[attempt], cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!Dispatcher.CheckAccess())
                {
                    await Dispatcher.InvokeAsync(() => ReplaceWidgetWebViewAsync(cancellationToken)).Task.Unwrap();
                }
                else
                {
                    await ReplaceWidgetWebViewAsync(cancellationToken);
                }
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                lastFailure = ex;
                if (attempt + 1 < delays.Length)
                    Logger.Warn($"Widget '{_type}' browser recovery attempt {attempt + 1} failed: {ex.Message}");
            }
        }

        if (lastFailure != null)
            Logger.Error($"Widget '{_type}' browser recovery retry limit reached.", lastFailure);
    }

    private async Task ReplaceWidgetWebViewAsync(CancellationToken cancellationToken)
    {
        if (_closed) return;
        App app = Application.Current as App
            ?? throw new InvalidOperationException("VoltManager application is unavailable.");
        // _envTask keeps the crashed environment until recovery succeeds: retries reuse the
        // shared replacement instead of creating one environment per attempt.
        Task<CoreWebView2Environment> replacementEnvironment = app.RecoverWebViewEnvironment(_envTask);
        await replacementEnvironment.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        WebView2 previous = WebView;
        _bridge?.Dispose();
        _bridge = null;
        RootGrid.Children.Remove(previous);
        try { previous.Dispose(); }
        catch (Exception ex) { Logger.Warn($"Widget '{_type}' old WebView disposal failed: {ex.Message}"); }

        var replacement = new WebView2
        {
            Visibility = HasVisibleResourceSurface ? Visibility.Visible : Visibility.Hidden,
        };
        RootGrid.Children.Add(replacement);
        WebView = replacement;
        try
        {
            await InitializeWebViewControlAsync(replacement, replacementEnvironment, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_closed || !ReferenceEquals(WebView, replacement)) return;
            if (_webViewLifecycleBinding.Current == null)
                throw new InvalidOperationException("Replacement widget browser exited before navigation.");
            _envTask = replacementEnvironment;
        }
        catch
        {
            if (ReferenceEquals(WebView, replacement))
            {
                _navigationReady.Reset();
                _webViewLifecycleBinding.Detach();
            }
            throw;
        }
    }

    private void OnWidgetNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (WebViewNavigationPolicy.IsAllowedTopLevelUri(e.Uri)) return;
        e.Cancel = true;
        if (WebViewNavigationPolicy.IsExternalHttpUri(e.Uri))
            WebViewNavigationPolicy.OpenExternal(e.Uri);
    }

    private void OnWidgetNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Never let a popup replace the widget document; only external links leave the app.
        e.Handled = true;
        if (WebViewNavigationPolicy.IsExternalHttpUri(e.Uri))
            WebViewNavigationPolicy.OpenExternal(e.Uri);
    }

    public void PushEvent(string name, object data) => _bridge?.PushEvent(name, data);

    private string WidgetUrl() =>
        "https://app.local/widgets.html?w=" + Uri.EscapeDataString(_type) +
        "&s=" + Uri.EscapeDataString(_size) +
        "&o=" + Uri.EscapeDataString(_orientation) +
        "&v=" + DocumentVersion;
}

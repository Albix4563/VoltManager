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

public partial class WidgetWindow : Window
{
    private readonly WidgetRuntimeContext _context;
    private readonly WidgetManager _manager;
    private readonly string _type;
    private string _size;
    private string _orientation;
    private volatile bool _closed;
    private volatile bool _visible;
    private bool _fullscreenCovered;
    private IntPtr _coverageHwnd;
    private int _suspendRunning;
    private int _suspendGeneration;
    private readonly UiMetricsPublisher _metricsPublisher = new();

    internal WidgetWindow(WidgetRuntimeContext context, WidgetManager manager, WidgetItem item,
        Task<CoreWebView2Environment> envTask, Size size, WidgetPlacement placement)
    {
        _context = context;
        _manager = manager;
        _envTask = envTask;
        _type = item.Type;
        _size = WidgetSettings.NormalizeSize(item.Type, item.Size);
        _orientation = WidgetSettings.IsLauncherType(item.Type)
            ? WidgetSettings.NormalizeOrientation(item.Orientation)
            : "horizontal";

        _webViewLifecycleBinding = new(AttachWidgetCore, DetachWidgetCore);
        InitializeComponent();

        Width = size.Width;
        Height = size.Height;
        // Temporary DIP position; ApplyPlacement will set physical coords once HWND exists.
        Left = placement.FinalBounds.X;
        Top = placement.FinalBounds.Y;
        Topmost = item.Pinned;
        ConfigureResizeBounds(placement.EffectiveDisplay);

        Loaded += async (_, _) => await InitWebViewAsync();
        IsVisibleChanged += (_, _) =>
        {
            _visible = IsVisible;
            if (_visible) ApplyNativeAppearanceSafe();
            ApplyEffectiveWebViewVisibility();
            if (HasVisibleResourceSurface) _metricsPublisher.ResetCadence();
            _context.RefreshSamplingDemand(false);
        };
        SourceInitialized += (_, _) =>
        {
            ApplyToolWindowStyle();
            HookWndProc();
            ApplyPlacement(placement, item.Size, item.Orientation);
            ApplyRoundedRegion();
            ApplyNativeAppearanceSafe();
            _coverageHwnd = new WindowInteropHelper(this).Handle;
            _context.FullscreenCoverage.RegisterSurface(_coverageHwnd);
        };
        // Keep the rounded clip in sync while the user drags the resize grip.
        SizeChanged += (_, _) =>
        {
            if (_nativeResizeInProgress) ApplyRoundedRegion();
        };
        DpiChanged += (_, _) =>
        {
            ApplyRoundedRegion();
            _manager.RequestRelayout();
        };
        _context.FullscreenCoverage.CoverageChanged += OnFullscreenCoverageChanged;
    }

    internal bool HasVisibleResourceSurface => _visible && !_fullscreenCovered && !_closed;

    private void OnMetricsUpdated(MetricsSnapshot metrics)
    {
        if (_closed || !HasVisibleResourceSurface || _type != "usage") return;
        var plan = WebViewResourceController.Resolve(
            _context.ResourcePressureState().Profile,
            visible: true,
            active: false);
        if (_metricsPublisher.TryTake(metrics, plan, DateTime.UtcNow, out var latest) && latest != null)
            _bridge?.PushEvent(BridgeEventNames.Metrics, MetricsPayload(_type, latest)!);
    }

    internal static object? MetricsPayload(string type, MetricsSnapshot metrics) => type switch
    {
        "usage" => new { cpu = metrics.Cpu, gpu = metrics.Gpu, gpuAvailable = metrics.GpuAvailable,
            ramPct = metrics.RamPct, disk = metrics.Disk },
        _ => null,
    };

    internal void PushResourceProfile(ResourcePressureState state)
    {
        if (_closed) return;
        _metricsPublisher.ResetCadence();
        string nextMaterial = ResolveEffectiveAppearanceMaterial(_requestedAppearance.Material, state.Profile);
        if (!string.Equals(_appearance.Material, nextMaterial, StringComparison.OrdinalIgnoreCase))
        {
            void ReapplyAppearance()
            {
                if (_closed) return;
                _requestedAppearanceHwnd = IntPtr.Zero;
                _appearance = EffectiveAppearance(_requestedAppearance, state.Profile);
                SetPresentationBackgrounds();
                ApplyNativeAppearanceSafe(pushFallbackToWeb: false);
                PushAppearanceEvent();
            }

            if (Dispatcher.CheckAccess())
                ReapplyAppearance();
            else
                _ = Dispatcher.InvokeAsync(ReapplyAppearance);
        }
        var plan = WebViewResourceController.Resolve(state.Profile, HasVisibleResourceSurface, active: false);
        _bridge?.PushEvent(BridgeEventNames.ResourceProfileChanged, new
        {
            profile = state.Profile.ToString().ToLowerInvariant(),
            reason = state.Reason,
            protectedWorkloadActive = state.ProtectedWorkloadActive,
            reducedEffects = plan.ReducedEffects,
            metricsIntervalMs = plan.PublishMetrics ? (int)plan.MetricsInterval.TotalMilliseconds : 0,
        });
    }

    private void OnFullscreenCoverageChanged(IntPtr hwnd, bool covered)
    {
        if (hwnd != _coverageHwnd || _closed) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_closed || hwnd != _coverageHwnd) return;
            _fullscreenCovered = covered;
            ApplyEffectiveWebViewVisibility();
            _context.RefreshSamplingDemand(!covered);
        });
    }

    private void ApplyEffectiveWebViewVisibility()
    {
        if (_closed) return;
        bool active = HasVisibleResourceSurface;
        _bridge?.SetSurfaceVisible(active);
        WebView.Visibility = active ? Visibility.Visible : Visibility.Hidden;
        if (!active)
        {
            _ = TrySuspendWebViewAsync();
            return;
        }
        ResumeWebView();
    }

    private async Task TrySuspendWebViewAsync()
    {
        if (Interlocked.Exchange(ref _suspendRunning, 1) != 0) return;
        int generation = Interlocked.Increment(ref _suspendGeneration);
        try
        {
            CoreWebView2? core = WebView.CoreWebView2;
            if (core == null || HasVisibleResourceSurface) return;
            WebView.Visibility = Visibility.Hidden;
            bool suspended = await core.TrySuspendAsync();
            if (!suspended && !HasVisibleResourceSurface)
                Logger.Info($"WebView2 declined suspension for widget '{_type}'.");
            if (HasVisibleResourceSurface && generation != Volatile.Read(ref _suspendGeneration))
                core.Resume();
        }
        catch (Exception ex) { Logger.Warn($"Widget '{_type}' suspend failed: " + ex.Message); }
        finally { Interlocked.Exchange(ref _suspendRunning, 0); }
    }

    private void ResumeWebView()
    {
        if (!HasVisibleResourceSurface) return;
        Interlocked.Increment(ref _suspendGeneration);
        try
        {
            WebView.Visibility = Visibility.Visible;
            WebView.CoreWebView2?.Resume();
            _metricsPublisher.ResetCadence();
            OnMetricsUpdated(_context.Monitor.Latest);
            PushResourceProfile(_context.ResourcePressureState());
            if (_type is "power" or "plans") OnActivePlanChanged(_context.PowerRequests.ActivePlan);
            if (_type == "power") OnCpuAutomationStateChanged(_context.PowerRequests.CpuAutomationState);
            if (_type is "plans" or "actions") OnKeepAwakeStateChanged(_context.Awake.GetState());
        }
        catch (Exception ex) { Logger.Warn($"Widget '{_type}' resume failed: " + ex.Message); }
    }

    private void OnCpuAutomationStateChanged(CpuAutomationState state)
    {
        if (HasVisibleResourceSurface) _bridge?.PushEvent(BridgeEventNames.CpuAutomationStateChanged, state);
    }

    private void OnActivePlanChanged(PowerPlan? plan)
        => _bridge?.PushEvent(BridgeEventNames.ActivePlanChanged, new { plan = plan?.PlanId, guid = plan?.Guid, name = plan?.Name });

    private void OnKeepAwakeStateChanged(KeepAwakeState state)
        => _bridge?.PushEvent(BridgeEventNames.KeepAwakeChanged, state);

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _navigationReady.Reset();
        _webViewLifecycleBinding.Dispose();
        _visible = false;
        _webViewLifetime.Cancel();
        try { _context.FullscreenCoverage.CoverageChanged -= OnFullscreenCoverageChanged; } catch { /* best-effort: widget event cleanup must not block disposal. */ }
        try { _context.FullscreenCoverage.UnregisterSurface(_coverageHwnd); } catch { /* best-effort: widget surface cleanup must not block disposal. */ }
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _context.Monitor.MetricsUpdated -= OnMetricsUpdated;
        _context.PowerRequests.ActivePlanChanged -= OnActivePlanChanged;
        _context.PowerRequests.CpuAutomationStateChanged -= OnCpuAutomationStateChanged;
        _context.Awake.StateChanged -= OnKeepAwakeStateChanged;
        _bridge?.Dispose();
        _bridge = null;
        try { WebView.Dispose(); }
        catch (Exception ex) { Logger.Warn("Widget WebView disposal failed: " + ex.Message); }
        _webViewLifetime.Dispose();
        base.OnClosed(e);
    }
}

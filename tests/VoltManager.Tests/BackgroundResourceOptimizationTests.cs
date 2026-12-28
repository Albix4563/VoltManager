using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Features.Gaming;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.SystemTools;
using VoltManager.Features.Widgets;
using VoltManager.Localization;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Tests;

public sealed class BackgroundResourceOptimizationTests
{
    [Theory]
    [InlineData("metrics", true, true)]
    [InlineData("metrics", false, false)]
    [InlineData("", true, false)]
    [InlineData("   ", true, false)]
    [InlineData(null, true, false)]
    [InlineData(null, false, false)]
    public void HostBridge_ShouldDispatchEvent_RequiresVisibleSurfaceAndNonBlankEventName(
        string? eventName,
        bool surfaceVisible,
        bool expected)
    {
        Assert.Equal(expected, HostBridge.ShouldDispatchEvent(eventName!, surfaceVisible));
    }

    [Fact]
    public void HostBridge_SetSurfaceVisible_TogglesStateAndShortCircuitsHiddenEvents()
    {
        using var bridge = CreateBridgeWithoutWebView(out var publisher);
        Assert.True(bridge.IsSurfaceVisible);

        bridge.SetSurfaceVisible(false);
        Assert.False(bridge.IsSurfaceVisible);
        bridge.SetSurfaceVisible(true);
        Assert.True(bridge.IsSurfaceVisible);

        bridge.SetSurfaceVisible(false);
        Assert.False(bridge.IsSurfaceVisible);

        // With surface hidden, PushEvent and PostEvent must return before formatting or touching _webView.
        MethodInfo postEvent = typeof(DashboardStatePublisher).GetMethod("PostEvent", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Exception? metricsPushError = Record.Exception(() => bridge.PushEvent(BridgeEventNames.Metrics, new { cpu = 1 }));
        Exception? themePushError = Record.Exception(() => bridge.PushEvent(BridgeEventNames.ThemeChanged, new { theme = "dark" }));
        Exception? directPostError = Record.Exception(() => postEvent.Invoke(publisher, [BridgeEventNames.Metrics, new { cpu = 1 }]));
        Assert.Null(metricsPushError);
        Assert.Null(themePushError);
        Assert.Null(directPostError);

        bridge.Dispose();
        Assert.False(bridge.IsSurfaceVisible);
    }

    [Fact]
    public void WidgetWindow_NativeAppearance_TransitionsBetweenAcrylicAndSolidUnderPressure()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var settings = TestSettings.Create();
                var theme = new ThemeService();
                var loc = new VoltManager.Localization.LocalizationService();
                loc.Initialize(settings.Current);
                using var coverage = new ProtectedFullscreenCoverageService(() => new HashSet<int>());
                var currentPressure = new ResourcePressureState();

                var context = new WidgetRuntimeContext(
                    Hardware: null!,
                    Power: null!,
                    Settings: settings,
                    Updates: null!,
                    AutoStart: null!,
                    Monitor: (MonitorService)RuntimeHelpers.GetUninitializedObject(typeof(MonitorService)),
                    Theme: theme,
                    Loc: loc,
                    Awake: (PowerAwakeService)RuntimeHelpers.GetUninitializedObject(typeof(PowerAwakeService)),
                    FullscreenCoverage: coverage,
                    PowerRequests: (PowerRequestCoordinator)RuntimeHelpers.GetUninitializedObject(typeof(PowerRequestCoordinator)),
                    ResourcePressureState: () => currentPressure,
                    RefreshSamplingDemand: _ => { },
                    PrepareWebViewCacheAsync: _ => throw new InvalidOperationException("No WebView initialization in this test"),
                    CreateBridge: (_, _, _) => throw new InvalidOperationException("No WebView bridge in unit test"));

                using var manager = new WidgetManager(
                    settings,
                    theme,
                    loc,
                    environmentFactory: () => new TaskCompletionSource<Microsoft.Web.WebView2.Core.CoreWebView2Environment>().Task,
                    refreshSamplingDemand: _ => { },
                    windowFactory: (_, _, _, _, _) => throw new InvalidOperationException());

                var item = new WidgetItem { Type = "power", Size = "medium", Enabled = true };
                var display = new DisplayInfo("test", 1, @"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1040), 1.0, 1.0, true);
                var rect = new PixelRect(40, 40, 260, 160);
                var placement = new WidgetPlacement(
                    "power",
                    display,
                    display,
                    "top-left",
                    "top-left",
                    rect,
                    rect,
                    0,
                    0,
                    UsesFallbackDisplay: false);
                var envTcs = new TaskCompletionSource<Microsoft.Web.WebView2.Core.CoreWebView2Environment>();

                var window = new WidgetWindow(context, manager, item, envTcs.Task, new System.Windows.Size(260, 160), placement);
                try
                {
                    IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                    Assert.NotEqual(IntPtr.Zero, hwnd);

                    var appearanceField = typeof(WidgetWindow).GetField("_appearance", BindingFlags.NonPublic | BindingFlags.Instance)!;

                    window.ApplyAppearance(new WidgetAppearance { Material = "acrylic", Tint = "theme", Gradient = "vertical", Intensity = 60 });
                    var applied = (WidgetAppearance)appearanceField.GetValue(window)!;
                    Assert.Equal("acrylic", applied.Material);

                    currentPressure = new ResourcePressureState { Profile = ResourceProfile.Gaming, GameActive = true, Reason = "test-gaming" };
                    window.PushResourceProfile(currentPressure);
                    Assert.Equal("solid", ((WidgetAppearance)appearanceField.GetValue(window)!).Material);

                    currentPressure = new ResourcePressureState { Profile = ResourceProfile.Full, Reason = "normal" };
                    window.PushResourceProfile(currentPressure);
                    Assert.Equal("acrylic", ((WidgetAppearance)appearanceField.GetValue(window)!).Material);

                    window.ApplyAppearance(new WidgetAppearance { Material = "transparent", Tint = "theme", Gradient = "none", Intensity = 40 });
                    Assert.Equal("transparent", ((WidgetAppearance)appearanceField.GetValue(window)!).Material);

                    // Exercise native DWM/SetWindowCompositionAttribute transitions on a headless hidden HwndSource
                    MethodInfo tryApplyNative = typeof(WidgetWindow).GetMethod(
                        "TryApplyNativeAppearance",
                        BindingFlags.NonPublic | BindingFlags.Static)!;
                    using var headlessSource = new System.Windows.Interop.HwndSource(
                        new System.Windows.Interop.HwndSourceParameters("vm-widget-test")
                        {
                            Width = 100,
                            Height = 100,
                            WindowStyle = 0,
                        });
                    Assert.True((bool)tryApplyNative.Invoke(null, [headlessSource, "solid", ResourceProfile.Full])!);
                    Assert.True((bool)tryApplyNative.Invoke(null, [headlessSource, "transparent", ResourceProfile.Full])!);
                    Assert.True((bool)tryApplyNative.Invoke(null, [headlessSource, "acrylic", ResourceProfile.Full])!);
                    Assert.True((bool)tryApplyNative.Invoke(null, [headlessSource, "acrylic", ResourceProfile.Gaming])!);

                    // Exercise cross-thread PushResourceProfile dispatch path and hidden bridge sync
                    using var bridge = CreateBridgeWithoutWebView(out _);
                    bridge.SetSurfaceVisible(true);
                    typeof(WidgetWindow).GetField("_bridge", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .SetValue(window, bridge);
                    typeof(WidgetWindow).GetMethod("ApplyEffectiveWebViewVisibility", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(window, null);
                    Assert.False(bridge.IsSurfaceVisible);
                    typeof(WidgetWindow).GetField("_bridge", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .SetValue(window, null);

                    currentPressure = new ResourcePressureState { Profile = ResourceProfile.Critical, Reason = "test-critical" };
                    var worker = new Thread(() => window.PushResourceProfile(currentPressure));
                    worker.Start();
                    Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    Assert.Equal("solid", ((WidgetAppearance)appearanceField.GetValue(window)!).Material);
                }
                finally
                {
                    window.Close();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA WidgetWindow test timed out");
        Assert.Null(failure);
    }

    private static HostBridge CreateBridgeWithoutWebView(out DashboardStatePublisher publisher)
    {
        var bridge = (HostBridge)RuntimeHelpers.GetUninitializedObject(typeof(HostBridge));
        var lifetime = new BridgeLifetime();
        publisher = new DashboardStatePublisher(null!, null!, null!, null!, false, lifetime,
            () => lifetime.Token.IsCancellationRequested);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(HostBridge).GetField("_lifetime", flags)!.SetValue(bridge, lifetime);
        typeof(HostBridge).GetField("_publisher", flags)!.SetValue(bridge, publisher);
        return bridge;
    }

    [Fact]
    public void ProtectedFullscreenCoverageService_CaptureTopLevelWindows_EnumeratesSuccessfully()
    {
        MethodInfo capture = typeof(ProtectedFullscreenCoverageService).GetMethod(
            "CaptureTopLevelWindows",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        object? result = capture.Invoke(null, null);
        Assert.NotNull(result);
    }

    [Fact]
    public void PowerAwakeService_EnsureAndClearRequest_WorksAndThrowsAfterDispose()
    {
        var settings = TestSettings.Create();
        settings.Update(s => s.KeepAwake.AutoDisableOnBattery = false);
        var service = new PowerAwakeService(settings);
        try
        {
            var enabled = service.SetEnabled(true);
            Assert.True(enabled.Enabled);
            var disabled = service.SetEnabled(false);
            Assert.False(disabled.Enabled);
        }
        finally
        {
            service.Dispose();
        }

        MethodInfo throwIfDisposed = typeof(PowerAwakeService).GetMethod(
            "ThrowIfDisposed",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() => throwIfDisposed.Invoke(service, null));
        Assert.IsType<ObjectDisposedException>(ex.InnerException);
    }

    [Theory]
    [InlineData("acrylic", ResourceProfile.Full, "acrylic")]
    [InlineData("transparent", ResourceProfile.Full, "transparent")]
    [InlineData("solid", ResourceProfile.Full, "solid")]
    [InlineData("acrylic", ResourceProfile.Balanced, "acrylic")]
    [InlineData("transparent", ResourceProfile.Balanced, "transparent")]
    [InlineData("acrylic", ResourceProfile.Gaming, "solid")]
    [InlineData("transparent", ResourceProfile.Gaming, "solid")]
    [InlineData("solid", ResourceProfile.Gaming, "solid")]
    [InlineData("acrylic", ResourceProfile.Critical, "solid")]
    [InlineData("transparent", ResourceProfile.Critical, "solid")]
    [InlineData("unknown-material", ResourceProfile.Full, "solid")]
    public void WidgetWindow_ResolveEffectiveAppearanceMaterial_ForcesSolidDuringGamingAndCritical(
        string requestedMaterial,
        ResourceProfile profile,
        string expectedMaterial)
    {
        Assert.Equal(
            expectedMaterial,
            WidgetWindow.ResolveEffectiveAppearanceMaterial(requestedMaterial, profile));
    }

    [Fact]
    public void WidgetWindow_EffectiveAppearance_PreservesStylingWhileOverridingMaterialUnderPressure()
    {
        var requested = new WidgetAppearance
        {
            Material = "acrylic",
            Tint = "aurora",
            Gradient = "radial",
            Intensity = 75,
        };

        WidgetAppearance full = WidgetWindow.EffectiveAppearance(requested, ResourceProfile.Full);
        Assert.Equal("acrylic", full.Material);
        Assert.Equal("aurora", full.Tint);
        Assert.Equal("radial", full.Gradient);
        Assert.Equal(75, full.Intensity);

        WidgetAppearance gaming = WidgetWindow.EffectiveAppearance(requested, ResourceProfile.Gaming);
        Assert.Equal("solid", gaming.Material);
        Assert.Equal("aurora", gaming.Tint);
        Assert.Equal("radial", gaming.Gradient);
        Assert.Equal(75, gaming.Intensity);

        WidgetAppearance critical = WidgetWindow.EffectiveAppearance(requested, ResourceProfile.Critical);
        Assert.Equal("solid", critical.Material);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void MonitorService_ShouldSampleVram_RequiresVisualDetailsOrGpuProcessDetection(
        bool visualDetails,
        bool gpuProcessDetection,
        bool expected)
    {
        var demand = new MonitorSamplingDemand(visualDetails, gpuProcessDetection);
        Assert.Equal(expected, MonitorService.ShouldSampleVram(demand));
    }

    [Theory]
    [InlineData(true, true, 2)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 5)]
    [InlineData(false, false, 15)]
    public void MonitorService_ResolveGpuSampleInterval_AdaptsToDemand(
        bool visualDetails,
        bool gpuProcessDetection,
        int expectedSeconds)
    {
        var demand = new MonitorSamplingDemand(visualDetails, gpuProcessDetection);
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), MonitorService.ResolveGpuSampleInterval(demand));
    }

    [Theory]
    [InlineData("VoltManager.runtimeconfig.json", 7)]
    [InlineData("VoltManager.Supervisor.runtimeconfig.json", 8)]
    public void RuntimeConfig_SetsExpectedGcConserveMemoryLevel(string fileName, int expectedLevel)
    {
        string path = Path.Combine(AppContext.BaseDirectory, fileName);
        Assert.True(File.Exists(path), $"Expected runtimeconfig at {path}");

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        int actual = doc.RootElement
            .GetProperty("runtimeOptions")
            .GetProperty("configProperties")
            .GetProperty("System.GC.ConserveMemory")
            .GetInt32();
        Assert.Equal(expectedLevel, actual);
    }
}

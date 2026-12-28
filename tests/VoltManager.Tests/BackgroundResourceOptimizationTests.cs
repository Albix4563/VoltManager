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

    private static HostBridge CreateBridgeWithoutWebView(out DashboardStatePublisher publisher)
    {
        var bridge = (HostBridge)RuntimeHelpers.GetUninitializedObject(typeof(HostBridge));
        var lifetime = new BridgeLifetime();
        publisher = new DashboardStatePublisher(null!, null!, null!, null!, lifetime,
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

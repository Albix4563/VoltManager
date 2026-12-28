using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Features.Gaming;
using VoltManager.Host;
using VoltManager.WebView;
using Media = System.Windows.Media;

namespace VoltManager.Shell;

public partial class MainWindow
{
    private volatile bool _webViewVisible;
    private CoreWebView2MemoryUsageTargetLevel? _lastMemoryUsageTargetLevel;

    internal void ApplyWebViewMemoryUsageTarget(bool lowMemory)
    {
        if (_exiting) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(() => ApplyWebViewMemoryUsageTarget(lowMemory));
            return;
        }

        CoreWebView2MemoryUsageTargetLevel target = lowMemory
            ? CoreWebView2MemoryUsageTargetLevel.Low
            : CoreWebView2MemoryUsageTargetLevel.Normal;
        if (_lastMemoryUsageTargetLevel == target) return;

        try
        {
            CoreWebView2? core = _webViewLifecycleBinding.Current;
            if (core == null) return;
            core.MemoryUsageTargetLevel = target;
            _lastMemoryUsageTargetLevel = target;
        }
        catch (Exception ex) { Logger.Warn("Could not update WebView2 memory target level: " + ex.Message); }
    }

    private void UpdateWebViewVisibility()
    {
        bool visible = HasVisibleResourceSurface;
        if (_trayOpen is { } open && OwnsTrayOpen(open))
        {
            if (visible) ArmTrayDeadlines(open);
            else open.PauseDeadlines();
        }
        _webViewTray.SetVisible(visible);
    }

    private void OnMetricsUpdated(MetricsSnapshot metrics)
    {
        if (_webViewVisible)
            _bridge?.PushEvent(BridgeEventNames.Metrics, metrics);

        if (_gamingMode.ObserveCpu(metrics.Cpu, DateTime.UtcNow) != GamingModeReminderDecision.Prompt)
            return;

        if (Interlocked.Exchange(ref _gamingReminderPromptRunning, 1) == 1)
            return;

        _ = Dispatcher.InvokeAsync(() =>
        {
            try
            {
                _gamingMode.ShowReminder(metrics.Cpu);
            }
            finally
            {
                Interlocked.Exchange(ref _gamingReminderPromptRunning, 0);
            }
        });
    }
}

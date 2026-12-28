using System.Diagnostics;
using System.Runtime.InteropServices;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Host;

namespace VoltManager.Features.Monitoring;

public partial class MonitorService
{
    private readonly TimeSpan _processPollingInterval;
    private readonly ProcessMetricsSampler _processMetrics = new(
        () => ProcessSnapshotProvider.Get(ProcessSnapshotMaxAge), Environment.ProcessorCount);

    // Under memory pressure keep the last display-only process list. Game detection keeps
    // its independent process sampling.
    private const double ProcessScanRamCutoffPct = 92;

    // Snapshots older than this force a fresh capture. Kept just under the shortest
    // scanner cadence so the heavy-app and app-profile loops ride along on the same
    // capture instead of enumerating the system again.
    private static readonly TimeSpan ProcessSnapshotMaxAge = TimeSpan.FromMilliseconds(2500);

    // Display-only sampling belongs to its consumer, never to the safety timer.
    public List<ProcessInfo> GetTopProcesses(int count = 8, ResourcePressureState? resources = null)
    {
        var plan = WebViewResourceController.Resolve(resources?.Profile ?? ResourceProfile.Full,
            resources?.UiVisible ?? true);
        var interval = !plan.AllowProcessPolling || Latest.RamPct >= ProcessScanRamCutoffPct
            ? Timeout.InfiniteTimeSpan
            : plan.ProcessPollingInterval > _processPollingInterval
                ? plan.ProcessPollingInterval : _processPollingInterval;
        try
        {
            return _processMetrics.Read(count, interval, DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            Logger.Error("Process monitor update failed", ex);
            return _processMetrics.Read(count, Timeout.InfiniteTimeSpan, DateTime.UtcNow);
        }
    }
}

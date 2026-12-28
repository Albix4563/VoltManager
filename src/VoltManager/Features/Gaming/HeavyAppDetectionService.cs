using System.IO;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using VoltManager.Models;
using VoltManager.Features.Gaming.GameDetection;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Settings;
using VoltManager.Host;
using static VoltManager.Features.Gaming.GameDetection.GameSignatures;

namespace VoltManager.Features.Gaming;

public record DetectedHeavyApp
{
    [JsonPropertyName("processId")] public int ProcessId { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("path")] public string Path { get; init; } = "";
    [JsonPropertyName("reason")] public string Reason { get; init; } = "";
    /// <summary>"game" (confidence gate reached, sticky) or "heavyApp" (resource gate, never sticky).</summary>
    [JsonPropertyName("kind")] public string Kind { get; init; } = "heavyApp";
    [JsonPropertyName("workingSetMb")] public long WorkingSetMb { get; init; }
    [JsonPropertyName("startedAtUtc")] public DateTime? StartedAtUtc { get; init; }
    [JsonPropertyName("confidenceScore")] public int ConfidenceScore { get; init; }
    [JsonPropertyName("confidenceLevel")] public string ConfidenceLevel { get; init; } = "ignored";
    [JsonPropertyName("evidence")] public IReadOnlyList<GameDetectionEvidence> Evidence { get; init; } = Array.Empty<GameDetectionEvidence>();
}

public record ObservedHeavyProcess(int ProcessId, string Path, DateTime? StartedAtUtc, string Name = "", long WorkingSetMb = 0);
public readonly record struct ProtectedProcessIdentity(int ProcessId, DateTime? StartedAtUtc);

public record HeavyAppDetectionState
{
    [JsonPropertyName("enabled")] public bool Enabled { get; init; }
    [JsonPropertyName("active")] public bool Active { get; init; }
    [JsonPropertyName("planSwitchActive")] public bool PlanSwitchActive { get; init; }
    [JsonPropertyName("workloadActive")] public bool WorkloadActive { get; init; }
    [JsonPropertyName("protectedWorkloadActive")] public bool ProtectedWorkloadActive { get; init; }
    [JsonPropertyName("explicitPriorityActive")] public bool ExplicitPriorityActive { get; init; }
    /// <summary>At least one detection passed the game confidence gate this scan.</summary>
    [JsonPropertyName("gameActive")] public bool GameActive { get; init; }
    [JsonPropertyName("targetPlan")] public PlanId TargetPlan { get; init; } = PlanId.Performance;
    [JsonPropertyName("detectedCount")] public int DetectedCount { get; init; }
    [JsonPropertyName("activeProcesses")] public List<DetectedHeavyApp> ActiveProcesses { get; init; } = new();
    [JsonIgnore] public List<ProtectedProcessIdentity> ProtectedProcesses { get; init; } = new();
    [JsonPropertyName("lastScanUtc")] public DateTime LastScanUtc { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Detects games and heavy applications without keeping an application catalog.
/// Priority: Windows Graphics preferences, install/layout heuristics, then
/// resource fallback for large user workloads.
/// </summary>
public sealed partial class HeavyAppDetectionService : IDisposable
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(5);

    private readonly SettingsService _settings;
    private readonly HeavyAppEvidenceCollector _evidenceCollector;
    private readonly HeavyAppTracker _tracker = new();
    private readonly object _lock = new();
    private readonly PeriodicScanRunner _runner;
    private Timer? _timer;
    private HeavyAppDetectionState _current = new();

    public event Action<HeavyAppDetectionState>? ActivityChanged;

    /// <param name="gpu3DByProcess">Per-PID GPU 3D utilization source (MonitorService); optional
    /// so detection still runs — on path signals alone — where GPU counters are unavailable.</param>
    public HeavyAppDetectionService(
        SettingsService settings,
        Func<IReadOnlyDictionary<int, double>>? gpu3DByProcess = null)
    {
        _settings = settings;
        _evidenceCollector = new HeavyAppEvidenceCollector(
            gpu3DByProcess: gpu3DByProcess,
            gpuPreferenceReader: ReadWindowsHighPerformanceGpuPreferences,
            launcherAncestor: IsLauncherAncestor);
        _runner = new PeriodicScanRunner(ScanInterval, Scan, "Heavy-app scan failed");
    }

    public HeavyAppDetectionState Current
    {
        get { lock (_lock) return _current; }
    }

    public void Start() => _runner.Start(_lock, ref _timer, TimeSpan.Zero);

    /// <summary>Starts detection after <paramref name="delay"/> to avoid
    /// competing with other startup work for process handles and WMI.</summary>
    public void StartDelayed(TimeSpan delay) => _runner.Start(_lock, ref _timer, delay);

    public void Stop() => PeriodicScanRunner.Stop(_lock, ref _timer);

    public HeavyAppDetectionState Refresh()
    {
        _runner.RunOnce();
        return Current;
    }

    private void Scan()
    {
        var config = _settings.ReadSnapshot.HeavyAppDetection ?? new HeavyAppDetectionSettings();
        bool hasExplicitPriority = config.PriorityApplicationPaths?.Count > 0;
        if (!config.Enabled && !hasExplicitPriority)
        {
            _tracker.Reset();
            Publish(new HeavyAppDetectionState
            {
                Enabled = false,
                Active = false,
                TargetPlan = config.TargetPlan,
                LastScanUtc = DateTime.UtcNow,
            });
            return;
        }

        HeavyAppEvidenceSnapshot evidence = _evidenceCollector.Capture(config);
        HeavyAppClassificationResult classification = HeavyAppClassifier.Classify(evidence, config);
        if (!config.Enabled)
            _tracker.Reset();
        List<DetectedHeavyApp> detected = _tracker.Merge(
            classification.Detected,
            classification.Observed,
            config.MinWorkingSetMb,
            path => MatchesUserPath(path, config.NeverGamePaths));

        var unique = detected
            .GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(p => p.ConfidenceScore).ThenByDescending(p => ReasonPriority(p.Reason)).ThenByDescending(p => p.WorkingSetMb).First())
            .OrderByDescending(p => IsGame(p))
            .ThenByDescending(p => p.ConfidenceScore)
            .ThenByDescending(p => ReasonPriority(p.Reason))
            .ThenByDescending(p => p.WorkingSetMb)
            .Take(8)
            .ToList();

        Publish(new HeavyAppDetectionState
        {
            Enabled = config.Enabled,
            // Heavy non-game apps keep raising the plan exactly as before; only the
            // game flag (sticky + teardown grace) is gated on confidence.
            Active = unique.Count > 0,
            GameActive = detected.Any(IsGame),
            PlanSwitchActive = detected.Any(app => app.Kind != "priorityApp"),
            WorkloadActive = detected.Any(app => !IsGame(app)),
            ProtectedWorkloadActive = detected.Count > 0,
            ExplicitPriorityActive = detected.Any(app => app.Kind == "priorityApp"),
            TargetPlan = config.TargetPlan,
            DetectedCount = detected.Count,
            ActiveProcesses = unique,
            ProtectedProcesses = detected
                .Select(app => new ProtectedProcessIdentity(app.ProcessId, app.StartedAtUtc))
                .Distinct()
                .OrderBy(identity => identity.ProcessId)
                .ThenBy(identity => identity.StartedAtUtc)
                .ToList(),
            LastScanUtc = evidence.CapturedAtUtc,
        });
    }

    private void Publish(HeavyAppDetectionState next)
    {
        HeavyAppDetectionState previous;
        lock (_lock)
        {
            previous = _current;
            _current = next;
        }

        if (HasMeaningfulChange(previous, next))
            ActivityChanged?.Invoke(next);
    }

    public static bool HasMeaningfulChange(HeavyAppDetectionState previous, HeavyAppDetectionState next)
    {
        if (previous.Enabled != next.Enabled) return true;
        if (previous.Active != next.Active) return true;
        if (previous.PlanSwitchActive != next.PlanSwitchActive) return true;
        if (previous.WorkloadActive != next.WorkloadActive) return true;
        if (previous.ProtectedWorkloadActive != next.ProtectedWorkloadActive) return true;
        if (previous.ExplicitPriorityActive != next.ExplicitPriorityActive) return true;
        if (previous.GameActive != next.GameActive) return true;
        if (previous.TargetPlan != next.TargetPlan) return true;
        if (previous.DetectedCount != next.DetectedCount) return true;
        if (!previous.ProtectedProcesses.SequenceEqual(next.ProtectedProcesses)) return true;

        var previousProcesses = previous.ActiveProcesses
            .OrderBy(process => process.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var nextProcesses = next.ActiveProcesses
            .OrderBy(process => process.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (previousProcesses.Length != nextProcesses.Length)
            return true;

        for (int index = 0; index < previousProcesses.Length; index++)
        {
            var left = previousProcesses[index];
            var right = nextProcesses[index];
            if (!left.Path.Equals(right.Path, StringComparison.OrdinalIgnoreCase) ||
                !left.Reason.Equals(right.Reason, StringComparison.Ordinal) ||
                !left.Kind.Equals(right.Kind, StringComparison.Ordinal) ||
                left.ConfidenceScore != right.ConfidenceScore ||
                !left.ConfidenceLevel.Equals(right.ConfidenceLevel, StringComparison.Ordinal) ||
                !left.Evidence.SequenceEqual(right.Evidence))
                return true;
        }

        return false;
    }

    private static HashSet<string> ReadWindowsHighPerformanceGpuPreferences()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            if (key == null) return paths;

            foreach (string valueName in key.GetValueNames())
            {
                string? value = key.GetValue(valueName)?.ToString();
                if (string.IsNullOrWhiteSpace(value)) continue;
                // GpuPreference=2 high-performance GPU; =1 user-default power-saving — ignore.
                if (!value.Contains("GpuPreference=2", StringComparison.OrdinalIgnoreCase)) continue;

                paths.Add(NormalizePath(valueName));
            }
        }
        catch
        {
            // Registry may be unavailable or blocked; fall back to path/resource heuristics.
        }
        return paths;
    }

    public static string NormalizePath(string path) => ProcessPathResolver.Normalize(path);

    public void Dispose()
    {
        Stop();
    }
}

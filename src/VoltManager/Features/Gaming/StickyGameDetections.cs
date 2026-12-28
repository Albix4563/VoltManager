using System.IO;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using VoltManager.Models;
using VoltManager.Features.Gaming.GameDetection;
using static VoltManager.Features.Gaming.GameDetection.GameSignatures;

namespace VoltManager.Features.Gaming;

public sealed partial class HeavyAppDetectionService
{
    private static int ReasonPriority(string reason) => reason switch
    {
        "userRule" => 5,
        "priorityApplication" => 5,
        "windowsGpuPreference" => 4,
        "gameInstallPath" => 3,
        "gameBinaryLayout" => 2,
        "launcherChild" => 2,
        "foregroundActive" => 2,
        "gpuActive" => 2,
        "resourceHeuristic" => 1,
        _ => 0,
    };

    public static List<DetectedHeavyApp> MergeStickyDetections(IDictionary<int, DetectedHeavyApp> sticky,
        IEnumerable<DetectedHeavyApp> detected, IEnumerable<ObservedHeavyProcess> observed,
        int minWorkingSetMb = 1536, Func<string, bool>? isExcluded = null)
    {
        bool Excluded(string path) => isExcluded?.Invoke(NormalizePath(path)) == true;

        var detectedList = detected
            .Where(app => !Excluded(app.Path))
            .ToList();
        var observedByPid = observed
            .GroupBy(p => p.ProcessId)
            .ToDictionary(g => g.Key, g => g.First());

        // Only confidence-gated games become sticky. Heavy non-game apps release the plan
        // as soon as they stop qualifying, so a finished render/compile does not linger.
        foreach (var app in detectedList.Where(IsGame))
            sticky[app.ProcessId] = app;

        var detectedPids = detectedList.Select(a => a.ProcessId).ToHashSet();
        foreach (var pid in sticky.Keys.ToList())
        {
            if (Excluded(sticky[pid].Path))
            {
                sticky.Remove(pid);
                continue;
            }

            if (!observedByPid.TryGetValue(pid, out var live) || !SameObservedProcess(sticky[pid], live))
            {
                // Bootstrap/launcher PID often exits after spawning the real game binary under
                // the same install root. Hand the sticky session to that successor so the
                // performance plan does not drop during the handoff (grace alone is short).
                var exiting = sticky[pid];
                sticky.Remove(pid);
                if (IsGame(exiting) &&
                    TryHandoffStickyToInstallRootPeer(
                        sticky, exiting, observedByPid, detectedList, detectedPids, minWorkingSetMb, isExcluded))
                {
                    // Successor may have been appended to detectedList; keep set current.
                    detectedPids = detectedList.Select(a => a.ProcessId).ToHashSet();
                }
                continue;
            }

            if (detectedPids.Contains(pid))
                continue;

            string livePath = NormalizePath(live.Path);
            string liveName = string.IsNullOrWhiteSpace(live.Name) ? sticky[pid].Name : live.Name;

            if (Excluded(livePath))
            {
                sticky.Remove(pid);
                continue;
            }

            // Anything that never reached the game gate is deliberately non-sticky: once it
            // stops qualifying it stops forcing the high-performance plan.
            if (!IsGame(sticky[pid]))
            {
                sticky.Remove(pid);
                continue;
            }

            // Drop storefront shells / launchers that were sticky from a prior misclassification
            // (e.g. EA Desktop under a broad path marker while FIFA was running).
            if (IsNonGameShell(livePath, liveName) ||
                LooksLikeIdleGameHelper(livePath, liveName, live.WorkingSetMb * 1024 * 1024, minWorkingSetMb))
            {
                sticky.Remove(pid);
            }
        }

        foreach (var kept in sticky.Where(kv => !detectedPids.Contains(kv.Key)))
            detectedList.Add(kept.Value);

        return detectedList;
    }

    private static bool SameObservedProcess(DetectedHeavyApp sticky, ObservedHeavyProcess observed)
    {
        if (!NormalizePath(sticky.Path).Equals(NormalizePath(observed.Path), StringComparison.OrdinalIgnoreCase))
            return false;

        if (sticky.StartedAtUtc != null && observed.StartedAtUtc != null)
        {
            var delta = (sticky.StartedAtUtc.Value - observed.StartedAtUtc.Value).Duration();
            if (delta > TimeSpan.FromSeconds(1))
                return false;
        }

        return true;
    }

    /// <summary>
    /// When a sticky game PID exits, keep the session if another live non-helper process
    /// remains under the same install root (bootstrap → shipping binary handoff).
    /// </summary>
    private static bool TryHandoffStickyToInstallRootPeer(
        IDictionary<int, DetectedHeavyApp> sticky,
        DetectedHeavyApp exiting,
        IReadOnlyDictionary<int, ObservedHeavyProcess> observedByPid,
        List<DetectedHeavyApp> detectedList,
        HashSet<int> detectedPids,
        int minWorkingSetMb,
        Func<string, bool>? isExcluded)
    {
        string? root = TryGetGameInstallRoot(NormalizePath(exiting.Path));
        if (string.IsNullOrEmpty(root))
            return false;

        // Already covered by a freshly classified peer under the same root.
        if (detectedList.Any(d =>
                d.ProcessId != exiting.ProcessId &&
                IsPathUnderInstallRoot(NormalizePath(d.Path), root)))
            return false;

        ObservedHeavyProcess? best = null;
        foreach (var live in observedByPid.Values)
        {
            if (live.ProcessId == exiting.ProcessId)
                continue;
            if (sticky.ContainsKey(live.ProcessId) || detectedPids.Contains(live.ProcessId))
                continue;

            string livePath = NormalizePath(live.Path);
            if (isExcluded?.Invoke(livePath) == true)
                continue;
            if (!IsPathUnderInstallRoot(livePath, root))
                continue;

            string liveName = string.IsNullOrWhiteSpace(live.Name)
                ? Path.GetFileNameWithoutExtension(live.Path)
                : live.Name;
            if (IsNonGameShell(livePath, liveName) ||
                LooksLikeIdleGameHelper(livePath, liveName, live.WorkingSetMb * 1024 * 1024, minWorkingSetMb))
                continue;

            // Generic parent-dir roots can host unrelated apps; only hand off to peers that
            // look like the game (shipping name) or started with/after the sticky session.
            bool markerRoot = root.Length > 3 && (
                LooksLikeGameInstallPath(root + "\\") ||
                LooksLikeGameBinaryLayout(livePath));
            if (!markerRoot)
            {
                if (!LooksLikeShippingGameBinary(livePath, liveName) &&
                    !StartedWithOrAfter(live.StartedAtUtc, exiting.StartedAtUtc))
                    continue;
            }

            if (best == null || live.WorkingSetMb > best.WorkingSetMb)
                best = live;
        }

        if (best == null)
            return false;

        string bestName = string.IsNullOrWhiteSpace(best.Name)
            ? Path.GetFileNameWithoutExtension(best.Path)
            : best.Name;
        var handed = new DetectedHeavyApp
        {
            ProcessId = best.ProcessId,
            Name = bestName,
            Path = best.Path,
            Reason = exiting.Reason,
            Kind = exiting.Kind,
            WorkingSetMb = best.WorkingSetMb,
            StartedAtUtc = best.StartedAtUtc,
            ConfidenceScore = exiting.ConfidenceScore,
            ConfidenceLevel = exiting.ConfidenceLevel,
            Evidence = exiting.Evidence,
        };
        sticky[handed.ProcessId] = handed;
        detectedList.Add(handed);
        return true;
    }

    private static bool StartedWithOrAfter(DateTime? candidateStart, DateTime? sessionStart)
    {
        if (candidateStart == null || sessionStart == null)
            return true;
        // Allow a few seconds of clock/scan skew: child may appear slightly "before" parent stamp.
        return candidateStart.Value >= sessionStart.Value.AddSeconds(-5);
    }

    /// <summary>
    /// Best-effort install root for sticky handoff. Prefers storefront content folders and
    /// engine/channel layouts; falls back to the executable's parent directory.
    /// </summary>
    public static string? TryGetGameInstallRoot(string normalizedPath)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath))
            return null;

        string path = NormalizePath(normalizedPath);

        foreach (string marker in GamePathMarkers)
        {
            int idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                continue;

            int contentStart = idx + marker.Length;
            if (contentStart >= path.Length)
                return path[..(idx + marker.Length - 1)];

            int slash = path.IndexOf('\\', contentStart);
            int end = slash < 0 ? path.Length : slash;
            // Include the first folder under the marker (game title directory).
            return path[..end];
        }

        foreach (string layout in GameBinaryLayouts)
        {
            int idx = path.IndexOf(layout, StringComparison.OrdinalIgnoreCase);
            if (idx > 0)
                return path[..idx];
        }

        string? dir = Path.GetDirectoryName(path);
        return string.IsNullOrWhiteSpace(dir) ? null : dir;
    }

    private static bool IsPathUnderInstallRoot(string normalizedPath, string installRoot)
    {
        if (string.IsNullOrEmpty(installRoot))
            return false;
        if (normalizedPath.Equals(installRoot, StringComparison.OrdinalIgnoreCase))
            return true;
        string prefix = installRoot.EndsWith('\\') ? installRoot : installRoot + "\\";
        return normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

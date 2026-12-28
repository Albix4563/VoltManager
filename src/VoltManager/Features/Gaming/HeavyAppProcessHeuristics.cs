using System.IO;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using VoltManager.Models;
using VoltManager.Features.Gaming.GameDetection;
using VoltManager.Features.Monitoring;
using static VoltManager.Features.Gaming.GameDetection.GameSignatures;

namespace VoltManager.Features.Gaming;

public sealed partial class HeavyAppDetectionService
{
    public static bool IsGame(DetectedHeavyApp app)
        => string.Equals(app.Kind, "game", StringComparison.Ordinal);


    /// <summary>
    /// Splits detections into the two paths: "game" once the confidence gate is reached
    /// (sticky, teardown grace), "heavyApp" for strong install-path hits and large user
    /// workloads (never sticky), null for everything else.
    /// </summary>
    public static string? ClassifyKind(
        GameDetectionAssessment assessment,
        string normalizedPath,
        string processName,
        long workingSetBytes,
        HeavyAppDetectionSettings config)
        => (config.Enabled ? ClassifyAutomaticKind(assessment, normalizedPath, processName, workingSetBytes, config) : null)
            ?? (MatchesExactExecutablePath(normalizedPath, config.PriorityApplicationPaths) ? "priorityApp" : null);

    private static string? ClassifyAutomaticKind(
        GameDetectionAssessment assessment,
        string normalizedPath,
        string processName,
        long workingSetBytes,
        HeavyAppDetectionSettings config)
    {
        if (assessment.PrimaryReason == null)
            return null;
        if (assessment.Score >= GameConfidenceScorer.GameThreshold)
            return "game";

        // Strong provenance/identity hits keep the legacy behavior so machines without GPU
        // counters (VM, old driver) do not silently lose detection they have today.
        if (assessment.PrimaryReason is "windowsGpuPreference" or "gameInstallPath" or "gameBinaryLayout")
            return "heavyApp";

        // The weak runtime reasons (launcherChild, foregroundActive) must clear the resource
        // gate on their own — that is what stops fullscreen Electron apps from pinning the plan.
        return config.UseResourceHeuristics &&
               LooksLikeHeavyUserProcess(normalizedPath, processName, workingSetBytes, config.MinWorkingSetMb)
            ? "heavyApp"
            : null;
    }

    public static string? ClassifyProcess(string path, string processName, long workingSetBytes,
        HashSet<string> gpuHighPerformancePaths, HeavyAppDetectionSettings config,
        bool hasLauncherAncestor = false, bool isForeground = false, double gpu3DPercent = 0)
        => ClassifyNormalizedProcess(
            NormalizePath(path), processName, workingSetBytes, gpuHighPerformancePaths, config,
            hasLauncherAncestor, isForeground, gpu3DPercent);

    public static GameDetectionAssessment AssessProcess(
        string path,
        string processName,
        long workingSetBytes,
        HashSet<string> gpuHighPerformancePaths,
        HeavyAppDetectionSettings config,
        DateTime? startedAtUtc = null,
        DateTime? nowUtc = null,
        bool hasLauncherAncestor = false,
        bool isForeground = false,
        double gpu3DPercent = 0,
        bool d3dFullscreen = false)
    {
        string normalized = NormalizePath(path);
        string? primaryReason = ClassifyNormalizedProcess(
            normalized, processName, workingSetBytes, gpuHighPerformancePaths, config,
            hasLauncherAncestor, isForeground, gpu3DPercent);
        if (primaryReason == null)
            return GameDetectionAssessment.Empty;

        // An explicit user rule is the whole answer: no heuristic can raise or lower it.
        if (primaryReason == "userRule")
            return new GameDetectionAssessment
            {
                PrimaryReason = "userRule",
                Score = 100,
                Level = "confirmed",
                Evidence = new[]
                {
                    new GameDetectionEvidence("userRule", "identity", 100, "User rule: always treat as game"),
                },
            };

        var evidence = new List<GameDetectionEvidence>(11);

        if (config.UseWindowsGpuPreferences && gpuHighPerformancePaths.Contains(normalized))
            evidence.Add(new GameDetectionEvidence(
                "windowsGpuPreference", "identity", 25, "Windows high-performance GPU preference"));

        if (config.UseGameInstallHeuristics && LooksLikeGameInstallPath(normalized))
            evidence.Add(new GameDetectionEvidence(
                "gameInstallPath", "provenance", 30, "Known game installation path"));

        if (config.UseGameInstallHeuristics && LooksLikeGameBinaryLayout(normalized))
            evidence.Add(new GameDetectionEvidence(
                "gameBinaryLayout", "identity", 20, "Common game binary layout"));

        if (primaryReason == "launcherChild" ||
            (hasLauncherAncestor && !IsNonGameShell(normalized, processName)))
            evidence.Add(new GameDetectionEvidence(
                "launcherAncestry", "provenance", 15, "Known launcher ancestor"));

        // Runtime signals: what the process is actually doing, not where it was installed.
        // This is the only evidence that can recognize a game in an arbitrary folder.
        if (gpu3DPercent >= Gpu3DSustainedPercent)
            evidence.Add(new GameDetectionEvidence(
                "gpu3dSustained", "runtime", 25, "Sustained GPU 3D usage"));
        else if (gpu3DPercent >= Gpu3DActivePercent)
            evidence.Add(new GameDetectionEvidence(
                "gpu3dActive", "runtime", 10, "Active GPU 3D usage"));

        if (d3dFullscreen)
            evidence.Add(new GameDetectionEvidence(
                "d3dFullscreen", "runtime", 20, "Exclusive Direct3D fullscreen session"));

        if (primaryReason == "foregroundActive" ||
            (isForeground && !IsNonGameShell(normalized, processName)))
            evidence.Add(new GameDetectionEvidence(
                "foreground", "runtime", 15, "Owns foreground or fullscreen presentation window"));

        if (config.UseResourceHeuristics && LooksLikeHeavyUserProcess(normalized, processName, workingSetBytes, config.MinWorkingSetMb))
            evidence.Add(new GameDetectionEvidence(
                "resourceHeuristic", "runtime", 5, "Heavy working-set fallback"));

        if (startedAtUtc != null && nowUtc != null && nowUtc >= startedAtUtc)
        {
            TimeSpan duration = nowUtc.Value - startedAtUtc.Value;
            if (duration >= TimeSpan.FromSeconds(15))
                evidence.Add(new GameDetectionEvidence(
                    "duration15s", "runtime", 4, "Running for at least 15 seconds"));
            if (duration >= TimeSpan.FromMinutes(2))
                evidence.Add(new GameDetectionEvidence(
                    "duration2m", "runtime", 3, "Running for at least two minutes"));
        }

        return GameConfidenceScorer.Score(evidence, primaryReason);
    }

    // A game keeps the 3D engine busy; "sustained" separates play from a UI animating a frame.
    private const double Gpu3DSustainedPercent = 20;
    private const double Gpu3DActivePercent = 3;

    private static string? ClassifyNormalizedProcess(
        string normalizedPath,
        string processName,
        long workingSetBytes,
        HashSet<string> gpuHighPerformancePaths,
        HeavyAppDetectionSettings config,
        bool hasLauncherAncestor = false,
        bool isForeground = false,
        double gpu3DPercent = 0)
    {
        // User rules outrank every heuristic. An explicit exclusion outranks an explicit
        // inclusion too: the safe answer wins when the user contradicts themselves.
        if (MatchesUserPath(normalizedPath, config.NeverGamePaths))
            return null;
        if (MatchesUserPath(normalizedPath, config.AlwaysGamePaths))
            return "userRule";

        if (IsNonGameShell(normalizedPath, processName))
            return null;

        // Helpers under game trees (or under a launcher parent) must never pin performance.
        if (LooksLikeIdleGameHelper(normalizedPath, processName, workingSetBytes, config.MinWorkingSetMb))
            return null;

        if (config.UseWindowsGpuPreferences && gpuHighPerformancePaths.Contains(normalizedPath))
            return "windowsGpuPreference";

        if (config.UseGameInstallHeuristics && LooksLikeGameInstallPath(normalizedPath))
            return "gameInstallPath";

        if (config.UseGameInstallHeuristics && LooksLikeGameBinaryLayout(normalizedPath))
            return "gameBinaryLayout";

        // Parent chain from NtQuerySystemInformation: sticky signal for titles installed
        // outside known storefront folders (custom Battle.net / standalone library paths).
        if (config.UseGameInstallHeuristics &&
            hasLauncherAncestor &&
            LooksLikeLauncherSpawnedGame(normalizedPath, processName, workingSetBytes, config.MinWorkingSetMb))
            return "launcherChild";

        // Foreground / exclusive-fullscreen presentation: sticky start signal for custom-
        // folder titles that never show a storefront parent and have not yet peaked RAM.
        if (config.UseGameInstallHeuristics &&
            isForeground &&
            LooksLikeForegroundGameCandidate(normalizedPath, processName, workingSetBytes, config.MinWorkingSetMb))
            return "foregroundActive";

        // Holding the 3D engine that hard is real-time rendering. Path heuristics never see a
        // small game installed outside a storefront tree; this is the signal that does. It only
        // opens the assessment — the confidence gate still decides game vs heavy app.
        if (gpu3DPercent >= Gpu3DSustainedPercent && !IsResourceDenied(normalizedPath, processName))
            return "gpuActive";

        if (config.UseResourceHeuristics && LooksLikeHeavyUserProcess(
                normalizedPath, processName, workingSetBytes, config.MinWorkingSetMb))
            return "resourceHeuristic";

        return null;
    }

    /// <summary>
    /// Matches a normalized process path against a user list: exact executable, or any file
    /// under a listed folder.
    /// </summary>
    private static bool MatchesUserPath(string normalizedPath, List<string>? userPaths)
    {
        if (userPaths == null || userPaths.Count == 0)
            return false;

        foreach (string entry in userPaths)
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;
            string normalizedEntry = NormalizePath(entry);
            if (normalizedPath.Equals(normalizedEntry, StringComparison.OrdinalIgnoreCase))
                return true;
            string prefix = normalizedEntry.EndsWith('\\')
                ? normalizedEntry
                : normalizedEntry + "\\";
            if (normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    internal static bool MatchesExactExecutablePath(string path, List<string>? executablePaths)
    {
        if (executablePaths == null || executablePaths.Count == 0) return false;
        string normalized = NormalizePath(path);
        return executablePaths.Any(entry =>
            normalized.Equals(NormalizePath(entry), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Foreground alone is not enough (browsers/IDEs/chat). Require a shipping-style binary
    /// name or a moderate working set, and never resource-deny paths/names.
    /// </summary>
    private static bool LooksLikeForegroundGameCandidate(
        string normalizedPath, string processName, long workingSetBytes, int minWorkingSetMb)
    {
        if (IsResourceDenied(normalizedPath, processName))
            return false;

        if (LooksLikeShippingGameBinary(normalizedPath, processName))
            return true;

        long thresholdMb = Math.Max(256, minWorkingSetMb / 2);
        return workingSetBytes / 1024 / 1024 >= thresholdMb;
    }

    /// <summary>Browsers, IDEs, chat and other known non-game workloads, by path or name.</summary>
    private static bool IsResourceDenied(string normalizedPath, string processName)
        => ResourceDenyPathMarkers.Any(m => normalizedPath.Contains(m, StringComparison.OrdinalIgnoreCase)) ||
           ResourceDenyProcessNames.Any(n => string.Equals(processName, n, StringComparison.OrdinalIgnoreCase));

    private static bool IsNonGameShell(string normalizedPath, string processName)
    {
        if (NonGamePathMarkers.Any(m => normalizedPath.Contains(m, StringComparison.OrdinalIgnoreCase)))
            return true;

        // File name alone (path may be empty or under a shared parent like \Riot Games\).
        string file = Path.GetFileNameWithoutExtension(normalizedPath);
        if (IsKnownStorefrontProcess(file) || IsKnownStorefrontProcess(processName))
            return true;

        string name = (processName ?? "").ToLowerInvariant();
        return name is "gamingservices" or "gamingservicesnet" or "gamebar" or "gamebarpresencewriter"
            or "xboxpcapp" or "xboxapp" or "xboxgamebar" or "widgetservice";
    }

    /// <summary>
    /// True when <paramref name="ancestor"/> is a storefront client that commonly parents
    /// game processes. Name match first; path-qualified fallback for ambiguous helpers
    /// (Battle.net <c>Agent.exe</c>, generic <c>Launcher.exe</c> under a known client tree).
    /// </summary>
    private static bool IsLauncherAncestor(ProcessSample ancestor)
    {
        if (IsKnownStorefrontProcess(ancestor.Name))
            return true;

        // Ambiguous short names: only count when the image lives under a known non-game
        // storefront path (e.g. \battle.net\Agent.exe), not arbitrary Agent.exe tools.
        string name = ancestor.Name ?? "";
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        if (!name.Equals("Agent", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("Launcher", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("Bootstrapper", StringComparison.OrdinalIgnoreCase))
            return false;

        string path = ProcessSnapshotProvider.GetPath(ancestor);
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string normalized = NormalizePath(path);
        return NonGamePathMarkers.Any(marker =>
            normalized.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Storefront / companion processes that must never keep the performance plan active.
    /// Matched on process or file name (no extension), case-insensitive.
    /// </summary>
    private static bool IsKnownStorefrontProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        string name = processName.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        // Battle.net uses a dotted product name (Battle.net.exe).
        if (name.StartsWith("Battle.net", StringComparison.OrdinalIgnoreCase))
            return true;

        return name.ToLowerInvariant() switch
        {
            // EA / Origin (FIFA, EA FC, Apex, …)
            "eadesktop" or "eabackgroundservice" or "ealocalhostsvc" or "eacefsubprocess"
                or "eadesktopapplication" or "link2ea" or "origin" or "originwebhelperservice"
                or "originthinsetupinternal" => true,
            // Steam
            "steam" or "steamservice" or "steamwebhelper" or "steamerrorreporter"
                or "gameoverlayui" => true,
            // Epic
            "epicgameslauncher" or "epicwebhelper" or "epicgamesupdater" => true,
            // Riot client shells only — do not list the in-match binary names here
            // (e.g. "League of Legends.exe" / VALORANT-Win64-Shipping stay games).
            "riotclientservices" or "riotclientux" or "riotclientcrashhandler"
                or "riotclient" or "leagueclient" or "leagueclientux" => true,
            // Ubisoft
            "upc" or "ubisoftconnect" or "ubisoftgamelauncher" or "ubisoftextension" => true,
            // GOG
            "galaxyclient" or "galaxyclienthelper" or "galaxyclientservice" => true,
            // Rockstar companions (generic "launcher" is handled via path + helper tokens)
            "socialclubhelper" or "rockstarservice" or "rockstarsteamhelper" => true,
            // Amazon / itch
            "amazongamesui" or "amazongames" => true,
            // Xbox / MS storefront helpers (name-only; path markers cover WindowsApps shells)
            "gamingapp" or "gamingservices" or "gamingservicesnet" or "xboxpcapp"
                or "xboxapp" or "xboxgamebar" or "gamebar" or "gamebarpresencewriter" => true,
            _ => false,
        };
    }

    /// <summary>
    /// True when a non-storefront process under a known launcher parent looks like a real game:
    /// shipping/engine binary naming, or enough working set to rule out tiny helpers.
    /// </summary>
    private static bool LooksLikeLauncherSpawnedGame(
        string normalizedPath, string processName, long workingSetBytes, int minWorkingSetMb)
    {
        if (LooksLikeShippingGameBinary(normalizedPath, processName))
            return true;

        // Half the configured resource floor: enough to ignore redistributables / overlays,
        // low enough to catch titles that have not fully loaded assets yet.
        long thresholdMb = Math.Max(256, minWorkingSetMb / 2);
        return workingSetBytes / 1024 / 1024 >= thresholdMb;
    }

    private static bool LooksLikeShippingGameBinary(string normalizedPath, string processName)
    {
        string file = Path.GetFileNameWithoutExtension(normalizedPath);
        string combined = (file + " " + processName);
        return combined.Contains("Shipping", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("-Win64-", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("-Win32-", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("_Win64", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("_Win32", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeGameInstallPath(string normalizedPath)
        => GamePathMarkers.Any(marker => normalizedPath.Contains(marker, StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeGameBinaryLayout(string normalizedPath)
    {
        if (normalizedPath.Contains(@"\windows\", StringComparison.OrdinalIgnoreCase) &&
            !normalizedPath.Contains(@"\windowsapps\", StringComparison.OrdinalIgnoreCase))
            return false;

        return GameBinaryLayouts.Any(marker => normalizedPath.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] AlwaysHelperTokens =
    [
        "launcher", "updater", "bootstrapper", "crashhandler", "crashreporter",
        "webhelper", "setup", "uninstall", "redist", "overlay",
        "easyanticheat", "battleye", "beonline", "bootstrap",
        "steamwebhelper", "epicwebhelper", "originwebhelperservice", "galaxyclient",
        "upc", "ubisoftconnect", "eadesktop", "eabackgroundservice", "eacefsubprocess",
        "leagueclient", "leagueclientux", "riotclient", "riotclientservices", "riotclientux",
    ];

    private static readonly string[] AlwaysHelperSubstrings =
    [
        "vc_redist", "eac_launcher", "gog galaxy", "crashpad", "errorreporter",
        "ea desktop", "battle.net", "leagueclient",
    ];

    private static readonly string[] SoftHelperTokens =
    [
        "update", "reporter", "helper", "service", "cef", "qtwebengine", "client",
    ];

    private static bool LooksLikeIdleGameHelper(string normalizedPath, string processName, long workingSetBytes, int minWorkingSetMb)
    {
        // Shipping binaries can contain helper suffixes (e.g. FortniteClient-Win64-Shipping).
        if (LooksLikeShippingGameBinary(normalizedPath, processName)) return false;

        string file = Path.GetFileNameWithoutExtension(normalizedPath);
        if (IsKnownStorefrontProcess(file) || IsKnownStorefrontProcess(processName)) return true;

        string combined = (file + " " + processName).ToLowerInvariant();
        if (HasHelperToken(combined, AlwaysHelperTokens) ||
            AlwaysHelperSubstrings.Any(marker => combined.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            return true;

        return workingSetBytes / 1024 / 1024 < minWorkingSetMb && HasHelperToken(combined, SoftHelperTokens);
    }

    private static bool HasHelperToken(ReadOnlySpan<char> text, string[] suffixes)
    {
        int start = 0;
        for (int end = 0; end <= text.Length; end++)
        {
            if (end < text.Length && char.IsAsciiLetterOrDigit(text[end])) continue;
            if (end > start)
            {
                var token = text[start..end];
                foreach (string suffix in suffixes)
                    if (token.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return true;
            }
            start = end + 1;
        }
        return false;
    }

    private static bool LooksLikeHeavyUserProcess(string normalizedPath, string processName, long workingSetBytes, int minWorkingSetMb)
    {
        if (workingSetBytes / 1024 / 1024 < minWorkingSetMb) return false;
        if (ResourceDenyPathMarkers.Any(m => normalizedPath.Contains(m, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (ResourceDenyProcessNames.Any(n => string.Equals(processName, n, StringComparison.OrdinalIgnoreCase)))
            return false;
        return true;
    }
}

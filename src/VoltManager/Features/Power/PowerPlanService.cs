using System.Text.RegularExpressions;
using VoltManager.Models;
using VoltManager.Features.Settings;
using VoltManager.Host;
using VoltManager.Interop;

namespace VoltManager.Features.Power;

/// <summary>
/// Wraps powercfg. Parses output by GUID only — names are localized (Italian Windows).
/// </summary>
public partial class PowerPlanService
{
    public const string SaverGuid = "a1841308-3541-4fab-bc81-f71556f20b4a";
    public const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    public const string PerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan InstalledPlansLifetime = TimeSpan.FromSeconds(10);

    private static readonly Regex GuidRegex = new(
        @"(?<guid>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*(?:\((?<name>[^)]*)\))?",
        RegexOptions.Compiled,
        RegexTimeout);

    private readonly SettingsService _settings;
    private readonly Func<Guid?> _readActiveScheme;
    private readonly Func<string, string> _runPowercfg;
    private readonly Func<string, string> _runValidatedPowercfgRead;
    private readonly ISystemClock _clock;
    private readonly PowerPlanMaintenanceService _maintenance;
    private readonly object _sync = new();
    private List<PowerPlan>? _installedPlans;
    private DateTime _installedPlansAt;
    private PowerPlan? _lastObserved;
    private string? _pendingUnverifiedGuid;
    private bool _activeSchemeReadFaulted;
    private readonly Dictionary<string, string> _customPlanNames = new(StringComparer.OrdinalIgnoreCase);

    public PlanHistoryService History { get; }

    public static string RunPowercfg(string args) => PowercfgRunner.Run(args);

    internal static bool IsMutatingPowercfg(string args) => PowercfgRunner.IsMutatingPowercfg(args);

    internal static string RunPowercfgCore(string args, bool validateFailure, IExternalProcessFactory? processFactory)
        => PowercfgRunner.RunPowercfgCore(args, validateFailure, processFactory);

    public PowerPlanService(SettingsService settings)
        : this(settings, PowercfgRunner.ReadActiveScheme, PowercfgRunner.Run, PowercfgRunner.RunValidatedRead,
            new PlanHistoryService(), new SystemClock())
    {
    }

    internal PowerPlanService(
        SettingsService settings,
        Func<Guid?> readActiveScheme,
        Func<string, string> runPowercfg)
        : this(settings, readActiveScheme, runPowercfg, runPowercfg, new PlanHistoryService(), new SystemClock())
    {
    }

    internal PowerPlanService(
        SettingsService settings,
        Func<Guid?> readActiveScheme,
        Func<string, string> runPowercfg,
        PlanHistoryService history,
        ISystemClock clock)
        : this(settings, readActiveScheme, runPowercfg, runPowercfg, history, clock)
    {
    }

    private PowerPlanService(
        SettingsService settings,
        Func<Guid?> readActiveScheme,
        Func<string, string> runPowercfg,
        Func<string, string> runValidatedPowercfgRead,
        PlanHistoryService history,
        ISystemClock clock)
    {
        _settings = settings;
        _readActiveScheme = readActiveScheme;
        _runPowercfg = runPowercfg;
        _runValidatedPowercfgRead = runValidatedPowercfgRead;
        History = history;
        _clock = clock;
        _maintenance = new PowerPlanMaintenanceService(this);
    }

    public static List<PowerPlan> ParseListOutput(string output, Dictionary<string, string>? guidMap = null)
    {
        var plans = new List<PowerPlan>();
        foreach (var line in output.Split('\n'))
        {
            var m = GuidRegex.Match(line);
            if (!m.Success) continue;
            string guid = m.Groups["guid"].Value.ToLowerInvariant();
            plans.Add(new PowerPlan
            {
                Guid = guid,
                Name = m.Groups["name"].Success ? m.Groups["name"].Value.Trim() : "",
                IsActive = line.Contains('*'),
                PlanId = ResolvePlanId(guid, guidMap),
            });
        }
        return plans;
    }

    public static PlanId? ResolvePlanId(string guid, Dictionary<string, string>? guidMap = null)
    {
        guid = guid.ToLowerInvariant();
        if (guid == SaverGuid) return PlanId.PowerSaver;
        if (guid == BalancedGuid) return PlanId.Balanced;
        if (guid == PerformanceGuid) return PlanId.Performance;
        if (guidMap != null)
        {
            foreach (var kv in guidMap)
                if (kv.Value.Equals(guid, StringComparison.OrdinalIgnoreCase) &&
                    Enum.TryParse<PlanId>(kv.Key, out var pid))
                    return pid;
        }
        return null;
    }

    public List<PowerPlan> ListPlans()
    {
        lock (_sync)
        {
            if (_installedPlans?.Find(static plan => plan.IsActive) is { } cachedActive &&
                TryReadActiveGuid() is { } activeGuid && !SameGuid(cachedActive.Guid, activeGuid))
                _installedPlans = null;
            return GetInstalledPlansLocked(_settings.ReadSnapshot.PlanGuidMap);
        }
    }

    private List<PowerPlan> GetInstalledPlansLocked(Dictionary<string, string>? guidMap = null)
    {
        var now = _clock.UtcNow;
        if (_installedPlans == null || now < _installedPlansAt || now - _installedPlansAt >= InstalledPlansLifetime)
        {
            _installedPlans = ReadInstalledPlans();
            _installedPlansAt = _clock.UtcNow;
        }

        return guidMap is { Count: > 0 }
            ? _installedPlans.ConvertAll(plan => plan.PlanId == null
                ? plan with { PlanId = ResolvePlanId(plan.Guid, guidMap) }
                : plan)
            : new List<PowerPlan>(_installedPlans);
    }

    private List<PowerPlan> ReadInstalledPlans()
    {
        string output;
        try
        {
            output = _runPowercfg("/list");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException("Unable to read installed power plans.", ex);
        }

        if (string.IsNullOrWhiteSpace(output))
            throw new InvalidOperationException("Unable to read installed power plans.");

        List<PowerPlan> plans = ParseListOutput(output);
        if (plans.Count == 0)
            throw new InvalidOperationException("Windows returned an invalid power plan list.");
        return plans;
    }

    public PowerPlan? GetActivePlan()
    {
        var revisions = new List<long>(1);
        PowerPlan? current;
        lock (_sync)
            current = ObserveActivePlanLocked(revisions);
        PublishHistoryChanges(revisions);
        return current;
    }

    private PowerPlan? ReadActivePlanLocked()
    {
        try
        {
            string? guid = _readActiveScheme()?.ToString("D").ToLowerInvariant();
            if (guid == null) return null;
            _activeSchemeReadFaulted = false;
            PlanId? planId = ResolvePlanId(guid, _settings.ReadSnapshot.PlanGuidMap);
            string name = "";
            if (planId == null)
            {
                if (!_customPlanNames.TryGetValue(guid, out name!))
                {
                    name = "";
                    var match = GuidRegex.Match(_runPowercfg("/getactivescheme"));
                    if (match.Success && match.Groups["guid"].Value.Equals(guid, StringComparison.OrdinalIgnoreCase))
                    {
                        name = match.Groups["name"].Success ? match.Groups["name"].Value.Trim() : "";
                        _customPlanNames[guid] = name;
                    }
                }
            }
            return new PowerPlan
            {
                Guid = guid,
                Name = name,
                IsActive = true,
                PlanId = planId,
            };
        }
        catch (Exception ex)
        {
            _activeSchemeReadFaulted = Logger.WarnOnce(
                _activeSchemeReadFaulted,
                "Native active power plan query failed",
                ex);
            return null;
        }
    }

    private string? TryReadActiveGuid()
    {
        try
        {
            return _readActiveScheme()?.ToString("D").ToLowerInvariant();
        }
        catch (Exception ex)
        {
            Logger.Warn("Could not read active power plan during extra-plan cleanup: " + ex.Message);
            return null;
        }
    }

    public bool SetActivePlan(PlanId plan, PlanChangeContext? context = null)
    {
        var revisions = new List<long>(2);
        bool success;
        lock (_sync)
        {
            string guid = TargetGuidLocked(plan);
            success = ApplyPlanLocked(
                guid,
                plan,
                context ?? new PlanChangeContext(
                    PlanHistoryCategory.Manual,
                    "manual",
                    "manual_selection",
                    new Dictionary<string, string>()),
                reapplyOnly: false,
                revisions);
        }
        PublishHistoryChanges(revisions);
        return success;
    }

    internal bool ReapplyPlan(string guid, PlanChangeContext context)
    {
        var revisions = new List<long>(2);
        bool success;
        lock (_sync)
        {
            success = ApplyPlanLocked(
                guid.ToLowerInvariant(),
                ResolvePlanId(guid, _settings.ReadSnapshot.PlanGuidMap),
                context,
                reapplyOnly: true,
                revisions);
        }
        PublishHistoryChanges(revisions);
        return success;
    }

    internal string ExecutePowercfg(string args) => _runPowercfg(args);

    /// <summary>Actual GUID on this machine: mapped duplicate if present, else canonical.</summary>
    private string TargetGuidLocked(PlanId plan)
    {
        if (_settings.ReadSnapshot.PlanGuidMap.TryGetValue(plan.ToString(), out var mapped) &&
            !string.IsNullOrWhiteSpace(mapped))
        {
            // Verify mapped guid still exists; fall back to canonical otherwise.
            var existing = GetInstalledPlansLocked();
            if (existing.Any(p => p.Guid.Equals(mapped, StringComparison.OrdinalIgnoreCase)))
                return mapped;
        }
        return GuidFor(plan);
    }

    private bool ApplyPlanLocked(
        string requestedGuid,
        PlanId? requestedPlanId,
        PlanChangeContext context,
        bool reapplyOnly,
        List<long> revisions)
    {
        var current = ObserveActivePlanLocked(revisions);
        // Recheck under the same lock as /setactive: editing a plan must never
        // switch back to it after another command selected a different plan.
        if (reapplyOnly && (current == null || !SameGuid(current.Guid, requestedGuid)))
            return current != null;
        var previous = current ?? _lastObserved;
        var requested = new PlanHistoryPlan(requestedGuid, requestedPlanId?.ToString() ?? "", requestedPlanId);

        if (!reapplyOnly && current != null && SameGuid(current.Guid, requestedGuid))
        {
            History.EndProblemGroup();
            return true;
        }

        _installedPlans = null;
        _runPowercfg($"/setactive {requestedGuid}");
        var observed = ReadActivePlanLocked();
        var timestamp = _clock.UtcNow;

        if (observed == null)
        {
            _pendingUnverifiedGuid = requestedGuid;
            revisions.Add(History.Record(
                timestamp,
                context,
                ToHistoryPlan(previous),
                requested,
                null,
                PlanHistoryOutcome.Unverifiable));
            return false;
        }

        _pendingUnverifiedGuid = null;
        _lastObserved = observed;
        if (SameGuid(observed.Guid, requestedGuid))
        {
            History.EndProblemGroup();
            if (previous == null || !SameGuid(previous.Guid, requestedGuid))
            {
                revisions.Add(History.Record(
                    timestamp,
                    context,
                    ToHistoryPlan(previous),
                    requested,
                    ToHistoryPlan(observed),
                    PlanHistoryOutcome.Applied));
            }
            return true;
        }

        revisions.Add(History.Record(
            timestamp,
            context,
            ToHistoryPlan(previous),
            requested,
            ToHistoryPlan(observed),
            PlanHistoryOutcome.Failed));
        return false;
    }

    private PowerPlan? ObserveActivePlanLocked(List<long> revisions)
    {
        var current = ReadActivePlanLocked();
        if (current == null)
            return null;

        if (_lastObserved != null && !SameGuid(_lastObserved.Guid, current.Guid))
            _installedPlans = null;

        bool explainedByUnverifiedRequest = _pendingUnverifiedGuid != null &&
            (SameGuid(_pendingUnverifiedGuid, current.Guid) ||
             (_lastObserved != null && SameGuid(_lastObserved.Guid, current.Guid)));
        _pendingUnverifiedGuid = null;

        if (!explainedByUnverifiedRequest && _lastObserved != null && !SameGuid(_lastObserved.Guid, current.Guid))
        {
            revisions.Add(History.Record(
                _clock.UtcNow,
                new PlanChangeContext(
                    PlanHistoryCategory.External,
                    "external",
                    "external_change_detected",
                    new Dictionary<string, string>()),
                ToHistoryPlan(_lastObserved),
                null,
                ToHistoryPlan(current),
                PlanHistoryOutcome.ExternalDetected));
        }

        _lastObserved = current;
        return current;
    }

    private void PublishHistoryChanges(IEnumerable<long> revisions)
    {
        foreach (var revision in revisions)
            History.PublishChanged(revision);
    }

    private static PlanHistoryPlan? ToHistoryPlan(PowerPlan? plan)
        => plan == null ? null : new PlanHistoryPlan(plan.Guid, plan.Name, plan.PlanId);

    private static bool SameGuid(string a, string b)
        => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    public static string GuidFor(PlanId plan) => plan switch
    {
        PlanId.PowerSaver => SaverGuid,
        PlanId.Balanced => BalancedGuid,
        PlanId.Performance => PerformanceGuid,
        _ => BalancedGuid,
    };
}

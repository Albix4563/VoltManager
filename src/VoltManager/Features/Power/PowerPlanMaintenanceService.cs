using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using VoltManager.Models;
using VoltManager.Host;

namespace VoltManager.Features.Power;

public partial class PowerPlanService
{
    public (bool allPresent, List<PlanId> missing) CheckDefaultPlans() => _maintenance.CheckDefaultPlans();

    public DefaultPlansState GetDefaultPlansState() => _maintenance.GetDefaultPlansState();

    public bool AssociateDefaultPlans(IReadOnlyCollection<PlanAssociationRequest> associations)
        => _maintenance.AssociateDefaultPlans(associations);

    public ExtraPlansReport FindExtraPlans() => _maintenance.FindExtraPlans();

    public DeleteExtraPlansResult DeleteExtraPlans(IReadOnlyCollection<string> guids)
        => _maintenance.DeleteExtraPlans(guids);

    public void DismissExtraPlans(IEnumerable<string> guids) => _maintenance.DismissExtraPlans(guids);

    public bool RestoreDefaultPlans() => _maintenance.RestoreDefaultPlans();

    private sealed class PowerPlanMaintenanceService(PowerPlanService owner)
    {
        private static readonly Regex BareGuidRegex = new(
            @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
            RegexOptions.Compiled,
            RegexTimeout);
        private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled, RegexTimeout);

        /// <summary>Checks all three canonical plans exist (directly or via guid map).</summary>
        internal (bool allPresent, List<PlanId> missing) CheckDefaultPlans()
        {
            DefaultPlansState state = GetDefaultPlansState();
            return (state.AllPresent, state.Missing.Select(value => Enum.Parse<PlanId>(value)).ToList());
        }

        internal DefaultPlansState GetDefaultPlansState()
        {
            lock (owner._sync)
            {
                List<PowerPlan> plans = owner.GetInstalledPlansLocked(owner._settings.ReadSnapshot.PlanGuidMap);
                var present = plans.Where(plan => plan.PlanId != null).Select(plan => plan.PlanId!.Value).ToHashSet();
                List<string> missing = Enum.GetValues<PlanId>()
                    .Where(planId => !present.Contains(planId))
                    .Select(planId => planId.ToString())
                    .ToList();
                return new DefaultPlansState
                {
                    AllPresent = missing.Count == 0,
                    Missing = missing,
                    Installed = plans,
                };
            }
        }

        internal bool AssociateDefaultPlans(IReadOnlyCollection<PlanAssociationRequest> associations)
        {
            ArgumentNullException.ThrowIfNull(associations);
            if (associations.Count == 0)
                throw new ArgumentException("At least one association is required.", nameof(associations));

            lock (owner._sync)
            {
                owner._installedPlans = null;
                AppSettings settings = owner._settings.ReadSnapshot;
                List<PowerPlan> plans = owner.GetInstalledPlansLocked(settings.PlanGuidMap);
                var installed = plans.ToDictionary(plan => plan.Guid, StringComparer.OrdinalIgnoreCase);
                var present = plans.Where(plan => plan.PlanId != null).Select(plan => plan.PlanId!.Value).ToHashSet();
                var planIds = new HashSet<PlanId>();
                var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var validated = new List<(PlanId PlanId, string Guid)>(associations.Count);

                foreach (PlanAssociationRequest association in associations)
                {
                    if (!Enum.TryParse(association.PlanId, ignoreCase: true, out PlanId planId) ||
                        !Enum.IsDefined(planId))
                        throw new ArgumentException("Unknown power plan type.", nameof(associations));
                    if (!Guid.TryParseExact(association.Guid, "D", out Guid parsedGuid))
                        throw new ArgumentException("Invalid power plan identifier.", nameof(associations));

                    string guid = parsedGuid.ToString("D").ToLowerInvariant();
                    if (!planIds.Add(planId))
                        throw new ArgumentException("A power plan type was assigned more than once.", nameof(associations));
                    if (!guids.Add(guid))
                        throw new ArgumentException("The same installed plan cannot be assigned more than once.", nameof(associations));
                    if (present.Contains(planId))
                        throw new InvalidOperationException("That power plan type is already available.");
                    if (!installed.ContainsKey(guid))
                        throw new InvalidOperationException("The selected power plan is no longer installed.");

                    PlanId? existingOwner = ResolvePlanId(guid, settings.PlanGuidMap);
                    if (existingOwner != null && existingOwner != planId)
                        throw new InvalidOperationException("The selected power plan is already associated with another type.");
                    validated.Add((planId, guid));
                }

                owner._settings.Update(state =>
                {
                    foreach (var (planId, guid) in validated)
                        state.PlanGuidMap[planId.ToString()] = guid;
                });
                owner._installedPlans = null;
                return true;
            }
        }

        internal ExtraPlansReport FindExtraPlans()
        {
            lock (owner._sync)
            {
                owner._installedPlans = null;
                return FindExtraPlansLocked();
            }
        }

        private ExtraPlansReport FindExtraPlansLocked()
        {
            AppSettings settings = owner._settings.ReadSnapshot;
            List<PowerPlan> plans = owner.GetInstalledPlansLocked(settings.PlanGuidMap);
            var installed = plans.ToDictionary(plan => plan.Guid, StringComparer.OrdinalIgnoreCase);
            var keep = new List<KeptPowerPlan>();
            var keepGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (PlanId planId in Enum.GetValues<PlanId>())
            {
                PowerPlan? selected = null;
                string canonical = GuidFor(planId);
                if (installed.TryGetValue(canonical, out PowerPlan? canonicalPlan))
                {
                    selected = canonicalPlan;
                }
                else if (settings.PlanGuidMap.TryGetValue(planId.ToString(), out string? mappedGuid)
                         && !string.IsNullOrWhiteSpace(mappedGuid)
                         && installed.TryGetValue(mappedGuid, out PowerPlan? mappedPlan))
                {
                    selected = mappedPlan;
                }

                if (selected == null) continue;
                keepGuids.Add(selected.Guid);
                keep.Add(new KeptPowerPlan
                {
                    PlanId = planId.ToString(),
                    Guid = selected.Guid,
                    Name = selected.Name,
                });
            }

            var mappedPlanIds = new Dictionary<string, PlanId>(StringComparer.OrdinalIgnoreCase);
            foreach (var (planText, guid) in settings.PlanGuidMap)
            {
                if (!string.IsNullOrWhiteSpace(guid) && Enum.TryParse(planText, true, out PlanId planId))
                    mappedPlanIds[guid] = planId;
            }

            // Only repeated copies of the three main plans count as extras: OEM and
            // user-made plans are never listed, so they can never be deleted either.
            List<PowerPlan> extraPlans = plans.Where(plan => !keepGuids.Contains(plan.Guid)).ToList();
            var extras = new List<ExtraPowerPlan>(extraPlans.Count);
            var settingsCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (PowerPlan plan in extraPlans)
            {
                PlanId? duplicateOf = null;
                if (mappedPlanIds.TryGetValue(plan.Guid, out PlanId mappedPlanId))
                {
                    duplicateOf = mappedPlanId;
                }
                else if (!string.IsNullOrWhiteSpace(plan.Name))
                {
                    KeptPowerPlan? sameName = keep.FirstOrDefault(kept =>
                        !string.IsNullOrWhiteSpace(kept.Name)
                        && kept.Name.Trim().Equals(plan.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (sameName != null && Enum.TryParse(sameName.PlanId, out PlanId keptPlanId))
                        duplicateOf = keptPlanId;
                }

                if (duplicateOf == null) continue;
                KeptPowerPlan? original = keep.FirstOrDefault(kept =>
                    kept.PlanId.Equals(duplicateOf.Value.ToString(), StringComparison.Ordinal));
                if (original == null) continue;

                string? candidateSettings = ReadComparablePlanSettingsLocked(plan.Guid, settingsCache);
                string? originalSettings = ReadComparablePlanSettingsLocked(original.Guid, settingsCache);
                if (candidateSettings == null || originalSettings == null ||
                    !candidateSettings.Equals(originalSettings, StringComparison.Ordinal))
                    continue;

                extras.Add(new ExtraPowerPlan
                {
                    Guid = plan.Guid,
                    Name = plan.Name,
                    IsActive = plan.IsActive,
                    IsDuplicate = true,
                    DuplicateOf = duplicateOf.ToString(),
                });
            }

            var dismissed = settings.DismissedExtraPlanGuids
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool hasExtras = extras.Count > 0;
            return new ExtraPlansReport
            {
                HasExtras = hasExtras,
                ShouldPrompt = hasExtras && extras.Any(extra => !dismissed.Contains(extra.Guid)),
                Keep = keep,
                Extras = extras,
            };
        }

        private string? ReadComparablePlanSettingsLocked(
            string guid,
            Dictionary<string, string?> cache)
        {
            if (cache.TryGetValue(guid, out string? cached)) return cached;

            string? normalized = null;
            try
            {
                string output = owner._runValidatedPowercfgRead($"/qh {guid}");
                if (!string.IsNullOrWhiteSpace(output))
                {
                    string[] lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                        .Select(line => WhitespaceRegex.Replace(line.Trim(), " "))
                        .Where(line => line.Length > 0)
                        .ToArray();
                    int schemeLineIndex = Array.FindIndex(lines,
                        line => line.Contains(guid, StringComparison.OrdinalIgnoreCase));
                    int settingGuidCount = BareGuidRegex.Matches(output)
                        .Select(match => match.Value)
                        .Where(value => !value.Equals(guid, StringComparison.OrdinalIgnoreCase))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count();
                    int settingsStart = schemeLineIndex < 0 ? -1 : Array.FindIndex(
                        lines, schemeLineIndex + 1, line => BareGuidRegex.IsMatch(line));
                    bool hasCurrentIndexes = lines.Length >= 2 &&
                        PowerPlanParameterService.TryParseCurrentIndexes(
                            string.Join('\n', lines.TakeLast(2)), out _, out _);

                    if (settingsStart >= 0 && settingGuidCount >= 4 && hasCurrentIndexes)
                    {
                        // Ignore the scheme header and its optional canonical alias;
                        // subgroup/settings content, including hidden AC/DC values, stays intact.
                        normalized = string.Join('\n', lines.Skip(settingsStart));
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not compare power plan {guid}: {ex.Message}");
            }

            cache[guid] = normalized;
            return normalized;
        }

        internal DeleteExtraPlansResult DeleteExtraPlans(IReadOnlyCollection<string> guids)
        {
            ArgumentNullException.ThrowIfNull(guids);

            var historyRevisions = new List<long>(2);
            DeleteExtraPlansResult result;
            lock (owner._sync)
            {
                owner._installedPlans = null;
                List<string> requested = guids
                    .Select(guid => (guid ?? "").Trim().ToLowerInvariant())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                ExtraPlansReport report = FindExtraPlansLocked();
                var extras = report.Extras.ToDictionary(extra => extra.Guid, StringComparer.OrdinalIgnoreCase);
                var canonicalGuids = new HashSet<string>(
                    [SaverGuid, BalancedGuid, PerformanceGuid],
                    StringComparer.OrdinalIgnoreCase);
                var eligible = requested
                    .Where(guid => extras.ContainsKey(guid) && !canonicalGuids.Contains(guid))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var failed = requested
                    .Where(guid => !eligible.Contains(guid))
                    .ToList();

                string? activeGuid = owner.TryReadActiveGuid();
                if (activeGuid != null && eligible.Contains(activeGuid))
                {
                    // Prefer the main plan the active duplicate was copied from, then Balanced.
                    string? duplicateOf = extras[activeGuid].DuplicateOf;
                    KeptPowerPlan? fallback = report.Keep.FirstOrDefault(kept =>
                        duplicateOf != null && kept.PlanId.Equals(duplicateOf, StringComparison.Ordinal))
                        ?? report.Keep.FirstOrDefault(kept =>
                        kept.PlanId.Equals(PlanId.Balanced.ToString(), StringComparison.Ordinal))
                        ?? report.Keep.FirstOrDefault();

                    bool switched = false;
                    if (fallback != null)
                    {
                        PlanId? fallbackPlanId = Enum.TryParse(fallback.PlanId, out PlanId parsed) ? parsed : null;
                        switched = owner.ApplyPlanLocked(
                            fallback.Guid,
                            fallbackPlanId,
                            new PlanChangeContext(
                                PlanHistoryCategory.Manual,
                                "manual",
                                "extra_plan_cleanup",
                                new Dictionary<string, string>()),
                            reapplyOnly: false,
                            historyRevisions);
                    }

                    if (!switched)
                    {
                        eligible.Remove(activeGuid);
                        if (!failed.Contains(activeGuid, StringComparer.OrdinalIgnoreCase))
                            failed.Add(activeGuid);
                    }
                }

                owner._installedPlans = null;
                foreach (string guid in eligible)
                    owner._runPowercfg($"-delete {guid}");

                var installedAfterDelete = owner.GetInstalledPlansLocked()
                    .Select(plan => plan.Guid)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var deleted = new List<string>();
                foreach (string guid in eligible)
                {
                    if (installedAfterDelete.Contains(guid))
                    {
                        if (!failed.Contains(guid, StringComparer.OrdinalIgnoreCase))
                            failed.Add(guid);
                    }
                    else
                    {
                        deleted.Add(guid);
                    }
                }

                if (deleted.Count > 0)
                {
                    var deletedSet = deleted.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    owner._settings.Update(state =>
                    {
                        foreach (string key in state.PlanGuidMap
                                     .Where(entry => deletedSet.Contains(entry.Value))
                                     .Select(entry => entry.Key)
                                     .ToList())
                        {
                            state.PlanGuidMap.Remove(key);
                        }
                    });
                }

                result = new DeleteExtraPlansResult
                {
                    Success = failed.Count == 0,
                    Deleted = deleted,
                    Failed = failed,
                };
            }

            owner.PublishHistoryChanges(historyRevisions);
            return result;
        }

        internal void DismissExtraPlans(IEnumerable<string> guids)
        {
            ArgumentNullException.ThrowIfNull(guids);
            List<string> normalized = guids
                .Where(guid => !string.IsNullOrWhiteSpace(guid))
                .Select(guid => guid.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (normalized.Count == 0) return;

            owner._settings.Update(state =>
            {
                state.DismissedExtraPlanGuids = state.DismissedExtraPlanGuids
                    .Concat(normalized)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(guid => guid.ToLowerInvariant())
                    .ToList();
            });
        }

        /// <summary>
        /// Restores missing default plans via powercfg -duplicatescheme. Duplicate gets a NEW guid,
        /// which we persist in settings so the switcher targets the right plan.
        /// </summary>
        internal bool RestoreDefaultPlans()
        {
            lock (owner._sync)
            {
                owner._installedPlans = null;
                var plans = owner.GetInstalledPlansLocked(owner._settings.ReadSnapshot.PlanGuidMap);
                var present = plans.Where(p => p.PlanId != null).Select(p => p.PlanId!.Value).ToHashSet();
                var missing = Enum.GetValues<PlanId>().Where(pid => !present.Contains(pid)).ToList();
                var discoveredMappings = new Dictionary<string, string>();
                bool ok = true;
                owner._installedPlans = null;
                foreach (var pid in missing)
                {
                    string canonical = GuidFor(pid);
                    var output = owner._runPowercfg($"-duplicatescheme {canonical}");
                    var m = GuidRegex.Match(output);
                    if (m.Success)
                        discoveredMappings[pid.ToString()] = m.Groups["guid"].Value.ToLowerInvariant();
                    else
                        ok = false;
                }
                if (discoveredMappings.Count > 0)
                {
                    owner._settings.Update(state =>
                    {
                        foreach (var (plan, guid) in discoveredMappings)
                        {
                            state.PlanGuidMap[plan] = guid;
                            state.CreatedPlanGuids.Add(guid);
                        }
                    });
                }
                return ok;
            }
        }
    }
}

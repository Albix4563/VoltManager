using System.Text.RegularExpressions;
using VoltManager.Models;
using VoltManager.Host;

namespace VoltManager.Features.Power;

/// <summary>
/// Reads and writes Windows power-plan settings through powercfg. All reads use
/// GUIDs and locale-independent hexadecimal indexes so localized Windows output
/// does not affect parsing.
/// </summary>
public class PowerPlanParameterService
{
    // Sub-group GUIDs.
    private const string SubDisk       = "0012ee47-9041-4b5d-9b77-535fba8b1442";
    private const string SubSleep      = "238c9fa8-0aad-41ed-83f4-97be242c8f20";
    private const string SubPciExpress = "501a4d13-42af-4429-9fd1-a8218c268e20";
    private const string SubProcessor  = "54533251-82be-4824-96c1-47b60b740d00";
    private const string SubDisplay    = "7516b95f-f776-4464-8c53-06167f40cc99";

    // Standard display/sleep settings.
    private const string SettingDisplayIdle = "3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e";
    private const string SettingDisplayBrightness = "aded5e82-b909-4619-9949-f5d71dac0bcb";
    private const string SettingSleepIdle   = "29f6c1db-86da-48c5-9fdb-f2b67b1f44da";

    // Processor / device settings.
    private const string SettingProcMin        = "893dee8e-2bef-41e0-89c6-b55d0929964c";
    private const string SettingProcMax        = "bc5038f7-23e0-4960-96da-33abaf5935ec";
    private const string SettingBoost          = "be337238-0d82-4146-a960-4f3749d470c7";
    private const string SettingProcessorEpp   = "36687f9e-e3a5-4dbf-b1dc-15eb381c6863";
    private const string SettingCoreParkingMin = "0cc5b647-c1df-4637-891a-dec35c318583";
    private const string SettingPcieLs         = "ee12f906-d277-404b-b6da-e5fa1a576df5";
    private const string SettingDiskIdle       = "6738e2c4-e8a5-4a42-b16a-e040e769756e";
    private const string SettingWakeTimers     = "bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d";

    // powercfg /qh prints several hexadecimal values (min/max/step/current AC/DC).
    // The final two 0x... values are the current AC and DC indexes on every
    // supported locale because the numeric representation itself is invariant.
    private static readonly Regex HexIndexRegex = new(
        @"0x([0-9a-fA-F]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(1));

    private static readonly Regex GuidHeaderRegex = new(
        @"^(?<indent>[ \t]*)[^:\r\n]+:[ \t]*(?<guid>[0-9a-fA-F-]{36})(?=[ \t\r\n]|$)",
        RegexOptions.Compiled | RegexOptions.Multiline,
        TimeSpan.FromSeconds(1));

    private readonly PowerPlanService _power;

    public PowerPlanParameterService(PowerPlanService power)
    {
        _power = power;
    }

    /// <summary>Returns all selectable power plans reported by Windows.</summary>
    public List<PowerPlan> ListPlans() => _power.ListPlans();

    /// <summary>
    /// Reads display-off and system-sleep inactivity timeouts for the selected
    /// plan. Values are seconds; zero means never.
    /// </summary>
    public PowerPlanTimeoutSet GetPlanTimeouts(string? planGuid = null)
    {
        try
        {
            PowerPlan plan = ResolvePlan(planGuid);
            var indexes = ReadPlanIndexes(plan.Guid);
            var display = indexes.GetValueOrDefault(SettingDisplayIdle);
            var displayBrightness = indexes.GetValueOrDefault(SettingDisplayBrightness);
            var sleep = indexes.GetValueOrDefault(SettingSleepIdle);

            if (!display.Supported || !sleep.Supported)
                throw new InvalidOperationException("Windows non ha restituito i timeout del piano selezionato.");

            return new PowerPlanTimeoutSet
            {
                PlanGuid = plan.Guid,
                PlanName = plan.Name,
                DisplayTimeoutAc = Math.Max(0, display.Ac),
                DisplayTimeoutDc = Math.Max(0, display.Dc),
                DisplayBrightnessAc = displayBrightness.Supported
                    ? Clamp(displayBrightness.Ac, 0, 100)
                    : null,
                DisplayBrightnessDc = displayBrightness.Supported
                    ? Clamp(displayBrightness.Dc, 0, 100)
                    : null,
                SleepTimeoutAc = Math.Max(0, sleep.Ac),
                SleepTimeoutDc = Math.Max(0, sleep.Dc),
            };
        }
        catch (Exception ex)
        {
            Logger.Error($"Could not read plan timeouts: {ex.GetType().Name} (0x{ex.HResult:X8})");
            return new PowerPlanTimeoutSet { Error = "read_failed" };
        }
    }

    /// <summary>
    /// Reads advanced parameters for the given plan GUID, or the active plan when
    /// no GUID is supplied. Hidden settings are queried with /qh without changing
    /// their visibility in the Windows Control Panel.
    /// </summary>
    public PlanParameterSet GetPlanParameters(string? planGuid = null)
    {
        try
        {
            PowerPlan plan = ResolvePlan(planGuid);
            var indexes = ReadPlanIndexes(plan.Guid);
            var procMin = indexes.GetValueOrDefault(SettingProcMin);
            var procMax = indexes.GetValueOrDefault(SettingProcMax);
            var boost = indexes.GetValueOrDefault(SettingBoost);
            var pcie = indexes.GetValueOrDefault(SettingPcieLs);
            var epp = indexes.GetValueOrDefault(SettingProcessorEpp);
            var coreParkingMin = indexes.GetValueOrDefault(SettingCoreParkingMin);
            var diskIdle = indexes.GetValueOrDefault(SettingDiskIdle);
            var wakeTimers = indexes.GetValueOrDefault(SettingWakeTimers);

            return new PlanParameterSet
            {
                PlanGuid = plan.Guid,
                PlanName = plan.Name,
                ProcessorMinAc = ClampOrFallback(procMin, true, 5, 0, 100),
                ProcessorMinDc = ClampOrFallback(procMin, false, 5, 0, 100),
                ProcessorMaxAc = ClampOrFallback(procMax, true, 100, 0, 100),
                ProcessorMaxDc = ClampOrFallback(procMax, false, 100, 0, 100),
                BoostModeAc = ClampOrFallback(boost, true, 2, 0, 6),
                BoostModeDc = ClampOrFallback(boost, false, 2, 0, 6),
                PcieLinkStateAc = ClampOrFallback(pcie, true, 0, 0, 2),
                PcieLinkStateDc = ClampOrFallback(pcie, false, 2, 0, 2),
                ProcessorEppAc = ClampOrFallback(epp, true, 50, 0, 100),
                ProcessorEppDc = ClampOrFallback(epp, false, 50, 0, 100),
                ProcessorEppSupported = epp.Supported,
                CoreParkingMinAc = ClampOrFallback(coreParkingMin, true, 10, 0, 100),
                CoreParkingMinDc = ClampOrFallback(coreParkingMin, false, 10, 0, 100),
                CoreParkingSupported = coreParkingMin.Supported,
                DiskIdleAc = diskIdle.Supported ? Math.Max(0, diskIdle.Ac) : 0,
                DiskIdleDc = diskIdle.Supported ? Math.Max(0, diskIdle.Dc) : 0,
                DiskIdleSupported = diskIdle.Supported,
                WakeTimersAc = ClampOrFallback(wakeTimers, true, 2, 0, 2),
                WakeTimersDc = ClampOrFallback(wakeTimers, false, 0, 0, 2),
                WakeTimersSupported = wakeTimers.Supported,
            };
        }
        catch (Exception ex)
        {
            Logger.Error($"Could not read advanced plan parameters: {ex.GetType().Name} (0x{ex.HResult:X8})");
            return new PlanParameterSet { Error = "read_failed" };
        }
    }

    /// <summary>
    /// Writes one setting for both AC and DC. Editing an inactive plan never
    /// activates it; when the target is already active, the plan is re-applied so
    /// Windows picks up the new values immediately.
    /// </summary>
    public bool SetPlanParameter(string planGuid, string settingKey, int acValue, int dcValue)
    {
        try
        {
            string guid = ResolvePlan(planGuid).Guid;
            var spec = ResolveKey(settingKey);
            acValue = Clamp(acValue, spec.Min, spec.Max);
            dcValue = Clamp(dcValue, spec.Min, spec.Max);

            _power.ExecutePowercfg($"/setacvalueindex {guid} {spec.Subgroup} {spec.Setting} {acValue}");
            _power.ExecutePowercfg($"/setdcvalueindex {guid} {spec.Subgroup} {spec.Setting} {dcValue}");

            bool reapplied = _power.ReapplyPlan(guid, new PlanChangeContext(
                PlanHistoryCategory.Manual,
                "advancedParameters",
                "parameters_reapply",
                new Dictionary<string, string> { ["setting"] = settingKey }));

            // Verify instead of assuming that powercfg accepted the setting.
            var updated = QueryIndexes(guid, spec.Subgroup, spec.Setting);
            return reapplied && updated.Supported && updated.Ac == acValue && updated.Dc == dcValue;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryParseCurrentIndexes(string output, out int ac, out int dc)
    {
        ac = 0;
        dc = 0;
        if (string.IsNullOrWhiteSpace(output)) return false;

        try
        {
            var matches = HexIndexRegex.Matches(output);
            if (matches.Count < 2) return false;

            ac = Convert.ToInt32(matches[^2].Groups[1].Value, 16);
            dc = Convert.ToInt32(matches[^1].Groups[1].Value, 16);
            return true;
        }
        catch
        {
            ac = 0;
            dc = 0;
            return false;
        }
    }

    private SettingIndexes QueryIndexes(string planGuid, string subgroup, string setting)
    {
        string output = _power.ExecutePowercfg($"/qh {planGuid} {subgroup} {setting}");
        return TryParseCurrentIndexes(output, out int ac, out int dc)
            ? new SettingIndexes(ac, dc, true)
            : new SettingIndexes(0, 0, false);
    }

    private Dictionary<string, SettingIndexes> ReadPlanIndexes(string guid)
    {
        string output = _power.ExecutePowercfg($"/qh {guid}");
        MatchCollection headers = GuidHeaderRegex.Matches(output);
        var result = new Dictionary<string, SettingIndexes>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < headers.Count; i++)
        {
            Match header = headers[i];
            // Full /qh output indents schemes, subgroups, and settings by 0, 2 and 4 spaces.
            if (header.Groups["indent"].Length != 4) continue;

            int start = output.IndexOf('\n', header.Index + header.Length);
            if (start < 0) continue;
            int end = i + 1 < headers.Count ? headers[i + 1].Index : output.Length;
            int ac = 0, dc = 0, found = 0;
            for (int lineStart = start + 1; lineStart < end;)
            {
                int lineEnd = output.IndexOf('\n', lineStart, end - lineStart);
                if (lineEnd < 0) lineEnd = end;
                var line = output.AsSpan(lineStart, lineEnd - lineStart).TrimEnd();
                lineStart = lineEnd + 1;
                // Possible values and limits are indented two spaces deeper than current indexes.
                if (line.Length <= 4 || !line[..4].SequenceEqual("    ") || char.IsWhiteSpace(line[4])) continue;
                int colon = line.LastIndexOf(':');
                if (colon < 0) continue;
                var value = line[(colon + 1)..].Trim();
                if (!value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                    !int.TryParse(value[2..], System.Globalization.NumberStyles.AllowHexSpecifier,
                        System.Globalization.CultureInfo.InvariantCulture, out int index)) continue;
                ac = dc;
                dc = index;
                found++;
            }

            if (found == 2)
                result[header.Groups["guid"].Value] = new SettingIndexes(ac, dc, true);
        }
        return result;
    }

    private PowerPlan ResolvePlan(string? requested)
    {
        bool useActive = string.IsNullOrWhiteSpace(requested);
        if (!useActive && !Guid.TryParse(requested, out _))
            throw new ArgumentException("GUID piano energetico non valido.");

        List<PowerPlan> plans = _power.ListPlans();
        string guid = useActive
            ? plans.Find(static plan => plan.IsActive)?.Guid ?? PowerPlanService.BalancedGuid
            : Guid.Parse(requested!).ToString("D");
        PowerPlan? plan = plans.Find(candidate => candidate.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase));
        if (plan == null && !useActive)
            throw new ArgumentException("Il piano energetico selezionato non esiste più.");
        return plan is { Name.Length: > 0 } ? plan : new PowerPlan { Guid = guid, Name = guid };
    }

    private static SettingSpec ResolveKey(string key) => key switch
    {
        "displayTimeout" => new(SubDisplay, SettingDisplayIdle, 0, int.MaxValue),
        "displayBrightness" => new(SubDisplay, SettingDisplayBrightness, 0, 100),
        "sleepTimeout" => new(SubSleep, SettingSleepIdle, 0, int.MaxValue),
        "processorMin" => new(SubProcessor, SettingProcMin, 0, 100),
        "processorMax" => new(SubProcessor, SettingProcMax, 0, 100),
        "boostMode" => new(SubProcessor, SettingBoost, 0, 6),
        "processorEpp" => new(SubProcessor, SettingProcessorEpp, 0, 100),
        "coreParkingMin" => new(SubProcessor, SettingCoreParkingMin, 0, 100),
        "pcieLinkState" => new(SubPciExpress, SettingPcieLs, 0, 2),
        "diskIdle" => new(SubDisk, SettingDiskIdle, 0, int.MaxValue),
        "wakeTimers" => new(SubSleep, SettingWakeTimers, 0, 2),
        _ => throw new ArgumentException($"Parametro sconosciuto: {key}"),
    };

    private static int ClampOrFallback(SettingIndexes indexes, bool ac, int fallback, int min, int max)
        => indexes.Supported ? Clamp(ac ? indexes.Ac : indexes.Dc, min, max) : fallback;

    private static int Clamp(int value, int min, int max)
        => value < min ? min : value > max ? max : value;

    private readonly record struct SettingIndexes(int Ac, int Dc, bool Supported);
    private readonly record struct SettingSpec(string Subgroup, string Setting, int Min, int Max);
}

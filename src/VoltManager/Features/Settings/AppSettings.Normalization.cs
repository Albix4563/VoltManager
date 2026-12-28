using System.IO;
using VoltManager.Localization;
using VoltManager.Services;

namespace VoltManager.Models;

public partial class AppSettings
{
    internal AppSettings Normalize()
    {
        AppSettings settings = this;
        if (settings.Rules == null || IsOldDefaultRules(settings.Rules))
            settings.Rules = AppSettings.DefaultRules();

        settings.AutoShutdown ??= new AutoShutdownSettings();
        settings.AutoUpdates ??= new AutoUpdateSettings();
        settings.HeavyAppDetection ??= new HeavyAppDetectionSettings();
        settings.AppPowerProfiles ??= new AppPowerProfileSettings();
        settings.KeepAwake ??= new KeepAwakeSettings();
        settings.PowerSourcePlan ??= new PowerSourcePlanSettings();
        settings.GlobalHotkeys ??= new GlobalHotkeySettings();
        settings.IdlePowerGuard ??= new IdlePowerGuardSettings();
        settings.CpuAutomation ??= new CpuAutomationSettings();
        settings.Widgets ??= new WidgetSettings();
        settings.Launcher ??= new LauncherSettings();
        settings.PlanGuidMap ??= new Dictionary<string, string>();
        settings.DismissedExtraPlanGuids = (settings.DismissedExtraPlanGuids ?? new List<string>())
            .Where(guid => !string.IsNullOrWhiteSpace(guid))
            .Select(guid => guid.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        NormalizeScheduledPowerAction(settings.AutoShutdown);
        NormalizeAutoUpdateSettings(settings.AutoUpdates);
        NormalizeHeavyAppDetectionSettings(settings.HeavyAppDetection);
        NormalizeAppPowerProfileSettings(settings.AppPowerProfiles);
        NormalizeKeepAwakeSettings(settings.KeepAwake);
        NormalizePowerSourcePlanSettings(settings.PowerSourcePlan);
        NormalizeGlobalHotkeySettings(settings.GlobalHotkeys);
        NormalizeIdlePowerGuardSettings(settings.IdlePowerGuard);
        NormalizeCpuAutomationSettings(settings.CpuAutomation);
        NormalizeWidgetSettings(settings.Widgets);
        settings.Launcher.Normalize();
        NormalizeThemeColor(settings);
        NormalizeLanguage(settings);
        NormalizeFont(settings);
        NormalizeAnimationLevel(settings);

        // Migrate the legacy repository name and reject arbitrary update sources.
        if (string.Equals(settings.UpdateRepo, "Albix4563/power_efficency", StringComparison.OrdinalIgnoreCase))
        {
            settings.UpdateRepo = AppSettings.DefaultUpdateRepo;
        }
        else if (!string.Equals(settings.UpdateRepo, AppSettings.DefaultUpdateRepo, StringComparison.OrdinalIgnoreCase))
        {
            Logger.Warn($"Repository aggiornamenti non consentito '{settings.UpdateRepo}'; ripristino {AppSettings.DefaultUpdateRepo}.");
            settings.UpdateRepo = AppSettings.DefaultUpdateRepo;
        }
        else
        {
            settings.UpdateRepo = AppSettings.DefaultUpdateRepo;
        }

        return settings;
    }

    private static void NormalizeThemeColor(AppSettings settings)
    {
        settings.ThemeColor = settings.ThemeColor.Normalize();
        settings.CustomThemeColor = ThemeService.TryNormalizeCustomColor(settings.CustomThemeColor, out string normalized)
            ? normalized
            : null;
    }

    private static void NormalizeFont(AppSettings settings)
    {
        settings.Font = settings.Font?.Trim().ToLowerInvariant() switch
        {
            "segoe-ui" => "segoe-ui",
            "arial" => "arial",
            "calibri" => "calibri",
            "verdana" => "verdana",
            "tahoma" => "tahoma",
            "trebuchet-ms" => "trebuchet-ms",
            "georgia" => "georgia",
            "times-new-roman" => "times-new-roman",
            "consolas" => "consolas",
            _ => "inter",
        };
    }

    private static void NormalizeAnimationLevel(AppSettings settings)
    {
        settings.AnimationLevel = settings.AnimationLevel?.Trim().ToLowerInvariant() switch
        {
            "low" => "low",
            "medium" => "medium",
            "high" => "high",
            "auto" => "auto",
            _ => "auto",
        };
    }

    private static void NormalizeLanguage(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Language))
        {
            // Empty = migration state; don't force a default yet.
            return;
        }
        var normalized = LanguageResolver.Normalize(settings.Language);
        if (string.IsNullOrEmpty(normalized))
        {
            Logger.Warn("Unsupported language in settings: '" + settings.Language + "'; clearing for migration.");
            settings.Language = "";
            return;
        }
        settings.Language = normalized;
    }

    private static void NormalizeScheduledPowerAction(AutoShutdownSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Time))
            settings.Time = "23:00";

        // Migrate legacy string action to enum (backwards compat).
        if (!string.IsNullOrWhiteSpace(settings.ActionLegacy))
        {
            settings.Action = NormalizePowerActionEnum(settings.ActionLegacy);
            settings.ActionLegacy = null;
        }

        // Legacy Action property used string values; normalize.
        if (!Enum.IsDefined(settings.Action))
        {
            // If Action deserialized as 0=Shutdown but was never set, try legacy value.
            settings.Action = ScheduledPowerActionType.Shutdown;
        }

        // Sanity: disable invalid relative schedules.
        if (settings.Mode == ScheduledPowerMode.Relative)
        {
            if (settings.ExecuteAtUtc == null)
            {
                settings.Mode = ScheduledPowerMode.Daily;
                settings.Enabled = false;
                settings.ExecuteAtUtc = null;
                settings.DelayMinutes = null;
                settings.CreatedAtUtc = null;
            }
        }

        if (settings.DelayMinutes.HasValue)
            settings.DelayMinutes = Math.Max(1, settings.DelayMinutes.Value);
    }

    internal static ScheduledPowerActionType NormalizePowerActionEnum(string? action) => action switch
    {
        "restart" => ScheduledPowerActionType.Restart,
        "sleep" => ScheduledPowerActionType.Sleep,
        _ => ScheduledPowerActionType.Shutdown,
    };

    private static void NormalizeAutoUpdateSettings(AutoUpdateSettings settings)
    {
        if (settings.IntervalMinutes < 5)
            settings.IntervalMinutes = 30;
        else if (settings.IntervalMinutes > 1440)
            settings.IntervalMinutes = 1440;

        if (!string.IsNullOrWhiteSpace(settings.SkippedVersion))
            settings.SkippedVersion = settings.SkippedVersion.Trim().TrimStart('v', 'V');

        settings.UpdateChannel = settings.UpdateChannel switch
        {
            "stable" or "preview" or "dev" => settings.UpdateChannel,
            _ => "stable",
        };
    }

    internal static void NormalizeHeavyAppDetectionSettings(HeavyAppDetectionSettings settings)
    {
        settings.MinWorkingSetMb = Math.Clamp(settings.MinWorkingSetMb, 256, 8192);

        if (!settings.UseWindowsGpuPreferences && !settings.UseGameInstallHeuristics && !settings.UseResourceHeuristics)
            settings.UseWindowsGpuPreferences = true;

        settings.AlwaysGamePaths = NormalizeUserPathList(settings.AlwaysGamePaths);
        settings.NeverGamePaths = NormalizeUserPathList(settings.NeverGamePaths);
        settings.PriorityApplicationPaths = NormalizeExecutablePathList(settings.PriorityApplicationPaths);
    }

    // Hand-edited lists: drop blanks, dedupe case-insensitively, and cap so a runaway
    // config cannot turn every classification into a linear scan of thousands of entries.
    private const int MaxUserPathEntries = 200;

    private static List<string> NormalizeUserPathList(List<string>? paths)
    {
        var normalized = new List<string>();
        if (paths == null) return normalized;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? entry in paths)
        {
            string value = Environment.ExpandEnvironmentVariables(entry ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (!seen.Add(value)) continue;

            normalized.Add(value);
            if (normalized.Count >= MaxUserPathEntries) break;
        }

        return normalized;
    }

    private static List<string> NormalizeExecutablePathList(List<string>? paths)
    {
        var normalized = new List<string>();
        if (paths == null) return normalized;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? entry in paths)
        {
            string value = Environment.ExpandEnvironmentVariables(entry ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value)) continue;
            try { value = Path.GetFullPath(value); }
            catch { continue; }
            if (!string.Equals(Path.GetExtension(value), ".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(value)) continue;
            normalized.Add(value);
            if (normalized.Count >= MaxUserPathEntries) break;
        }
        return normalized;
    }

    private static void NormalizeAppPowerProfileSettings(AppPowerProfileSettings settings)
    {
        settings.Rules ??= new List<AppPowerProfileRule>();

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<AppPowerProfileRule>();
        foreach (var rule in settings.Rules)
        {
            if (rule == null) continue;

            rule.Path = Environment.ExpandEnvironmentVariables(rule.Path ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(rule.Path)) continue;
            if (!seenPaths.Add(rule.Path)) continue;

            if (string.IsNullOrWhiteSpace(rule.Id))
                rule.Id = Guid.NewGuid().ToString("N");

            if (string.IsNullOrWhiteSpace(rule.Name))
                rule.Name = Path.GetFileNameWithoutExtension(rule.Path);

            if (!Enum.IsDefined(rule.TargetPlan))
                rule.TargetPlan = PlanId.Performance;

            normalized.Add(rule);
        }

        settings.Rules = normalized;
    }

    private static void NormalizeKeepAwakeSettings(KeepAwakeSettings settings)
    {
        // Optional safety caps (battery auto-off + max duration) live on KeepAwakeSettings.
        settings.Normalize();
    }

    private static void NormalizePowerSourcePlanSettings(PowerSourcePlanSettings settings)
    {
        if (!Enum.IsDefined(settings.PluggedPlan))
            settings.PluggedPlan = PlanId.Performance;

        settings.LowBatteryThresholdPercent = Math.Clamp(settings.LowBatteryThresholdPercent, 5, 50);

        settings.UnpluggedMode = "previous";
    }

    private static void NormalizeGlobalHotkeySettings(GlobalHotkeySettings settings)
    {
        settings.PowerSaver = NormalizeHotkey(settings.PowerSaver, "Ctrl+Alt+1");
        settings.Balanced = NormalizeHotkey(settings.Balanced, "Ctrl+Alt+2");
        settings.Performance = NormalizeHotkey(settings.Performance, "Ctrl+Alt+3");
        settings.Auto = NormalizeHotkey(settings.Auto, "Ctrl+Alt+0");
        settings.KeepAwakeToggle = NormalizeHotkey(settings.KeepAwakeToggle, "Ctrl+Alt+K");
    }

    private static string NormalizeHotkey(string? value, string fallback)
    {
        value = value?.Trim();
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }


    private static void NormalizeIdlePowerGuardSettings(IdlePowerGuardSettings settings) => settings.Normalize();

    private static void NormalizeCpuAutomationSettings(CpuAutomationSettings settings) => settings.Normalize();

    private static void NormalizeWidgetSettings(WidgetSettings settings) => settings.Normalize();

    private static bool IsOldDefaultRules(List<AutomationRule>? rules)
    {
        if (rules == null || rules.Count != 3) return false;

        AutomationRule? saver = null;
        AutomationRule? balanced = null;
        AutomationRule? performance = null;

        foreach (var r in rules)
        {
            if (r.Id == "saver") saver = r;
            else if (r.Id == "balanced") balanced = r;
            else if (r.Id == "performance") performance = r;
        }

        // La migrazione deve riconoscere solo i valori originali, senza arrotondare regole personalizzate.
        return saver is { Enabled: true, Comparison: "lt", ThresholdPct: 10, DurationMinutes: 1, TargetPlan: PlanId.PowerSaver }
            && balanced is { Enabled: true, Comparison: "gt", ThresholdPct: 10, DurationMinutes: 1, TargetPlan: PlanId.Balanced }
            && performance is { Enabled: true, Comparison: "gt", ThresholdPct: 50, DurationMinutes: 1, TargetPlan: PlanId.Performance };
    }
}

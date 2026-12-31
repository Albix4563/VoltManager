using System.IO;
using System.Text.Json;
using VoltManager.Localization;
using VoltManager.Models;

namespace VoltManager.Features.Settings;

internal sealed class SettingsImportBackupException(Exception inner)
    : IOException("Could not save pre-import settings backup.", inner);

internal static class SettingsImport
{
    internal static AppSettings Parse(string json, string invalidBackupMessage)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (!IsVoltManagerSettings(root))
                throw new ArgumentException(invalidBackupMessage);

            return root.Deserialize<AppSettings>(SettingsStore.JsonOptions)
                ?? throw new ArgumentException(invalidBackupMessage);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException(invalidBackupMessage, ex);
        }
    }

    private static bool IsVoltManagerSettings(JsonElement root)
    {
        // Old exports are unversioned. Identify a complete-enough VoltManager shape
        // without relying on filename, language defaults or newer optional fields.
        if (root.ValueKind != JsonValueKind.Object ||
            !HasBoolean(root, "masterAutomationEnabled") ||
            !root.TryGetProperty("rules", out var rules) || rules.ValueKind != JsonValueKind.Array ||
            rules.EnumerateArray().Any(rule => rule.ValueKind != JsonValueKind.Object))
            return false;

        bool knownRepository = root.TryGetProperty("updateRepo", out var repo) &&
            repo.ValueKind == JsonValueKind.String &&
            (string.Equals(repo.GetString(), AppSettings.DefaultUpdateRepo, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(repo.GetString(), "Albix4563/power_efficency", StringComparison.OrdinalIgnoreCase));

        return knownRepository || HasEnabledSection(root, "autoShutdown") || HasEnabledSection(root, "powerSourcePlan");
    }

    private static bool HasEnabledSection(JsonElement root, string name)
        => root.TryGetProperty(name, out var section) && section.ValueKind == JsonValueKind.Object &&
           HasBoolean(section, "enabled");

    private static bool HasBoolean(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False;

    internal static void PreserveRuntimeOwnedSettings(AppSettings settings, AppSettings current)
    {
        settings.PlanGuidMap = current.PlanGuidMap;
        settings.CreatedPlanGuids = current.CreatedPlanGuids;
        settings.DismissedExtraPlanGuids = current.DismissedExtraPlanGuids;
        settings.Override = current.Override;
        settings.AutostartTaskSchemaVersion = current.AutostartTaskSchemaVersion;
        // Preserve authoritative non-UI state owned by dedicated RPC handlers.
        settings.AutoShutdown ??= new AutoShutdownSettings();
        settings.AutoUpdates ??= new AutoUpdateSettings();
        settings.HeavyAppDetection ??= new HeavyAppDetectionSettings();
        settings.AppPowerProfiles ??= new AppPowerProfileSettings();
        settings.CpuAutomation ??= new CpuAutomationSettings();
        current.AutoShutdown ??= new AutoShutdownSettings();
        current.AutoUpdates ??= new AutoUpdateSettings();
        settings.AutoShutdown = current.AutoShutdown;
        settings.AutoUpdates.SnoozedUntilUtc = current.AutoUpdates.SnoozedUntilUtc;
        settings.AutoUpdates.SkippedVersion = current.AutoUpdates.SkippedVersion;
        if (string.IsNullOrWhiteSpace(settings.Language) || !LanguageResolver.IsSupported(settings.Language))
            settings.Language = current.Language ?? "";
        else
            settings.Language = LanguageResolver.Normalize(settings.Language);
    }
}

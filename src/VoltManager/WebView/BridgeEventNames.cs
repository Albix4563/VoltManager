namespace VoltManager.WebView;

public static class BridgeEventNames
{
    public const string ActivePlanChanged = "activePlanChanged";
    public const string ActivePlanReasonChanged = "activePlanReasonChanged";
    public const string AppPowerProfileActivityChanged = "appPowerProfileActivityChanged";
    public const string AppUpdated = "appUpdated";
    public const string AutomationStateChanged = "automationStateChanged";
    public const string FontChanged = "fontChanged";
    public const string GamingModeChanged = "gamingModeChanged";
    public const string GlobalHotkeysChanged = "globalHotkeysChanged";
    public const string HeavyAppActivityChanged = "heavyAppActivityChanged";
    public const string KeepAwakeChanged = "keepAwakeChanged";
    public const string LanguageChanged = "languageChanged";
    public const string ManualOverrideChanged = "manualOverrideChanged";
    public const string Metrics = "metrics";
    public const string PlanHistoryChanged = "planHistoryChanged";
    public const string PowerPlanConflictDetected = "powerPlanConflictDetected";
    public const string PowerSourcePlanChanged = "powerSourcePlanChanged";
    public const string ResourceProfileChanged = "resourceProfileChanged";
    public const string ScheduledPowerActionChanged = "scheduledPowerActionChanged";
    public const string ThemeChanged = "themeChanged";
    public const string UpdateAvailable = "updateAvailable";
    public const string UpdateDownloadProgress = "updateDownloadProgress";

    public static IReadOnlyCollection<string> All { get; } = Array.AsReadOnly(new[]
    {
        ActivePlanChanged, ActivePlanReasonChanged, AppPowerProfileActivityChanged, AppUpdated,
        AutomationStateChanged, FontChanged, GamingModeChanged,
        GlobalHotkeysChanged, HeavyAppActivityChanged, KeepAwakeChanged,
        LanguageChanged, ManualOverrideChanged, Metrics, PlanHistoryChanged,
        PowerPlanConflictDetected, PowerSourcePlanChanged, ResourceProfileChanged,
        ScheduledPowerActionChanged, ThemeChanged,
        UpdateAvailable, UpdateDownloadProgress,
    });
}

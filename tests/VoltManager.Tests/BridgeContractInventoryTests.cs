
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.SystemTools;
using VoltManager.Features.Updates;
using VoltManager.WebView;

namespace VoltManager.Tests;

public sealed class BridgeContractInventoryTests
{
    [Fact]
    public void RpcHandlers_RegisterExactPublicContract()
    {
        string[] expected =
        [
            "getSystemInfo", "getBatteryHealth", "getBatteryPower", "getBatteryHistory",
            "getDisplayBrightness", "setDisplayBrightness",
            "checkDefaultPlans", "associateDefaultPlans", "restoreDefaultPlans",
            "findExtraPlans", "deleteExtraPlans", "dismissExtraPlans",
            "getActivePlan", "getActivePlanReason", "getPlanHistory", "clearPlanHistory",
            "listPowerPlans", "getKeepAwakeState", "setKeepAwake", "setKeepAwakeSafety",
            "getCpuAutomationState", "setManualOverride", "clearManualOverride", "getGamingMode",
            "setGamingMode", "getSettings", "previewThemeColor", "setThemeColor", "saveSettings", "setLanguage",
            "setStartWithWindows", "setStartMaximized", "setCloseToTray", "setAutoUpdateChecks", "setSilentAutoUpdates",
            "setUpdateChannel", "snoozeUpdate", "skipUpdateVersion", "getHeavyAppStatus",
            "refreshHeavyAppDetection", "getAppPowerProfileStatus", "getPowerSourcePlanState",
            "setPowerSourcePlanSwitch",
            "pickAppPowerProfileExecutable", "getTopProcesses",
            "checkForUpdates", "getReleaseHistory", "downloadUpdate",
            "logError", "openExternal", "exitApp", "minimizeToTray", "getScheduledPowerAction",
            "executePowerAction", "schedulePowerAction", "cancelScheduledPowerAction",
            "getPlanTimeouts", "getPlanParameters", "setPlanParameter",
            "exportSettings", "exportBatteryHistory", "openLogFolder", "exportDiagnostics",
            "importSettings",
            "showMainWindow",
        ];

        string[] actual =
        [
            .. SettingsRpcHandler.MethodNames,
            .. EnergyRpcHandler.MethodNames,
            .. MonitoringRpcHandler.MethodNames,
            .. UpdateRpcHandler.MethodNames,
            .. ApplicationRpcHandler.MethodNames,
        ];

        Assert.Equal(65, actual.Length);
        Assert.Equal(actual.Length, actual.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Events_ExposeExactPublicContract()
    {
        string[] expected =
        [
            "activePlanChanged", "activePlanReasonChanged", "appPowerProfileActivityChanged",
            "appUpdated", "automationStateChanged", "fontChanged",
            "gamingModeChanged", "globalHotkeysChanged", "heavyAppActivityChanged",
            "keepAwakeChanged", "languageChanged", "manualOverrideChanged",
            "metrics", "planHistoryChanged", "powerPlanConflictDetected", "powerSourcePlanChanged",
            "resourceProfileChanged", "scheduledPowerActionChanged",
            "themeChanged", "updateAvailable", "updateDownloadProgress",
        ];

        Assert.Equal(21, BridgeEventNames.All.Count);
        Assert.Equal(expected.Order(StringComparer.Ordinal), BridgeEventNames.All.Order(StringComparer.Ordinal));
    }
}

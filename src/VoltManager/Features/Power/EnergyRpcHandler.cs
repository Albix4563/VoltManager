using VoltManager.Localization;
using VoltManager.Features.Settings;
using VoltManager.WebView.Rpc;

namespace VoltManager.Features.Power;

internal static class EnergyRpcHandler
{
    private static readonly string[] MethodsByGroup =
    [
        .. BatteryAndBrightnessRpcHandler.RegisteredMethods,
        .. PowerPlanRpcHandler.RegisteredMethods,
        .. PowerAutomationRpcHandler.RegisteredMethods,
        .. ScheduledPowerRpcHandler.RegisteredMethods,
        .. PowerPlanParameterRpcHandler.RegisteredMethods,
    ];

    public static IReadOnlyCollection<string> MethodNames => MethodsByGroup;

    internal static IReadOnlyCollection<IBridgeRpcHandler> CreateHandlers(
        SettingsService settings, LocalizationService loc, EnergyRpcActions actions, IBridgeFileDialogService dialogs) =>
    [
        new BatteryAndBrightnessRpcHandler(actions, loc, dialogs),
        new PowerPlanRpcHandler(actions),
        new PowerAutomationRpcHandler(actions, settings, loc),
        new ScheduledPowerRpcHandler(actions),
        new PowerPlanParameterRpcHandler(actions, loc),
    ];
}

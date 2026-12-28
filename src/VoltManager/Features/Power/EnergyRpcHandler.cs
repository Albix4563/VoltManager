using System.Text.Json;
using VoltManager.Localization;
using VoltManager.Features.Settings;
using VoltManager.WebView.Rpc;

namespace VoltManager.Features.Power;

public sealed class EnergyRpcHandler : IBridgeRpcHandler
{
    private static readonly string[] MethodsByGroup =
    [
        .. BatteryAndBrightnessRpcHandler.RegisteredMethods,
        .. PowerPlanRpcHandler.RegisteredMethods,
        .. PowerAutomationRpcHandler.RegisteredMethods,
        .. ScheduledPowerRpcHandler.RegisteredMethods,
        .. PowerPlanParameterRpcHandler.RegisteredMethods,
    ];

    private readonly Dictionary<string, IBridgeRpcHandler> _handlers;

    public EnergyRpcHandler(SettingsService settings, LocalizationService loc, EnergyRpcActions actions, IBridgeFileDialogService dialogs)
    {
        _handlers = CreateHandlers(settings, loc, actions, dialogs)
            .SelectMany(handler => handler.Methods.Select(method => (method, handler)))
            .ToDictionary(item => item.method, item => item.handler, StringComparer.Ordinal);
    }

    public static IReadOnlyCollection<string> MethodNames => MethodsByGroup;
    public IReadOnlyCollection<string> Methods => MethodNames;

    public Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
        => _handlers.TryGetValue(method, out var handler)
            ? handler.HandleAsync(method, payload, cancellationToken)
            : Task.FromException<object?>(new ArgumentException($"Handler cannot process RPC method '{method}'."));

    internal static IReadOnlyCollection<IBridgeRpcHandler> CreateHandlers(
        SettingsService settings, LocalizationService loc, EnergyRpcActions actions, IBridgeFileDialogService dialogs) =>
    [
        new BatteryAndBrightnessRpcHandler(actions, loc, dialogs),
        new PowerPlanRpcHandler(actions),
        new PowerAutomationRpcHandler(actions, settings, loc),
        new ScheduledPowerRpcHandler(actions, loc),
        new PowerPlanParameterRpcHandler(actions, loc),
    ];
}

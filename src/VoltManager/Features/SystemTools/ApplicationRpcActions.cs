namespace VoltManager.Features.SystemTools;

public sealed record ApplicationRpcActions(
    Func<object> GetGamingMode,
    Func<bool, Task<object?>>? SetGamingMode,
    Action<string> LogError,
    Action<string> OpenExternal,
    Action RequestExit,
    Action RequestMinimize,
    Action ShowMainWindow);

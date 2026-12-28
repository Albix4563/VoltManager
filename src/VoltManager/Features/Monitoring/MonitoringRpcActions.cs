namespace VoltManager.Features.Monitoring;

public sealed record MonitoringRpcActions(
    Func<object> GetSystemInfo,
    Func<object> GetHeavyAppStatus,
    Func<object> RefreshHeavyAppDetection,
    Func<object> GetAppPowerProfileStatus,
    Func<CancellationToken, Task<string?>> PickAppPowerProfileExecutable,
    Func<int, object> GetTopProcesses,
    Func<(bool success, string? path, string? error)> OpenLogFolder,
    Func<string> BuildDiagnosticsReport,
    Func<DateTime> LocalNow);

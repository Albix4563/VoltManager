using VoltManager.Models;

namespace VoltManager.Features.Updates;

public sealed record UpdateRpcActions(
    Func<Task<UpdateInfo>> CheckForUpdates,
    Func<Task<ReleaseHistory>> GetReleaseHistory,
    Func<string, bool> IsDownloadUrlAllowed,
    Func<string, CancellationToken, Task<VerifiedUpdateDownload>> DownloadUpdate,
    Func<bool> IsHeavyAppSessionActive,
    Func<IReadOnlyList<string>> GetHeavyAppNames,
    Action<string> DeferUpdateUntilGameEnds,
    Func<VerifiedUpdateDownload, string, CancellationToken, Task> LaunchInstaller,
    Action RequestExit);

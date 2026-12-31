using System.Text.Json;
using VoltManager.Localization;
using VoltManager.Features.Settings;
using VoltManager.Host;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Features.Updates;

public sealed class UpdateRpcHandler : IBridgeRpcHandler
{
    private readonly SemaphoreSlim _installGate = new(1, 1);
    private static readonly string[] RegisteredMethods =
    [
        "checkForUpdates", "getReleaseHistory", "downloadUpdate",
        "setAutoUpdateChecks", "setSilentAutoUpdates", "setUpdateChannel", "snoozeUpdate", "skipUpdateVersion",
    ];
    private static readonly string[] TransferMethods = ["checkForUpdates", "getReleaseHistory", "downloadUpdate"];

    private readonly LocalizationService _loc;
    private readonly UpdateRpcActions _actions;
    private readonly CancellationToken? _dashboardShutdown;
    private readonly SettingsService? _settings;

    public UpdateRpcHandler(LocalizationService loc, UpdateRpcActions actions)
        : this(loc, actions, null) { }

    internal UpdateRpcHandler(LocalizationService loc, UpdateRpcActions actions, CancellationToken? dashboardShutdown, SettingsService? settings = null)
    {
        _dashboardShutdown = dashboardShutdown;
        _settings = settings;
        _loc = loc;
        _actions = actions;
    }

    public static IReadOnlyCollection<string> MethodNames => RegisteredMethods;
    public IReadOnlyCollection<string> Methods => _settings == null ? TransferMethods : MethodNames;

    public async Task<object?> HandleAsync(string method, JsonElement payload, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return method switch
        {
            // The dashboard renders selected-language copy from these typed results.
            // Do not forward the service's freeform status text or mutate its cached offer.
            "checkForUpdates" => (await _actions.CheckForUpdates()) with { Message = null },
            "getReleaseHistory" => (await _actions.GetReleaseHistory()) with { Message = null },
            "downloadUpdate" => await DownloadUpdateAsync(
                BridgePayload.RequiredString(payload, "url", BridgeRpc.ErrorCode.UpdateMissingUrl),
                cancellationToken),
            _ => HandlePreference(method, payload),
        };
    }

    private object HandlePreference(string method, JsonElement payload)
    {
        SettingsService settings = _settings
            ?? throw new ArgumentException($"Handler cannot process RPC method '{method}'.");
        switch (method)
        {
            case "setAutoUpdateChecks":
            {
                bool enable = BridgePayload.RequiredBoolean(payload, "enabled", BridgeRpc.ErrorCode.InvalidRequest);
                settings.Update(state =>
                {
                    state.AutoUpdates.Enabled = enable;
                    if (enable)
                        state.AutoUpdates.SnoozedUntilUtc = null;
                });
                return new { success = true, autoUpdates = settings.ReadSnapshot.AutoUpdates.DeepClone() };
            }

            case "setSilentAutoUpdates":
            {
                bool enable = BridgePayload.RequiredBoolean(payload, "enabled", BridgeRpc.ErrorCode.InvalidRequest);
                settings.Update(state => state.AutoUpdates.SilentInstallEnabled = enable);
                return new { success = true, autoUpdates = settings.ReadSnapshot.AutoUpdates.DeepClone() };
            }

            case "setUpdateChannel":
            {
                string channel = BridgePayload.RequiredString(payload, "channel", BridgeRpc.ErrorCode.InvalidRequest);
                settings.Update(state => state.AutoUpdates.UpdateChannel = channel);
                return new { success = true, autoUpdates = settings.ReadSnapshot.AutoUpdates.DeepClone() };
            }

            case "snoozeUpdate":
            {
                int minutes = BridgePayload.OptionalInt32(payload, "minutes", 30);
                minutes = UpdateSchedulePolicy.NormalizeSnoozeMinutes(minutes);
                DateTime snoozedUntilUtc = DateTime.UtcNow.AddMinutes(minutes);
                settings.Update(state => state.AutoUpdates.SnoozedUntilUtc = snoozedUntilUtc);
                return new { success = true, snoozedUntilUtc = settings.ReadSnapshot.AutoUpdates.SnoozedUntilUtc };
            }

            case "skipUpdateVersion":
            {
                string version = BridgePayload.RequiredString(
                    payload, "version", BridgeRpc.ErrorCode.MissingUpdateVersion)
                    .Trim().TrimStart('v', 'V').Trim();
                if (version.Length == 0)
                    throw BridgeRpc.WithPublicError(new ArgumentException("No version after normalization."),
                        BridgeRpc.ErrorCode.MissingUpdateVersion);
                settings.Update(state =>
                {
                    state.AutoUpdates.SkippedVersion = version;
                    state.AutoUpdates.SnoozedUntilUtc = null;
                });
                return new { success = true, skippedVersion = version };
            }

            default:
                throw new ArgumentException($"Handler cannot process RPC method '{method}'.");
        }
    }

    private async Task<object> DownloadUpdateAsync(string url, CancellationToken cancellationToken)
    {
        if (!_actions.IsDownloadUrlAllowed(url))
            throw BridgeRpc.WithPublicError(new InvalidOperationException("Unrecognized update URL."),
                BridgeRpc.ErrorCode.UpdateOfferExpired);

        cancellationToken.ThrowIfCancellationRequested();
        if (_dashboardShutdown is not { } shutdown)
            return await InstallKnownUpdateAsync(url, cancellationToken);

        // The dashboard may go away; only its reply belongs to that surface.
        // The validated install and its gate belong to the surviving tray window.
        Task<object> install = InstallKnownUpdateAsync(url, shutdown);
        try { return await install.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = ObserveDetachedInstallAsync(install, shutdown);
            throw;
        }
    }

    private static async Task ObserveDetachedInstallAsync(Task<object> install, CancellationToken shutdown)
    {
        try { await install.ConfigureAwait(false); }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { /* app shutdown */ }
        catch (Exception ex) { Logger.Error(BridgeRpc.FormatDiagnostic("Manual update failed after dashboard closed", ex)); }
    }

    private async Task<object> InstallKnownUpdateAsync(string url, CancellationToken cancellationToken)
    {
        // A second RPC must never start another installer while the first one awaits readiness.
        if (!await _installGate.WaitAsync(0, cancellationToken))
            throw BridgeRpc.WithPublicError(new InvalidOperationException("Manual update gate is busy."),
                BridgeRpc.ErrorCode.UpdateBusy);
        bool committed = false;
        try
        {
            if (_actions.IsHeavyAppSessionActive())
                return Deferred(url);

            using VerifiedUpdateDownload download = await _actions.DownloadUpdate(url, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_actions.IsHeavyAppSessionActive())
                return Deferred(url);

            await _actions.LaunchInstaller(
                download,
                $"/update --pid {Environment.ProcessId} --lang {_loc.CurrentLanguage}",
                cancellationToken);
            // The launcher has received Accepted. RPC cancellation can no longer
            // unwind the handoff: Setup is now waiting for the host to shut down.
            committed = true;
            _actions.RequestExit();
            return new { success = true };
        }
        catch (UpdateRequiresManualDownloadException ex) when (ex.Url == url)
        {
            // The input was authorized by the release cache. This is a new offer,
            // not a verified installation or a successful handoff.
            return new { success = false, manual = true, url, downloadKind = "manualInstaller", message = _loc.T("UpdatePrompt_ManualInstallerNotice") };
        }
        finally
        {
            // A committed window-owned handoff is terminal, even before queued exit runs.
            if (!committed || !_dashboardShutdown.HasValue)
                _installGate.Release();
        }
    }

    private object Deferred(string url)
    {
        _actions.DeferUpdateUntilGameEnds(url);
        return new
        {
            success = false,
            deferred = true,
            reason = "heavyAppActive",
            message = _loc.T("Dialog_UpdateDeferredGame"),
        };
    }
}

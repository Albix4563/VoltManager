using System;
using System.Threading;
using System.Threading.Tasks;

namespace VoltManager.Setup.Engine
{
    /// <summary>
    /// Prepares an in-app update before delegating the actual payload replacement
    /// to <see cref="InstallEngine"/>. Setup does not touch the WebView2 profile.
    /// </summary>
    public sealed class UpdateInstallCoordinator
    {
        private static readonly TimeSpan MainProcessExitTimeout = TimeSpan.FromSeconds(30);

        private readonly IInstallUpdateEngine _engine;
        private readonly IInstallProcessOperations _processOperations;
        private readonly Action<string> _warn;

        public UpdateInstallCoordinator(InstallEngine engine)
            : this(engine, new SystemInstallProcessOperations(), SetupUpdateLog.Warn)
        {
        }

        internal UpdateInstallCoordinator(
            IInstallUpdateEngine engine,
            IInstallProcessOperations processOperations,
            Action<string>? warn = null)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _processOperations = processOperations ?? throw new ArgumentNullException(nameof(processOperations));
            _warn = warn ?? (_ => { });
        }

        public async Task UpdateAsync(
            int waitPid, string version,
            bool requireProcessExit = false,
            Action<string, bool>? onStage = null,
            string? updateSessionId = null,
            Func<bool>? isHandoffAborted = null,
            CancellationToken ct = default)
        {
            void ThrowIfHandoffAborted()
            {
                if (requireProcessExit && isHandoffAborted?.Invoke() == true)
                    throw new OperationCanceledException("The interactive update handoff was aborted.");
            }

            // Validate ownership before waiting on processes or changing any installed files.
            ct.ThrowIfCancellationRequested();
            ThrowIfHandoffAborted();
            _engine.ValidateUpdateTargetBeforeSideEffects();
            ct.ThrowIfCancellationRequested();
            onStage?.Invoke("waiting-for-exit", false);
            if (waitPid > 0)
            {
                bool exited = await _processOperations.WaitForExitAsync(
                    waitPid, MainProcessExitTimeout, ct).ConfigureAwait(false);
                ThrowIfHandoffAborted();
                if (!exited)
                {
                    if (requireProcessExit)
                        throw new InvalidOperationException($"VoltManager (pid {waitPid}) did not exit within {MainProcessExitTimeout.TotalSeconds:0}s; the update was not started.");
                    // Legacy /update --pid has historically continued after timeout.
                    _warn($"VoltManager (pid {waitPid}) did not exit within {MainProcessExitTimeout.TotalSeconds:0}s; it will be stopped by the installer.");
                }
            }
            ThrowIfHandoffAborted();
            onStage?.Invoke("waiting-for-exit", true);

            // The main process has already been awaited above. InstallEngine still performs
            // its own process-safety checks for the supervisor/hardware service before files
            // are replaced, so pass 0 to avoid waiting on the same PID twice.
            ThrowIfHandoffAborted();
            if (_engine is InstallEngine installEngine)
            {
                if (onStage != null)
                    installEngine.UpdateStepTransition += onStage;
                try
                {
                    await _engine.UpdateAsync(0, version, ct).ConfigureAwait(false);
                }
                finally
                {
                    if (onStage != null)
                        installEngine.UpdateStepTransition -= onStage;
                }
            }
            else
            {
                await _engine.UpdateAsync(0, version, ct).ConfigureAwait(false);
            }
        }

    }
}

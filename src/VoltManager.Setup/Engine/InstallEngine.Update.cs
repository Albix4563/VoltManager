using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace VoltManager.Setup.Engine
{
    public partial class InstallEngine
    {
        public async Task UpdateAsync(int waitPid, string version, CancellationToken ct = default)
        {
            _operationWarnings.Clear();
            LastOperationResult = null;
            UpdatePayloadInstalled = false;
            UpdateRelaunchRequested = false;
            string? installDir = null;
            string? priorLanExecutable = null;
            var steps = new List<SetupWorkflowStep>
            {
                new SetupWorkflowStep("validate-install-ownership", token =>
                {
                    installDir = ResolveValidatedUpdateInstallDirectory(out _);
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }),
                new SetupWorkflowStep("wait-main-process", async token =>
                {
                    if (waitPid <= 0)
                        return;
                    bool exited = await _processOperations.WaitForExitAsync(
                        waitPid, TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                    if (!exited)
                        throw new InvalidOperationException("VoltManager did not exit before the update timeout.");
                }),
                new SetupWorkflowStep("resolve-installation", token =>
                {
                    // Verify again before StopInstalled to narrow the gap from
                    // the earlier read-only preflight. No path snapshot is atomic.
                    installDir = ResolveValidatedUpdateInstallDirectory(out priorLanExecutable);
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }),
                new SetupWorkflowStep("stop-processes", token =>
                {
                    if (!_processOperations.StopInstalled(installDir!))
                        throw new InvalidOperationException("VoltManager processes are still running.");
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }),
                new SetupWorkflowStep("extract-payload", async token =>
                {
                    Report(I18n.T("status_extract"), 0);
                    var publication = new InstallPublication(_platform, Assembly.GetExecutingAssembly().Location,
                        VersionForPayload(version, _platform.BundledChannel),
                        () =>
                        {
                            NotifyUpdateTransition("register-update", false);
                            Report(I18n.T("status_registry"), 90);
                        }, verifyTarget: () =>
                        {
                            string current = ResolveValidatedUpdateInstallDirectory(out string? prior);
                            if (!string.Equals(InstallOptions.NormalizeInstallDir(current),
                                InstallOptions.NormalizeInstallDir(installDir), StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("Registered installation changed while waiting to update.");
                            priorLanExecutable = prior;
                        });
                    string? backupWarning = await ExtractPayloadCoreAsync(installDir!, token, _platform.StablePayloadZip,
                        _requireProtectedInstallLocation, _trustedInstalledPayloadZipPath(), publication).ConfigureAwait(false);
                    if (backupWarning != null && backupWarning.Length > 0)
                        _operationWarnings.Add(backupWarning);
                }),
            };

            CompleteWorkflow(await SetupWorkflowRunner.RunAsync(steps, ct,
                NotifyUpdateTransition).ConfigureAwait(false), ct, priorLanExecutable);
            UpdatePayloadInstalled = true;
            NotifyUpdateTransition("register-update", true);
            NotifyUpdateTransition("complete-installation", false);
            NotifyProgress(() => Report("", 100));
            NotifyUpdateTransition("complete-installation", true);
            if (!ct.IsCancellationRequested)
                SetupStaging.ScheduleDownloadedUpdateCleanup(
                    Assembly.GetExecutingAssembly().Location, SetupStaging.DefaultUpdatesRoot, Path.GetTempPath(),
                    path => SetupStaging.ScheduleDeleteOnReboot(path), SetupUpdateLog.Info, SetupUpdateLog.Warn);
        }

        /// <summary>
        /// Requests application relaunch after a completed installation; retrying this
        /// operation does not reinstall any files. Readiness is acknowledged separately.
        /// </summary>
        public void RelaunchUpdatedApp(string? updateSessionId = null)
        {
            if (!UpdatePayloadInstalled)
                throw new InvalidOperationException("Update payload has not completed installation.");
            string installDir = ResolveValidatedUpdateInstallDirectory(out _);
            string exe = Path.Combine(installDir, AppExe);
            if (!File.Exists(exe))
                throw new FileNotFoundException("Installed VoltManager executable is missing.", exe);
            UpdateRelaunchRequested = false;
            string args = "--updated";
            if (!string.IsNullOrEmpty(updateSessionId))
            {
                if (!Guid.TryParseExact(updateSessionId, "N", out _))
                    throw new ArgumentException("Invalid update session identifier.", nameof(updateSessionId));
                args += " --update-session " + updateSessionId;
            }
            _processOperations.Start(exe, args);
            UpdateRelaunchRequested = true;
        }

        public void RetryUpdateRelaunch(string? updateSessionId = null)
            => RelaunchUpdatedApp(updateSessionId);

        /// <summary>
        /// Read-only preflight for UpdateInstallCoordinator. UpdateAsync repeats it before mutation.
        /// </summary>
        public void ValidateUpdateTargetBeforeSideEffects()
            => ResolveValidatedUpdateInstallDirectory(out _);

        internal void BindUpdateCaller(int processId)
        {
            if (processId <= 0) throw new InvalidOperationException("The update caller could not be verified.");
            using Process caller = Process.GetProcessById(processId);
            _ = caller.Handle; // Hold the original process object while validating its identity.
            BindUpdateCaller(() => caller.HasExited ? null : caller.MainModule?.FileName);
        }

        internal void BindUpdateCaller(Func<string?> readCallerImage)
        {
            string? before = readCallerImage();
            if (string.IsNullOrWhiteSpace(before)) throw new InvalidOperationException("The update caller could not be verified.");
            string callerImage = Path.GetFullPath(before!);
            ResolveValidatedUpdateInstallDirectory(out _, callerImage);
            string? after = readCallerImage();
            if (!string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The update caller changed during verification.");
            EnsureRegisteredUpdateTarget(callerImage);
            _boundUpdateExecutable = callerImage;
        }

        internal void RevalidateBoundUpdateTarget()
            => EnsureRegisteredUpdateTarget(_boundUpdateExecutable ?? throw new InvalidOperationException("The update caller could not be verified."));

        private void EnsureRegisteredUpdateTarget(string expected)
        {
            string? directory = _readInstallLocation();
            if (string.IsNullOrWhiteSpace(directory) || !string.Equals(Path.Combine(Path.GetFullPath(directory!), AppExe),
                expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The registered installation changed before the update was authorized.");
        }

        private string ResolveValidatedUpdateInstallDirectory(out string? priorLanExecutable, string? callerImage = null)
        {
            string? installDir = _readInstallLocation();
            if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir))
                throw new InvalidOperationException("VoltManager install directory not found in registry.");
            string candidate = Path.Combine(Path.GetFullPath(installDir!), AppExe);
            if ((_boundUpdateExecutable != null && !string.Equals(candidate, _boundUpdateExecutable, StringComparison.OrdinalIgnoreCase)) ||
                (callerImage != null && !string.Equals(candidate, callerImage, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The registered installation does not match the update caller.");
            if ((_boundUpdateExecutable != null || callerImage != null) && !File.Exists(candidate))
                throw new FileNotFoundException("The verified update target is missing its application.");
            InstallTargetValidationResult validation = InstallTargetValidator.ValidateInstallTarget(installDir);
            if (!validation.Ok)
                throw new InvalidOperationException("Unsafe registered install directory: " + validation.Reason);
            _requireProtectedInstallLocation(installDir!);
            priorLanExecutable = InstallManifest.ValidateExistingInstallBeforeSideEffects(
                installDir!, _trustedInstalledPayloadZipPath(), _requireProtectedInstallLocation);
            return installDir!;
        }

        private void NotifyUpdateTransition(string step, bool completed)
            => NotifyProgress(() => UpdateStepTransition?.Invoke(step, completed));
    }
}

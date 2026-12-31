using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace VoltManager.Setup.Engine
{
    public sealed class UninstallResult
    {
        public List<string> Failures { get; } = new List<string>();
        public List<string> Residuals { get; } = new List<string>();
        // Non-blocking notes (kept user data, removals pending a restart).
        public List<string> Warnings { get; } = new List<string>();
        internal List<string> PendingReboot { get; } = new List<string>();
        public bool HasResiduals => Residuals.Count > 0;
        public bool Success => Failures.Count == 0 && Residuals.Count == 0;
        public string Summary => string.Join("; ", Failures.Concat(Residuals));

        public void Add(string failure)
        {
            if (!string.IsNullOrWhiteSpace(failure))
                Failures.Add(failure);
        }

        public void AddResidual(string residual)
        {
            if (!string.IsNullOrWhiteSpace(residual))
                Residuals.Add(residual);
        }

        public void AddWarning(string warning)
        {
            if (!string.IsNullOrWhiteSpace(warning))
                Warnings.Add(warning);
        }
    }

    internal enum SetupPayloadChannel { Unknown, Stable, Preview, Dev }

    public class InstallEngine : IInstallUpdateEngine
    {
        private const string PayloadChannelMetadata = "VoltManager.PayloadChannel";
        internal static SetupPayloadChannel EmbeddedPayloadChannel { get; } =
            ReadPayloadChannel(Assembly.GetExecutingAssembly()) ?? SetupPayloadChannel.Unknown;

        private const string AppName        = "VoltManager";
        private const string AppExe         = "VoltManager.exe";
        private const string ARP_KEY        = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VoltManager";
        private const string INNO_ARP_KEY   = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{B7E64C0A-52D1-4E2B-9C0F-VOLTMGR00001}_is1";
        private const string WEBVIEW2_CLIENT = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

        private static readonly char[] QuoteSpecialChars = { ' ', '\t', '"' };
        private static readonly string[] ArpValueNames =
        {
            "DisplayName", "DisplayVersion", "Publisher", "InstallLocation", "DisplayIcon", "UninstallString",
            "QuietUninstallString", "NoModify", "NoRepair", "EstimatedSize", "URLInfoAbout",
        };

        private readonly IInstallProcessOperations _processOperations;
        private readonly IPreviewReleaseClient _previewReleaseClient;
        private readonly Func<string?> _findLegacyInnoUninstaller;
        private readonly Func<string, CancellationToken, Task<(bool Exited, int ExitCode)?>> _runLegacyInnoUninstaller;
        private readonly Func<string?> _readInstallLocation;
        private readonly Action<string> _requireProtectedInstallLocation;
        private readonly Func<string?> _trustedInstalledPayloadZipPath;
        private readonly InstallPlatform _platform;
        private readonly List<string> _operationWarnings = new List<string>();

        // A Setup process handles one update. Once verified, its target cannot be
        // replaced by a later registry value, including during relaunch retry.
        private string? _boundUpdateExecutable;

        public event Action<string, double>? Progress; // (statusText, 0-100)
        public SetupWorkflowResult? LastOperationResult { get; private set; }
        public IReadOnlyList<string> LastWarnings => _operationWarnings;
        public bool UpdatePayloadInstalled { get; private set; }
        public bool UpdateRelaunchRequested { get; private set; }
        public event Action<string, bool>? UpdateStepTransition;

        public InstallEngine()
            : this(new SystemInstallProcessOperations(), GitHubPreviewReleaseClient.CreateDefault())
        {
        }

        internal InstallEngine(IInstallProcessOperations processOperations)
            : this(processOperations, GitHubPreviewReleaseClient.CreateDefault())
        {
        }

        internal InstallEngine(IInstallProcessOperations processOperations, IPreviewReleaseClient previewReleaseClient)
            : this(processOperations, previewReleaseClient, FindLegacyInnoUninstaller, RunLegacyInnoUninstallerAsync)
        {
        }

        internal InstallEngine(
            IInstallProcessOperations processOperations,
            IPreviewReleaseClient previewReleaseClient,
            Func<string?> findLegacyInnoUninstaller,
            Func<string, CancellationToken, Task<(bool Exited, int ExitCode)?>> runLegacyInnoUninstaller)
            : this(processOperations, previewReleaseClient, findLegacyInnoUninstaller, runLegacyInnoUninstaller,
                ReadInstallLocation, InstallDirectorySecurity.RequireProtectedElevatedUninstallerLocation,
                () => null)
        {
        }

        // Test-only dependency seam: production always uses the HKLM reader,
        // protected elevated-location check and locally embedded trusted inventory.
        internal InstallEngine(
            IInstallProcessOperations processOperations,
            IPreviewReleaseClient previewReleaseClient,
            Func<string?> findLegacyInnoUninstaller,
            Func<string, CancellationToken, Task<(bool Exited, int ExitCode)?>> runLegacyInnoUninstaller,
            Func<string?> readInstallLocation,
            Action<string> requireProtectedInstallLocation,
            Func<string?> trustedInstalledPayloadZipPath,
            InstallPlatform? platform = null)
        {
            _processOperations = processOperations ?? throw new ArgumentNullException(nameof(processOperations));
            _previewReleaseClient = previewReleaseClient ?? throw new ArgumentNullException(nameof(previewReleaseClient));
            _findLegacyInnoUninstaller = findLegacyInnoUninstaller ?? throw new ArgumentNullException(nameof(findLegacyInnoUninstaller));
            _runLegacyInnoUninstaller = runLegacyInnoUninstaller ?? throw new ArgumentNullException(nameof(runLegacyInnoUninstaller));
            _readInstallLocation = readInstallLocation ?? throw new ArgumentNullException(nameof(readInstallLocation));
            _requireProtectedInstallLocation = requireProtectedInstallLocation ?? throw new ArgumentNullException(nameof(requireProtectedInstallLocation));
            _trustedInstalledPayloadZipPath = trustedInstalledPayloadZipPath ?? throw new ArgumentNullException(nameof(trustedInstalledPayloadZipPath));
            _platform = platform ?? new InstallPlatform();
        }

        // Native boundaries are injectable so transaction tests never install a runtime,
        // touch HKLM, create shell shortcuts or register real startup tasks.
        internal class InstallPlatform
        {
            internal virtual SetupPayloadChannel BundledChannel => EmbeddedPayloadChannel;
            internal virtual string? StablePayloadZip => null;
            internal virtual string SettingsDirectory => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);
            internal virtual string ExtractPreview(PreviewReleaseDownload release, CancellationToken token)
                => ExtractPreviewPayloadZipIntoDirectory(release.ExePath, release.StagingDirectory, token);
            internal virtual Task EnsureWebView2(CancellationToken token, Action reportMissing)
            {
                if (!WebView2Missing()) return Task.CompletedTask;
                reportMissing();
                return InstallWebView2Async(token);
            }
            internal virtual void ApplyShortcuts(InstallOptions options) => CreateShortcuts(options);
            internal virtual void ApplyStartup(string installDir, List<string> warnings) => CreateStartupTask(installDir, warnings);
            internal virtual void RegisterArp(string installDir, string version) => WriteArpEntry(installDir, version);
            internal virtual Action CaptureArpRollback() => CaptureArpValuesForRollback();
            internal virtual void SaveChannel(SetupPayloadChannel payloadChannel) => WriteInitialAppSettings(payloadChannel, SettingsDirectory);
            internal virtual void ExtractPayload(string zipPath, string destination) => ZipFile.ExtractToDirectory(zipPath, destination);
            internal virtual void CopyUninstaller(string source, Stream destination)
            {
                using var input = File.OpenRead(source);
                input.CopyTo(destination);
            }
            internal virtual void WriteManifest(Stream destination, string[] entries)
                => InstallManifest.Write(destination, entries);
            internal virtual void MovePayloadEntry(string source, string destination) => MoveEntry(source, destination);
        }

        private sealed class InstallPublication(InstallPlatform platform, string uninstallerSource, string version,
            Action beforeRegistration, SetupPayloadChannel? initialChannel = null, Action? verifyTarget = null,
            Action? afterCommit = null)
        {
            internal InstallPlatform Platform { get; } = platform;
            internal string UninstallerSource { get; } = uninstallerSource;
            internal string Version { get; } = version;
            internal Action BeforeRegistration { get; } = beforeRegistration;
            internal SetupPayloadChannel? InitialChannel { get; } = initialChannel;
            internal Action? VerifyTarget { get; } = verifyTarget;
            internal Action? AfterCommit { get; } = afterCommit;
        }

        public async Task InstallAsync(InstallOptions opts, string version, CancellationToken ct = default)
        {
            _operationWarnings.Clear();
            LastOperationResult = null;
            opts.InstallDir = InstallOptions.NormalizeInstallDir(opts.InstallDir);
            InstallTargetValidationResult targetValidation = InstallTargetValidator.ValidateInstallTarget(opts.InstallDir);
            if (!targetValidation.Ok)
            {
                string message = "Unsafe install target '" + opts.InstallDir + "': " + targetValidation.Reason;
                SetupUpdateLog.Error(message);
                throw new InvalidOperationException(message);
            }

            bool downloadPreview = IsPreviewChannel(opts);
            SetupPayloadChannel effectiveChannel = _platform.BundledChannel;
            string effectiveVersion = VersionForPayload(version, effectiveChannel);
            string? priorLanExecutable = null;
            string? previewPayloadZip = null;
            PreviewReleaseDownload? previewRelease = null;
            var steps = new List<SetupWorkflowStep>
            {
                new SetupWorkflowStep("validate-elevated-install-location", token =>
                {
                    // Even process termination and legacy migration have effects.
                    // Reject unsafe destinations before either can run.
                    _requireProtectedInstallLocation(opts.InstallDir);
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }),
                new SetupWorkflowStep("validate-install-ownership", token =>
                {
                    // A forged marker or same-named file must never authorize
                    // process termination or execution of a legacy uninstaller.
                    priorLanExecutable = InstallManifest.ValidateExistingInstallBeforeSideEffects(
                        opts.InstallDir, _trustedInstalledPayloadZipPath(), _requireProtectedInstallLocation);
                    // An HKLM uninstall path is not authenticated provenance for
                    // arbitrary legacy code. Require explicit manual migration.
                    if (_findLegacyInnoUninstaller() != null)
                        throw new InvalidDataException(
                            "Legacy Inno uninstaller cannot be independently authenticated; manual migration required.");
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }),
                new SetupWorkflowStep("ensure-webview2", token =>
                    _platform.EnsureWebView2(token, () => Report(I18n.T("status_webview"), 0))),
                new SetupWorkflowStep("stop-processes", token =>
                {
                    Report(I18n.T("status_kill"), 0);
                    if (!_processOperations.StopForInstall(opts.InstallDir))
                        throw new InvalidOperationException("VoltManager processes are still running.");
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }),
                new SetupWorkflowStep("remove-legacy-install", async token =>
                {
                    Report(I18n.T("status_migrate"), 5);
                    await RemoveLegacyInnoInstallAsync(token).ConfigureAwait(false);
                }),
                new SetupWorkflowStep("prepare-channel-payload", async token =>
                {
                    if (!downloadPreview)
                        return;
                    Report(I18n.T("status_download_preview"), 8);
                    previewRelease = await _previewReleaseClient.DownloadLatestAsync(
                        pct => Report(I18n.T("status_download_preview"), 8 + pct * 0.06), token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    // Keep the SHA256-verified Preview installer (and its held read-only
                    // file handle) until the matching uninstaller is registered.
                    previewPayloadZip = _platform.ExtractPreview(previewRelease, token);
                    effectiveChannel = SetupPayloadChannel.Preview;
                    effectiveVersion = previewRelease.Version;
                }),
                new SetupWorkflowStep("register-installation", async token =>
                {
                    Report(I18n.T("status_extract"), 15);
                    var publication = new InstallPublication(_platform,
                        ResolveUninstallerSource(downloadPreview, previewRelease), effectiveVersion,
                        () => Report(I18n.T("status_registry"), 85), effectiveChannel,
                        afterCommit: () => ApplyInstallOptionsAfterCommit(opts));
                    string? backupWarning = await ExtractPayloadCoreAsync(
                        opts.InstallDir, token, previewPayloadZip ?? _platform.StablePayloadZip,
                        _requireProtectedInstallLocation, _trustedInstalledPayloadZipPath(), publication).ConfigureAwait(false);
                    if (backupWarning != null && backupWarning.Length > 0)
                        _operationWarnings.Add(backupWarning);
                }),
            };

            try
            {
                CompleteWorkflow(await SetupWorkflowRunner.RunAsync(steps, ct).ConfigureAwait(false), ct, priorLanExecutable);
                NotifyProgress(() => Report("", 100));
            }
            finally
            {
                CleanupPreviewRelease(previewRelease, previewPayloadZip);
            }
        }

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

        private void CompleteWorkflow(SetupWorkflowResult result, CancellationToken cancellationToken, string? priorLanExecutable)
        {
            LegacyLanUpgradeCleanup.AfterSuccessfulInstall(result, cancellationToken, priorLanExecutable,
                LegacyLanUpgradeCleanup.InstalledHasLan, LegacyLanUpgradeCleanup.Cleanup, _operationWarnings.Add);
            foreach (string warning in _operationWarnings)
                result.AddWarning(warning);
            LastOperationResult = result;
            if (result.Success)
                return;
            if (result.Cancelled)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new OperationCanceledException(result.Summary, result.FailureException);
            }

            throw new InvalidOperationException(
                "Setup step '" + (result.FailedStep ?? "unknown") + "' failed: " + result.Summary,
                result.FailureException);
        }

        private void NotifyUpdateTransition(string step, bool completed)
            => NotifyProgress(() => UpdateStepTransition?.Invoke(step, completed));

        private static void NotifyProgress(Action report)
        {
            // After commit, a notification callback cannot turn a valid install
            // into a broken/cancelled one. The observer doesn't own the transaction.
            try { report(); }
            catch (Exception ex) { SetupUpdateLog.Warn("Setup progress could not be reported: " + ex.Message); }
        }

        private void ApplyInstallOptionsAfterCommit(InstallOptions options)
        {
            Apply("Shortcuts", "status_shortcuts", 93, () => _platform.ApplyShortcuts(options));
            if (options.StartWithWindows)
                Apply("Startup task", "status_startup", 97, () => _platform.ApplyStartup(options.InstallDir, _operationWarnings));

            void Apply(string name, string status, double percentage, Action action)
            {
                NotifyProgress(() => Report(I18n.T(status), percentage));
                try { action(); }
                catch (Exception ex)
                {
                    string warning = name + " could not be configured: " + ex.Message;
                    SetupUpdateLog.Warn(warning);
                    _operationWarnings.Add(warning);
                }
            }
        }

        public static string ResolveInstallDir(string? targetDir = null)
        {
            if (!string.IsNullOrWhiteSpace(targetDir) && Directory.Exists(targetDir))
                return Path.GetFullPath(targetDir);

            string? fromRegistry = ReadInstallLocation();
            if (!string.IsNullOrWhiteSpace(fromRegistry) && Directory.Exists(fromRegistry))
                return Path.GetFullPath(fromRegistry);

            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName);
            if (Directory.Exists(fallback))
                return Path.GetFullPath(fallback);

            return !string.IsNullOrWhiteSpace(targetDir)
                ? Path.GetFullPath(targetDir)
                : (!string.IsNullOrWhiteSpace(fromRegistry) ? Path.GetFullPath(fromRegistry) : fallback);
        }

        /// <summary>
        /// If this process is running from the install dir, copy self to a protected
        /// per-run update staging directory and relaunch.
        /// Returns true when the caller should exit (handoff done).
        /// For silent mode waits for the child and sets <paramref name="exitCode"/>.
        /// For UI mode starts the child and returns immediately with exitCode 0.
        /// </summary>
        public static bool TryRelaunchFromTempIfNeeded(SetupArgs args, out int exitCode)
        {
            exitCode = 0;
            if (!string.IsNullOrWhiteSpace(args.TargetDir))
            {
                InstallTargetValidationResult validation = InstallTargetValidator.ValidateUninstallTarget(args.TargetDir);
                if (!validation.Ok)
                {
                    SetupUpdateLog.Error("Unsafe uninstall target '" + args.TargetDir + "': " + validation.Reason);
                    exitCode = 1;
                    return true;
                }
            }
            if (args.FromTemp) return false;

            string installDir = ResolveInstallDir(args.TargetDir);
            if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir))
                return false;

            string self = Assembly.GetExecutingAssembly().Location;
            if (string.IsNullOrEmpty(self) || !File.Exists(self))
                return false;

            if (!IsPathUnder(self, installDir))
                return false;

            string tempDir = SetupStaging.CreateProtectedRunDirectory(SetupStaging.DefaultUpdatesRoot);
            string tempExe = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                File.Copy(self, tempExe, true);
            }
            catch
            {
                SetupStaging.DeleteRunDirectoryBestEffort(tempDir, SetupUpdateLog.Warn);
                throw;
            }

            var parts = new List<string> { "/uninstall", "--from-temp", "--target", installDir };
            if (args.SilentUninstall) parts.Add("/SILENT");
            if (args.PurgeUserData) parts.Add("/PURGE");
            if (!string.IsNullOrEmpty(args.Language))
            {
                parts.Add("--lang");
                parts.Add(args.Language);
            }

            string cmdLine = string.Join(" ", parts.ConvertAll(QuoteArg));
            var psi = new ProcessStartInfo(tempExe, cmdLine)
            {
                UseShellExecute = !args.SilentUninstall,
                CreateNoWindow = args.SilentUninstall,
            };

            Process? child;
            try
            {
                child = Process.Start(psi);
            }
            catch
            {
                SetupStaging.DeleteRunDirectoryBestEffort(tempDir, SetupUpdateLog.Warn);
                throw;
            }
            if (child == null)
            {
                SetupStaging.DeleteRunDirectoryBestEffort(tempDir, SetupUpdateLog.Warn);
                exitCode = 1;
                return true;
            }

            if (args.SilentUninstall)
            {
                child.WaitForExit();
                exitCode = child.ExitCode;
                child.Dispose();
                SetupStaging.DeleteRunDirectoryBestEffort(tempDir, SetupUpdateLog.Warn);
            }
            else
            {
                exitCode = 0;
                child.Dispose();
            }

            return true;
        }

        internal static bool TryDeleteDirectoryTree(string dir, out string error)
        {
            error = "";
            if (!Directory.Exists(dir)) return true;

            for (int attempt = 1; attempt <= 5; attempt++)
            {
                try
                {
                    MakeWritableTree(dir);
                    Directory.Delete(dir, true);
                    if (!Directory.Exists(dir)) return true;
                    error = "directory still exists after delete";
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }

                Thread.Sleep(300 * attempt);
            }

            return !Directory.Exists(dir);
        }

        // ── Private helpers ──────────────────────────────────────────────

        internal static SetupPayloadChannel ParsePayloadChannel(string? value)
            => value switch
            {
                "stable" => SetupPayloadChannel.Stable,
                "preview" => SetupPayloadChannel.Preview,
                "dev" => SetupPayloadChannel.Dev,
                _ => SetupPayloadChannel.Unknown,
            };

        // Missing metadata is distinct from an explicit but unknown declaration.
        // A release tag can identify a legacy Preview; it cannot overrule a newer
        // installer's conflicting claim for the bytes it actually embeds.
        internal static SetupPayloadChannel? ReadPayloadChannel(Assembly image)
        {
            var matching = image.GetCustomAttributesData()
                .Where(attribute => attribute.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute" &&
                    attribute.ConstructorArguments.Count == 2 &&
                    string.Equals(attribute.ConstructorArguments[0].Value as string, PayloadChannelMetadata, StringComparison.Ordinal))
                .Take(2).ToArray();
            if (matching.Length == 0) return null;
            return matching.Length == 1 ? ParsePayloadChannel(matching[0].ConstructorArguments[1].Value as string)
                : SetupPayloadChannel.Unknown;
        }

        internal static void RequirePreviewPayloadChannel(SetupPayloadChannel? declared)
        {
            if (declared.HasValue && declared != SetupPayloadChannel.Preview)
                throw new InvalidDataException("The downloaded package does not match the selected Preview release channel.");
        }

        private static string VersionForPayload(string version, SetupPayloadChannel channel)
        {
            string suffix = channel == SetupPayloadChannel.Dev ? "-alpha" : channel == SetupPayloadChannel.Preview ? "-beta" : "";
            return version.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? version : version + suffix;
        }

        private static bool IsPreviewChannel(InstallOptions opts)
            => InstallOptions.NormalizeChannel(opts?.UpdateChannel) == "preview";

        internal static string ResolveUninstallerSource(bool previewChannel, PreviewReleaseDownload? previewRelease)
        {
            if (!previewChannel)
                return Assembly.GetExecutingAssembly().Location;
            return previewRelease?.ExePath
                ?? throw new InvalidOperationException("Verified Preview uninstaller is missing.");
        }

        /// <summary>
        /// Reads the payload.zip embedded resource out of the downloaded Preview
        /// setup exe in a temporary AppDomain so the downloaded VoltManagerSetup
        /// assembly never enters the WPF application's AppDomain.
        /// </summary>
        private static string ExtractPreviewPayloadZip(string previewSetupExe, CancellationToken ct)
        {
            string tempDir = CreateUniqueTempDirectory();
            try
            {
                return ExtractPreviewPayloadZipIntoDirectory(previewSetupExe, tempDir, ct);
            }
            catch
            {
                DeleteOwnedTempFile(Path.Combine(tempDir, "VoltManagerPreviewPayload.zip"), tempDir);
                TryDeleteTempDirectory(tempDir);
                throw;
            }
        }

        private static string ExtractPreviewPayloadZipIntoDirectory(
            string previewSetupExe, string extractionDirectory, CancellationToken ct)
        {
            AppDomain? extractionDomain = null;
            try
            {
                ct.ThrowIfCancellationRequested();
                string zipPath = Path.Combine(extractionDirectory, "VoltManagerPreviewPayload.zip");

                extractionDomain = AppDomain.CreateDomain(
                    "VoltManagerPreviewPayload-" + Guid.NewGuid().ToString("N"),
                    null,
                    new AppDomainSetup { ApplicationBase = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) });
                var extractor = (PreviewPayloadExtractor)extractionDomain.CreateInstanceFromAndUnwrap(
                    Assembly.GetExecutingAssembly().Location,
                    typeof(PreviewPayloadExtractor).FullName);

                if (!extractor.CopyEmbeddedPayload(previewSetupExe, zipPath))
                    throw new InvalidOperationException(I18n.T("err_preview_payload"));

                ct.ThrowIfCancellationRequested();
                return zipPath;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    I18n.T("err_preview_payload") + " " + ex.Message, ex);
            }
            finally
            {
                if (extractionDomain != null)
                    AppDomain.Unload(extractionDomain);
            }
        }

        private static void CleanupPreviewRelease(PreviewReleaseDownload? release, string? extractedZip)
        {
            if (release == null) return;
            release.Dispose();
            string runDirectory = release.StagingDirectory;
            try
            {
                if (!Directory.Exists(runDirectory)) return;
                string? current = Path.GetFullPath(runDirectory);
                while (!string.IsNullOrEmpty(current))
                {
                    if (Directory.Exists(current) &&
                        (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Preview staging ancestry contains a link: " + current);
                    string? parent = Path.GetDirectoryName(current);
                    if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
                    current = parent;
                }

                // Only the two files created/verified during this download belong to
                // the current run; unknown files are retained for manual review.
                if (!string.IsNullOrWhiteSpace(extractedZip))
                    DeletePreviewOwnedFile(extractedZip!, runDirectory);
                DeletePreviewOwnedFile(release.ExePath, runDirectory);
                if (!Directory.EnumerateFileSystemEntries(runDirectory).Any())
                    Directory.Delete(runDirectory, recursive: false);
                else
                    SetupUpdateLog.Warn("Preview staging retained for manual review: " + runDirectory);
            }
            catch (Exception ex)
            {
                SetupUpdateLog.Warn("Preview staging cleanup could not be verified: " + ex.Message);
            }
        }

        private static void DeletePreviewOwnedFile(string filePath, string runDirectory)
        {
            string fullFile = Path.GetFullPath(filePath);
            if (!string.Equals(Path.GetDirectoryName(fullFile), Path.GetFullPath(runDirectory), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Preview artifact is outside its download directory: " + fullFile);
            if (Directory.Exists(fullFile))
                throw new InvalidOperationException("Preview artifact was replaced with a directory: " + fullFile);
            if (!File.Exists(fullFile)) return;
            if ((File.GetAttributes(fullFile) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Preview artifact is a link: " + fullFile);
            File.Delete(fullFile);
        }

        public sealed class PreviewPayloadExtractor : MarshalByRefObject
        {
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Executed via MarshalByRefObject proxy across AppDomain boundary.")]
            public bool CopyEmbeddedPayload(string previewSetupExe, string zipPath)
            {
                Assembly asm = Assembly.ReflectionOnlyLoadFrom(previewSetupExe);
                RequirePreviewPayloadChannel(ReadPayloadChannel(asm));
                string[] resources = Array.FindAll(asm.GetManifestResourceNames(),
                    n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
                if (resources.Length != 1)
                    return false;

                using (var src = asm.GetManifestResourceStream(resources[0])!)
                using (var dst = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    src.CopyTo(dst, 81920);

                return true;
            }
        }

        // Legge il payload precedente solo come dati: il dominio reflection-only
        // viene scaricato senza eseguire initializer o dipendenze del vecchio setup.
        // Il caricamento da percorso mappa l'immagine: Load(byte[]) impiega ~20 s su 150 MB.
        internal static byte[]? ReadEmbeddedPayloadWithoutExecution(string setupImagePath)
        {
            AppDomain domain = AppDomain.CreateDomain(
                "VoltManagerInstalledPayload-" + Guid.NewGuid().ToString("N"),
                null,
                new AppDomainSetup { ApplicationBase = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) });
            try
            {
                var reader = (InstalledPayloadReader)domain.CreateInstanceFromAndUnwrap(
                    Assembly.GetExecutingAssembly().Location, typeof(InstalledPayloadReader).FullName);
                return reader.Read(setupImagePath);
            }
            finally
            {
                AppDomain.Unload(domain);
            }
        }

        public sealed class InstalledPayloadReader : MarshalByRefObject
        {
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Executed via MarshalByRefObject proxy across AppDomain boundary.")]
            public byte[]? Read(string setupImagePath)
            {
                Assembly image = Assembly.ReflectionOnlyLoadFrom(setupImagePath);
                string[] names = Array.FindAll(image.GetManifestResourceNames(),
                    n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
                if (names.Length == 0)
                    return null;
                if (names.Length > 1)
                    throw new InvalidDataException("Installed uninstaller declares multiple payload archives.");
                using (Stream source = image.GetManifestResourceStream(names[0])!)
                {
                    if (source.Length > int.MaxValue)
                        throw new InvalidDataException("Installed payload exceeds safety limits.");
                    using (var copy = new MemoryStream((int)source.Length))
                    {
                        source.CopyTo(copy, 81920);
                        return copy.ToArray();
                    }
                }
            }
        }

        protected void Report(string msg, double pct) => Progress?.Invoke(msg, pct);

        internal static bool StopProcessesForInstall(string installDir)
            // Only the caller's independently validated install root is in
            // scope. Never stop a second, HKLM-discovered tree without its own
            // verified ownership preflight.
            => StopRunningInstalledProcesses(installDir);

        internal static bool StopRunningInstalledProcesses(string installDir)
        {
            foreach (string processName in new[] { "VoltManager.Supervisor", "VoltManager" })
            {
                foreach (Process process in Process.GetProcessesByName(processName))
                {
                    try
                    {
                        string? path = process.MainModule?.FileName;
                        if (path == null || path.Length == 0 || !IsPathUnder(path, installDir))
                            continue;

                        process.Kill();
                        process.WaitForExit(5000);
                    }
                    catch
                    {
                        // Verification below decides whether replacing files is safe.
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }

            Thread.Sleep(300);
            if (AnyProcessRunningFromDirectory("VoltManager", installDir) ||
                AnyProcessRunningFromDirectory("VoltManager.Supervisor", installDir)) return false;

            var elapsed = Stopwatch.StartNew();
            while (LegacyHelperStillExiting(installDir))
            {
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(3)) return false;
                Thread.Sleep(100);
            }
            return true;
        }

        // Old releases launched this child next to VoltManager.exe. It exits when
        // its parent exits. Never kill a process on the strength of a historical name.
        internal static bool LegacyHelperStillExiting(string installDir)
        {
            const string name = "VoltManager.HardwareService";
            string expected = Path.GetFullPath(Path.Combine(installDir, name + ".exe"));
            if (!File.Exists(expected)) return false;
            bool found = false;
            foreach (Process process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (string.Equals(process.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase))
                            found = true;
                    }
                    catch (InvalidOperationException) { continue; } // Already exited.
                    catch (System.ComponentModel.Win32Exception) { continue; } // Cannot inspect; don't touch it.
                }
            }
            return found;
        }

        private static bool AnyProcessRunningFromDirectory(string processName, string directory)
        {
            foreach (Process process in Process.GetProcessesByName(processName))
            {
                try
                {
                    string? path = process.MainModule?.FileName;
                    if (path != null && path.Length > 0 && IsPathUnder(path, directory))
                        return true;
                }
                catch
                {
                    // Ignore inaccessible same-name processes outside this install. The
                    // elevated updater can inspect the supervisor it launched beside the app.
                }
                finally
                {
                    process.Dispose();
                }
            }

            return false;
        }

        private static bool IsPathUnder(string path, string directory)
        {
            string fullPath = Path.GetFullPath(path);
            string fullDir = Path.GetFullPath(directory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase);
        }

        private static string QuoteArg(string value)
        {
            if (value.Length == 0) return "\"\"";
            if (value.IndexOfAny(QuoteSpecialChars) < 0) return value;
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private Task RemoveLegacyInnoInstallAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string? unins = _findLegacyInnoUninstaller();
            if (unins == null) return Task.CompletedTask;

            // Rechecking this mutable HKLM path does NOT authenticate the
            // executable. Even if the early ownership gate observed no entry,
            // a new/changed legacy path must never be executed implicitly.
            throw new InvalidDataException(
                "Legacy Inno uninstaller cannot be independently authenticated; manual migration required.");
        }

        private static string? FindLegacyInnoUninstaller()
        {
            using var key = Registry.LocalMachine.OpenSubKey(INNO_ARP_KEY);
            if (key == null) return null;

            string? loc = key.GetValue("InstallLocation") as string;
            if (string.IsNullOrWhiteSpace(loc))
                throw new InvalidOperationException("Legacy Inno uninstall location is missing.");

            string unins = Path.Combine(loc, "unins000.exe");
            if (!File.Exists(unins))
                throw new InvalidOperationException("Legacy Inno uninstaller was not found at '" + unins + "'.");
            return unins;
        }

        private static async Task<(bool Exited, int ExitCode)?> RunLegacyInnoUninstallerAsync(string unins, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var psi = new ProcessStartInfo(unins, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART")
            { UseShellExecute = true };
            using var process = Process.Start(psi);
            if (process == null)
                return null;

            // Wait in short slices so cancellation is observed without leaving the workflow
            // blocked for 60 seconds. Do not kill a legacy uninstaller mid-operation.
            bool exited = await Task.Run(() =>
            {
                var elapsed = Stopwatch.StartNew();
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    long remaining = 60_000 - elapsed.ElapsedMilliseconds;
                    if (remaining <= 0)
                        return false;
                    if (process.WaitForExit((int)Math.Min(250, remaining)))
                    {
                        ct.ThrowIfCancellationRequested();
                        return true;
                    }
                }
            }, ct).ConfigureAwait(false);
            return (exited, exited ? process.ExitCode : 0);
        }

        private static Task<string?> ExtractPayloadAsync(string destDir, CancellationToken ct, string? payloadZipPath = null,
            Action<string>? requireProtectedInstallLocation = null)
            => ExtractPayloadCoreAsync(destDir, ct, payloadZipPath, requireProtectedInstallLocation, null);

        private static async Task<string?> ExtractPayloadCoreAsync(string destDir, CancellationToken ct, string? payloadZipPath,
            Action<string>? requireProtectedInstallLocation, string? trustedInstalledPayloadZipPath,
            InstallPublication? publication = null)
        {
            string? tempZip = payloadZipPath;
            string? ownedTempDir = null;
            string? stagingDir = null;

            try
            {
                if (tempZip == null)
                {
                    // Extract payload.zip from embedded resources.
                    var asm = Assembly.GetExecutingAssembly();
                    string? resName = Array.Find(asm.GetManifestResourceNames(),
                        n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));

                    if (resName == null)
                        throw new InvalidDataException("Embedded install payload.zip resource is missing; installation cannot proceed.");

                    ownedTempDir = CreateUniqueTempDirectory();
                    tempZip = Path.Combine(ownedTempDir, "VoltManagerPayload.zip");
                    using (var src = asm.GetManifestResourceStream(resName)!)
                    using (var fs = File.Create(tempZip))
                        await src.CopyToAsync(fs, 81920, ct);
                }

                string fullDest = Path.GetFullPath(destDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string parent = Path.GetDirectoryName(fullDest)
                    ?? throw new InvalidOperationException("Installation directory has no parent.");
                string installName = Path.GetFileName(fullDest);

                // One background thread for the whole locked block: the mutex is thread-affine
                // (no await inside), and waiting for it must not freeze the setup window.
                string zipPath = tempZip;
                return await Task.Run(() =>
                {
                    // The ARP key is shared even by installs to different folders.
                    // Always take that lock before the per-directory lock.
                    using (publication != null ? InstallDirectoryLock.AcquireRegistration(ct) : null)
                    using (InstallDirectoryLock.Acquire(fullDest, InstallLockTimeout, ct))
                    {
                        publication?.VerifyTarget?.Invoke();
                        requireProtectedInstallLocation?.Invoke(fullDest);
                        // Read the same trusted inventory used for payload validation,
                        // now before extraction so a partially written stage can be cleaned.
                        var payloadInventory = publication == null ? null : InstallManifest.RequireTrustedPayload(payloadZipPath);
                        Directory.CreateDirectory(parent);
                        string candidate = Path.Combine(parent,
                            "." + installName + ".staging-" + Path.GetRandomFileName());
                        if (Directory.Exists(candidate) || File.Exists(candidate))
                            throw new IOException("Install staging already exists.");
                        Directory.CreateDirectory(candidate);
                        stagingDir = candidate;
                        string backupDir = Path.Combine(parent,
                            "." + installName + ".backup-" + Path.GetRandomFileName());
                        string? backupWarning = null;
                        bool swapped = false;
                        bool retainForRecovery = false;
                        bool stageOwned = false;
                        var stageSnapshot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        try
                        {
                            if (publication == null) ZipFile.ExtractToDirectory(zipPath, stagingDir);
                            else
                            {
                                requireProtectedInstallLocation?.Invoke(stagingDir);
                                stageOwned = true;
                                publication.Platform.ExtractPayload(zipPath, stagingDir);
                            }
                            // A complete extracted payload can be cleaned after cancellation
                            // only after it has an authenticated fingerprint in the swap.
                            if (publication == null) ct.ThrowIfCancellationRequested();

                            // Stable uses the embedded ZIP; Preview uses its verified release ZIP.
                            Action<string, string> move = publication == null ? MoveEntry : publication.Platform.MovePayloadEntry;
                            backupWarning = SwapInstallDirectoryContents(destDir, stagingDir, backupDir, payloadZipPath, move,
                                requireProtectedInstallLocation, trustedInstalledPayloadZipPath, publication, stageSnapshot, ct, payloadInventory);
                            swapped = true;
                            publication?.AfterCommit?.Invoke();
                            return backupWarning;
                        }
                        catch (IncompleteInstallRollbackException)
                        {
                            retainForRecovery = true;
                            throw;
                        }
                        finally
                        {
                            if (stageOwned && !swapped && !retainForRecovery)
                            {
                                if (stageSnapshot.Count > 0)
                                {
                                    // After the fingerprint, only discard a fully restored stage.
                                    string[] roots = stageSnapshot.Keys.Select(name => name.Split('/')[0]).Distinct().ToArray();
                                    TryDeleteVerifiedBackupDirectory(stagingDir, roots, stageSnapshot);
                                }
                                else InstallManifest.DeleteIncompleteStagePayload(stagingDir, payloadInventory!);
                            }
                            FinishCurrentStaging(stagingDir, parent, installName, swapped,
                                string.IsNullOrEmpty(backupWarning) ? null : backupDir);
                        }
                    }
                }, ct);
            }
            catch (IncompleteInstallRollbackException)
            {
                // This error already identifies the actual residual locations.
                throw;
            }
            catch (Exception installFailure)
            {
                bool stagingRetained = false;
                try
                {
                    if (!string.IsNullOrWhiteSpace(stagingDir) && Directory.Exists(stagingDir))
                    {
                        stagingRetained = (File.GetAttributes(stagingDir) & FileAttributes.ReparsePoint) != 0 ||
                            Directory.EnumerateFileSystemEntries(stagingDir).Any();
                    }
                }
                catch (Exception probeFailure)
                {
                    // If staging cannot be inspected, retain and report its location.
                    stagingRetained = true;
                    SetupUpdateLog.Warn("Cannot inspect failed install staging: " + probeFailure.Message);
                }

                if (stagingRetained)
                {
                    string detail = "Installation failed; retained staging requires manual review at " + stagingDir +
                        ". Original error: " + installFailure.Message;
                    SetupUpdateLog.Warn(detail);
                    if (installFailure is OperationCanceledException)
                        throw new OperationCanceledException(detail, installFailure, ct);
                    throw new InvalidOperationException(detail, installFailure);
                }
                throw;
            }
            finally
            {
                DeleteOwnedTempFile(tempZip, ownedTempDir);
                TryDeleteTempDirectory(ownedTempDir);
            }
        }

        private static void FinishCurrentStaging(string stagingDir, string parent, string installName,
            bool swapped, string? reportedBackup)
        {
            // The caller still holds the target lock. After a failed swap the
            // staging can contain rollback data: never remove anything recursively.
            TryDeleteEmptyStagingDirectory(stagingDir);
            if (swapped) DeleteLeftoverSwapDirectories(parent, installName, stagingDir, reportedBackup);
        }

        private static void TryDeleteEmptyStagingDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                if (Directory.Exists(path) &&
                    !UninstallAppData.HasLinkedAncestor(path!) &&
                    !Directory.EnumerateFileSystemEntries(path).Any())
                    Directory.Delete(path, recursive: false);
            }
            catch (Exception ex)
            {
                SetupUpdateLog.Warn("Could not remove empty install staging directory " + path + ": " + ex.Message);
            }
        }

        private static string CreateUniqueTempDirectory()
        {
            string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Directory.CreateDirectory(path);
            return path;
        }

        internal static void DeleteOwnedTempFile(string? filePath, string? ownedTempDir)
        {
            // ponytail: single-file owned temp cleanup; skipped: multi-process shared temp tracker, add when background workers share temp trees.
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(ownedTempDir))
                return;
            try
            {
                string fullFile = Path.GetFullPath(filePath);
                string fullDir = Path.GetFullPath(ownedTempDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(Path.GetDirectoryName(fullFile), fullDir, StringComparison.OrdinalIgnoreCase))
                    return;
                if (!File.Exists(fullFile) || Directory.Exists(fullFile))
                    return;
                if ((File.GetAttributes(fullFile) & FileAttributes.ReparsePoint) != 0 ||
                    UninstallAppData.HasLinkedAncestor(fullDir))
                    return;
                File.Delete(fullFile);
            }
            catch (Exception ex)
            {
                SetupUpdateLog.Warn("Could not remove setup temporary file " + filePath + ": " + ex.Message);
            }
        }

        private static void TryDeleteTempDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                // The random name is not proof that this still is our directory.
                // It may have been replaced with a junction or arbitrary files;
                // never traverse or remove such content by path.
                string fullPath = Path.GetFullPath(path);
                string tempRoot = Path.GetFullPath(Path.GetTempPath())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.Equals(Path.GetDirectoryName(fullPath), tempRoot,
                    StringComparison.OrdinalIgnoreCase))
                {
                    SetupUpdateLog.Warn("Unverified setup temporary directory retained: " + fullPath);
                    return;
                }
                if (!Directory.Exists(fullPath)) return;
                if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0 ||
                    Directory.EnumerateFileSystemEntries(fullPath).Any())
                {
                    SetupUpdateLog.Warn("Nonempty or linked setup temporary directory retained for manual review: " + fullPath);
                    return;
                }
                Directory.Delete(fullPath, recursive: false);
            }
            catch (Exception ex)
            {
                SetupUpdateLog.Warn("Could not verify/remove empty setup temporary directory: " + ex.Message);
            }
        }

        /// <summary>
        /// Swaps the install directory contents for the staged payload. The previous files are
        /// renamed into <paramref name="backupDir"/> (same volume) instead of being deleted, so a
        /// locked file or a failed move rolls back to the previous installation.
        /// </summary>
        internal static string? ReplaceInstallDirectoryContents(
            string destDir, string stagingDir, string backupDir, string? trustedPayloadZipPath = null)
            => ReplaceInstallDirectoryContentsCore(destDir, stagingDir, backupDir, trustedPayloadZipPath, MoveEntry);

        // Internal mover seam permits deterministic rollback-failure tests; production
        // always supplies MoveEntry and uses the same move semantics as before.
        internal static string? ReplaceInstallDirectoryContentsCore(
            string destDir, string stagingDir, string backupDir, string? trustedPayloadZipPath,
            Action<string, string> moveEntry, Action<string>? requireProtectedInstallLocation = null)
            => SwapInstallDirectoryContents(destDir, stagingDir, backupDir, trustedPayloadZipPath, moveEntry,
                requireProtectedInstallLocation, null, null, null, CancellationToken.None);

        private sealed class IncompleteInstallRollbackException(string message, Exception failure)
            : InvalidOperationException(message, failure);

        private static string? SwapInstallDirectoryContents(
            string destDir, string stagingDir, string backupDir, string? trustedPayloadZipPath,
            Action<string, string> moveEntry, Action<string>? requireProtectedInstallLocation,
            string? trustedInstalledPayloadZipPath, InstallPublication? publication,
            Dictionary<string, string>? stageSnapshot, CancellationToken cancellationToken,
            InstallManifest.PayloadInventory? payloadInventory = null)
        {
            if (moveEntry == null) throw new ArgumentNullException(nameof(moveEntry));
            // A matching path may already contain unrelated files or be a reparse point.
            // A backup must be new for this invocation: never merge into a preexisting tree.
            if (Directory.Exists(backupDir) || File.Exists(backupDir))
                throw new InvalidOperationException("Install backup directory already exists: " + backupDir);

            if (Directory.Exists(stagingDir) &&
                (File.GetAttributes(stagingDir) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Install staging directory is a reparse point: " + stagingDir);
            if (Directory.Exists(destDir) &&
                (File.GetAttributes(destDir) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Install destination directory is a reparse point: " + destDir);

            string[] stagedNames = Directory.GetFileSystemEntries(stagingDir)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Cast<string>()
                .ToArray();
            // An untrusted/mutable extracted ZIP cannot authenticate itself.
            // Null means use the embedded assembly resource as authority.
            payloadInventory ??= InstallManifest.RequireTrustedPayload(trustedPayloadZipPath);
            InstallManifest.ValidateStagedPayloadAgainstInventory(stagingDir, payloadInventory);
            if (publication != null)
            {
                foreach (var item in InstallManifest.SnapshotBackupFiles(stagingDir, stagedNames))
                    stageSnapshot!.Add(item.Key, item.Value);
                cancellationToken.ThrowIfCancellationRequested();
            }
            // Ogni vecchio file è verificato contro A: ciò permette rimozioni e rinomine
            // in B senza spostare dati estranei presenti nelle directory possedute.
            HashSet<string> ownedNames = InstallManifest.GetOwnedNamesForReplacement(
                destDir, stagedNames, trustedPayloadZipPath, trustedInstalledPayloadZipPath,
                requireProtectedInstallLocation: requireProtectedInstallLocation, stagedInventory: payloadInventory);

            Dictionary<string, string> backupSnapshot = InstallManifest.SnapshotBackupFiles(destDir, ownedNames);
            if (publication != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Generated artifacts are never trusted from the application ZIP.
                // Prepare them with create-new semantics before touching installed bytes.
                StageInstallFile(stagingDir, "uninstall.exe", stageSnapshot!, stream =>
                    publication.Platform.CopyUninstaller(publication.UninstallerSource, stream));
                StageInstallFile(stagingDir, InstallManifest.FileName, stageSnapshot!, stream =>
                    publication.Platform.WriteManifest(stream, stagedNames));
                InstallManifest.ValidateBackupSnapshot(stagingDir, stageSnapshot!);
            }

            bool destinationExisted = Directory.Exists(destDir);
            var backedUp = new List<string>();
            var installed = new List<string>();
            Action? restoreArp = null;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(destDir);
                Directory.CreateDirectory(backupDir);
                foreach (string path in Directory.GetFileSystemEntries(destDir))
                {
                    string name = Path.GetFileName(path);
                    if (!ownedNames.Contains(name))
                        continue;
                    moveEntry(path, Path.Combine(backupDir, name));
                    backedUp.Add(name);
                }

                IEnumerable<string> newEntries = publication == null ? stagedNames
                    : stagedNames.Concat(new[] { InstallManifest.FileName, "uninstall.exe" });
                foreach (string name in newEntries.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
                {
                    moveEntry(Path.Combine(stagingDir, name), Path.Combine(destDir, name));
                    installed.Add(name);
                }

                if (publication == null)
                {
                    string marker = Path.Combine(destDir, InstallManifest.FileName);
                    try { InstallManifest.Write(destDir, stagedNames); }
                    finally
                    {
                        if (File.Exists(marker) || Directory.Exists(marker))
                            installed.Add(InstallManifest.FileName);
                    }
                }
                else
                {
                    publication.BeforeRegistration();
                    requireProtectedInstallLocation?.Invoke(destDir);
                    Action rollback = publication.Platform.CaptureArpRollback();
                    cancellationToken.ThrowIfCancellationRequested();
                    restoreArp = rollback;
                    publication.Platform.RegisterArp(destDir, publication.Version);
                    if (publication.InitialChannel is SetupPayloadChannel channel)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        publication.Platform.SaveChannel(channel);
                    }
                    // Commit point. No later cancellation check can undo a
                    // registered update or a successfully saved install channel.
                }
            }
            catch (Exception installFailure)
            {
                if (restoreArp != null)
                {
                    try { restoreArp(); }
                    catch (Exception registryFailure)
                    {
                        // ARP may still point at the new uninstall.exe. Leave it
                        // available and preserve the previous version for recovery.
                        string diagnostic = "Installation failed and registration rollback is incomplete. " +
                            DescribeRollbackRemains(destDir, stagingDir, backupDir) +
                            " Original error: " + installFailure.Message + ". Registration error: " + registryFailure.Message;
                        SetupUpdateLog.Warn(diagnostic);
                        throw new IncompleteInstallRollbackException(diagnostic,
                            new AggregateException(installFailure, registryFailure));
                    }
                }

                var rollbackFailures = new List<Exception>();
                for (int i = installed.Count - 1; i >= 0; i--)
                {
                    string name = installed[i];
                    try { MoveInstalledEntryBackToStaging(destDir, stagingDir, name, moveEntry); }
                    catch (Exception ex)
                    {
                        rollbackFailures.Add(new IOException("Could not return new entry " + name + " to staging.", ex));
                        SetupUpdateLog.Warn("Rollback: could not return new entry " + name + " to staging: " + ex.Message);
                    }
                }

                for (int i = backedUp.Count - 1; i >= 0; i--)
                {
                    string name = backedUp[i];
                    try { moveEntry(Path.Combine(backupDir, name), Path.Combine(destDir, name)); }
                    catch (Exception ex)
                    {
                        rollbackFailures.Add(new IOException("Could not restore previous entry " + name + ".", ex));
                        SetupUpdateLog.Warn("Rollback: could not restore " + name + ": " + ex.Message);
                    }
                }

                // Keep the backup on disk if anything could not be put back.
                if (rollbackFailures.Count == 0)
                {
                    TryDeleteBackupDirectory(backupDir);
                    if (!destinationExisted) TryDeleteEmptyStagingDirectory(destDir);
                }
                else
                {
                    string locations = publication == null ? "Previous installation backup retained at " + backupDir + "."
                        : DescribeRollbackRemains(destDir, stagingDir, backupDir);
                    string diagnostic = "Installation failed and rollback is incomplete. " + locations +
                        " Original error: " + installFailure.Message + ". Rollback errors: " +
                        string.Join("; ", rollbackFailures.Select(ex => ex.Message));
                    SetupUpdateLog.Warn(diagnostic);
                    var failure = new AggregateException(new[] { installFailure }.Concat(rollbackFailures));
                    if (publication == null) throw new InvalidOperationException(diagnostic, failure);
                    throw new IncompleteInstallRollbackException(diagnostic, failure);
                }
                throw;
            }

            return TryDeleteVerifiedBackupDirectory(backupDir, backedUp, backupSnapshot);
        }

        private static string DescribeRollbackRemains(string destDir, string stagingDir, string backupDir)
        {
            // A failed fresh install normally has no previous bytes. Remove any
            // empty recovery directories before reporting locations that remain.
            TryDeleteEmptyStagingDirectory(backupDir);
            TryDeleteEmptyStagingDirectory(stagingDir);
            var retained = new List<string>();
            AddIfPresent(destDir, "Installation");
            AddIfPresent(stagingDir, "Staging");
            AddIfPresent(backupDir, "Backup");
            return retained.Count == 0 ? "No retained directories could be verified."
                : "Locations to inspect: " + string.Join("; ", retained) + ".";

            void AddIfPresent(string path, string kind)
            {
                if (Directory.Exists(path) || File.Exists(path)) retained.Add(kind + ": " + path);
            }
        }

        private static void StageInstallFile(string stage, string name, Dictionary<string, string> stageSnapshot,
            Action<Stream> write)
        {
            using var file = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            try { write(file); }
            finally
            {
                try
                {
                    // Even a partially written artifact is ours if the same
                    // create-new handle can fingerprint the bytes for safe cleanup.
                    file.Position = 0;
                    using var hash = System.Security.Cryptography.SHA256.Create();
                    stageSnapshot.Add(name, BitConverter.ToString(hash.ComputeHash(file)));
                }
                catch (Exception ex) { SetupUpdateLog.Warn("Could not verify staged " + name + ": " + ex.Message); }
            }
        }

        private static string? TryDeleteVerifiedBackupDirectory(string backupDir, IEnumerable<string> backedUp,
            IReadOnlyDictionary<string, string> backupSnapshot)
        {
            // ponytail: hash snapshot narrows path races; use handle-bound deletion if concurrent
            // replacement of protected setup directories must be supported.
            try
            {
                if (!Directory.Exists(backupDir)) return null;

                // Refuse if the backup root or any entry/subtree contains a reparse point.
                if (SetupStaging.ContainsReparsePointInTree(backupDir))
                {
                    string warning = "Previous installation backup retained for manual review: " + backupDir;
                    SetupUpdateLog.Warn(warning);
                    return warning;
                }

                // Refuse if the backup contains entries not in backedUp.
                var backedUpSet = new HashSet<string>(backedUp, StringComparer.OrdinalIgnoreCase);
                foreach (string entry in Directory.GetFileSystemEntries(backupDir))
                {
                    string name = Path.GetFileName(entry);
                    if (!backedUpSet.Contains(name))
                    {
                        string warning = "Previous installation backup retained for manual review: " + backupDir;
                        SetupUpdateLog.Warn(warning);
                        return warning;
                    }
                }

                InstallManifest.ValidateBackupSnapshot(backupDir, backupSnapshot);
                // Delete only the names in backedUp, clearing ReadOnly only on non-reparse entries.
                foreach (string name in backedUpSet)
                {
                    string target = Path.Combine(backupDir, name);
                    if (File.Exists(target))
                    {
                        FileAttributes attrs = File.GetAttributes(target);
                        if ((attrs & FileAttributes.ReparsePoint) == 0)
                            MakeWritable(target);
                        File.Delete(target);
                    }
                    else if (Directory.Exists(target))
                    {
                        MakeWritableTree(target);
                        Directory.Delete(target, recursive: true);
                    }
                }

                if (Directory.EnumerateFileSystemEntries(backupDir).Any())
                {
                    string warning = "Previous installation backup retained for manual review: " + backupDir;
                    SetupUpdateLog.Warn(warning);
                    return warning;
                }

                Directory.Delete(backupDir, recursive: false);
                return null;
            }
            catch (Exception ex)
            {
                string warning = "Could not delete install backup " + backupDir + ": " + ex.Message;
                SetupUpdateLog.Warn(warning);
                return warning;
            }
        }

        private static void MoveInstalledEntryBackToStaging(
            string destDir, string stagingDir, string name, Action<string, string> moveEntry)
        {
            string installedPath = Path.Combine(destDir, name);
            string stagedPath = Path.Combine(stagingDir, name);
            if (File.Exists(stagedPath) || Directory.Exists(stagedPath))
                throw new IOException("Original staged path is already occupied: " + stagedPath);

            foreach (string directory in new[] { destDir, stagingDir })
                if (!Directory.Exists(directory) ||
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Rollback directory is missing or linked: " + directory);

            if (!File.Exists(installedPath) && !Directory.Exists(installedPath))
                throw new IOException("New install entry is missing: " + installedPath);
            if ((File.GetAttributes(installedPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("New install entry is a link: " + installedPath);

            // Rename back into the original staging tree. A directory can contain
            // newly created or unverified children, so do not delete it recursively.
            moveEntry(installedPath, stagedPath);
        }

        /// <summary>
        /// A swap directory can outlive its install. Its predictable name cannot
        /// establish ownership, even if the directory happens to be empty.
        /// </summary>
        internal static void DeleteLeftoverSwapDirectories(string parent, string installName,
            string? currentStaging = null, string? reportedBackup = null)
        {
            try
            {
                foreach (string pattern in new[] { "." + installName + ".backup-*", "." + installName + ".staging-*" })
                    foreach (string dir in Directory.GetDirectories(parent, pattern))
                    {
                        if (string.Equals(dir, reportedBackup, StringComparison.OrdinalIgnoreCase)) continue;
                        SetupUpdateLog.Warn(string.Equals(dir, currentStaging, StringComparison.OrdinalIgnoreCase)
                            ? "Current install staging retained for manual review: " + dir
                            : "Unverified install swap directory retained for manual review: " + dir);
                    }
            }
            catch (Exception ex)
            {
                SetupUpdateLog.Warn("Could not scan for leftover install directories: " + ex.Message);
            }
        }

        private static readonly TimeSpan InstallLockTimeout = TimeSpan.FromMinutes(2);

        /// <summary>
        /// Serializes installers targeting the same folder (e.g. a silent auto-update and a
        /// manual run), so one never swaps or cleans up while another is mid-install.
        /// </summary>
        internal sealed class InstallDirectoryLock : IDisposable
        {
            private readonly Mutex _mutex;

            private InstallDirectoryLock(Mutex mutex)
            {
                _mutex = mutex;
            }

            internal static InstallDirectoryLock Acquire(string fullDest, TimeSpan timeout, CancellationToken ct = default)
                => AcquireNamed(MutexName(fullDest), timeout, ct);

            internal static InstallDirectoryLock AcquireRegistration(CancellationToken ct)
                => AcquireNamed(@"Global\VoltManagerSetup_InstallationRegistration", InstallLockTimeout, ct);

            private static InstallDirectoryLock AcquireNamed(string name, TimeSpan timeout, CancellationToken ct)
            {
                var mutex = new Mutex(false, name);
                try
                {
                    bool acquired = false;
                    var wait = Stopwatch.StartNew();
                    // Short slices so a cancelled setup does not keep waiting for the full timeout.
                    while (!acquired && wait.Elapsed < timeout)
                    {
                        ct.ThrowIfCancellationRequested();
                        TimeSpan slice = timeout - wait.Elapsed;
                        if (slice > TimeSpan.FromMilliseconds(250)) slice = TimeSpan.FromMilliseconds(250);
                        if (slice < TimeSpan.Zero) slice = TimeSpan.Zero;
                        try { acquired = mutex.WaitOne(slice); }
                        catch (AbandonedMutexException) { acquired = true; }
                    }
                    if (!acquired)
                        throw new IOException("Another VoltManager setup is installing into this folder.");
                    return new InstallDirectoryLock(mutex);
                }
                catch
                {
                    mutex.Dispose();
                    throw;
                }
            }

            internal static string MutexName(string fullDest)
            {
                string normalized = Path.GetFullPath(fullDest)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .ToUpperInvariant();
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(normalized));
                    return @"Global\VoltManagerSetup_Install_" + BitConverter.ToString(hash, 0, 16).Replace("-", "");
                }
            }

            public void Dispose()
            {
                try { _mutex.ReleaseMutex(); } catch { /* best-effort: mutex may no longer be owned during teardown. */ }
                _mutex.Dispose();
            }
        }

        private static void MoveEntry(string source, string target)
        {
            if (File.Exists(source))
                File.Move(source, target);
            else
                Directory.Move(source, target);
        }

        private static string? TryDeleteBackupDirectory(string backupDir)
        {
            try
            {
                if (!Directory.Exists(backupDir)) return null;
                // Manifest ownership is only tracked at the top level. A moved directory
                // may contain user data, reparse points or hardlinks; never recursively
                // delete a backup based solely on its generated name.
                if (Directory.EnumerateFileSystemEntries(backupDir).Any())
                {
                    string warning = "Previous installation backup retained for manual review: " + backupDir;
                    SetupUpdateLog.Warn(warning);
                    return warning;
                }
                Directory.Delete(backupDir, recursive: false);
                return null;
            }
            catch (Exception ex)
            {
                string warning = "Could not delete install backup " + backupDir + ": " + ex.Message;
                SetupUpdateLog.Warn(warning);
                return warning;
            }
        }

        private static void MakeWritableTree(string dir)
        {
            // ponytail: iterative non-reparse attribute clearing; skipped: transactional rollback of file attributes, add when attribute restore on cancel is required.
            var pending = new Stack<string>();
            pending.Push(dir);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                FileAttributes attrs;
                try
                {
                    attrs = File.GetAttributes(current);
                }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }

                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    continue;

                MakeWritable(current);

                if ((attrs & FileAttributes.Directory) != 0)
                {
                    // Deliberately avoid SearchOption.AllDirectories: it follows junctions.
                    try
                    {
                        foreach (string entry in Directory.EnumerateFileSystemEntries(current))
                            pending.Push(entry);
                    }
                    catch (DirectoryNotFoundException) { /* Entry removed concurrently. */ }
                    catch (UnauthorizedAccessException) { /* Locked or restricted entry. */ }
                }
            }
        }

        private static void MakeWritable(string path)
        {
            try
            {
                FileAttributes attrs = File.GetAttributes(path);
                FileAttributes stripped = attrs & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
                if (stripped != attrs)
                    File.SetAttributes(path, stripped);
            }
            catch (FileNotFoundException) { /* Entry removed concurrently. */ }
            catch (DirectoryNotFoundException) { /* Entry removed concurrently. */ }
            catch (UnauthorizedAccessException) { /* Insufficient permissions to modify attributes. */ }
        }

        private static bool WebView2Missing()
        {
            foreach (var (hive, path) in new[]
            {
                (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + WEBVIEW2_CLIENT),
                (Registry.LocalMachine, @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + WEBVIEW2_CLIENT),
                (Registry.CurrentUser,  @"Software\Microsoft\EdgeUpdate\Clients\" + WEBVIEW2_CLIENT),
            })
            {
                using var k = hive.OpenSubKey(path);
                var pv = k?.GetValue("pv") as string;
                if (!string.IsNullOrEmpty(pv) && pv != "0.0.0.0") return false;
            }
            return true;
        }

        private static async Task InstallWebView2Async(CancellationToken ct)
        {
            var asm = Assembly.GetExecutingAssembly();
            string? resName = Array.Find(asm.GetManifestResourceNames(),
                n => n.EndsWith("MicrosoftEdgeWebview2Setup.exe", StringComparison.OrdinalIgnoreCase));
            if (resName == null)
            {
                SetupUpdateLog.Warn("WebView2 bootstrapper resource is missing.");
                if (WebView2Missing())
                    throw new InvalidOperationException("Microsoft Edge WebView2 Runtime is not installed.");
                return;
            }

            string tempDir = CreateUniqueTempDirectory();
            string tmp = Path.Combine(tempDir, "MicrosoftEdgeWebview2Setup.exe");
            try
            {
                using (var src = asm.GetManifestResourceStream(resName)!)
                using (var dst = File.Create(tmp))
                    await src.CopyToAsync(dst, 81920, ct);

                using var p = Process.Start(new ProcessStartInfo(tmp, "/silent /install")
                { UseShellExecute = true });
                if (p == null)
                {
                    SetupUpdateLog.Warn("WebView2 bootstrapper process did not start.");
                }
                else
                {
                    bool exited = await Task.Run(() => p.WaitForExit(300_000), ct);
                    if (!exited)
                        SetupUpdateLog.Warn("WebView2 bootstrapper timed out after 300 seconds.");
                    else if (p.ExitCode != 0)
                        SetupUpdateLog.Warn("WebView2 bootstrapper exited with code " + p.ExitCode + ".");
                }

                if (WebView2Missing())
                    throw new InvalidOperationException("Microsoft Edge WebView2 Runtime installation failed.");
            }
            finally
            {
                DeleteOwnedTempFile(tmp, tempDir);
                TryDeleteTempDirectory(tempDir);
            }
        }

        private static void CreateShortcuts(InstallOptions opts)
        {
            string exe = Path.Combine(opts.InstallDir, AppExe);

            // Start Menu
            string startDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppName);
            Directory.CreateDirectory(startDir);
            CreateShortcut(Path.Combine(startDir, AppName + ".lnk"), exe, opts.InstallDir);

            // Desktop (optional)
            if (opts.CreateDesktopShortcut)
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                CreateShortcut(Path.Combine(desktop, AppName + ".lnk"), exe, opts.InstallDir);
            }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLinkClass { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLink
        {
            void GetPath([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            void IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }

        private static void CreateShortcut(string lnkPath, string targetPath, string workDir)
        {
            var link = (IShellLink)new ShellLinkClass();
            link.SetPath(targetPath);
            link.SetWorkingDirectory(workDir);
            link.SetIconLocation(targetPath, 0);
            ((IPersistFile)link).Save(lnkPath, false);
        }

        private static void CreateStartupTask(string installDir, List<string> warnings)
        {
            if (!InstallDirectorySecurity.IsUnderProgramFiles(installDir))
            {
                try
                {
                    InstallDirectorySecurity.ApplyRestrictiveAcl(installDir);
                }
                catch (Exception ex)
                {
                    string aclWarning = "Startup task was not created because the install directory ACL could not be secured: " + ex.Message;
                    SetupUpdateLog.Warn(aclWarning);
                    warnings.Add(aclWarning);
                    return;
                }
            }

            string exe = Path.Combine(installDir, AppExe);
            SchtasksResult result = SetupStartupTask.Register(exe);
            if (result.Success)
                return;

            string detail = result.TimedOut
                ? "schtasks.exe timed out."
                : "schtasks.exe exited with code " + result.ExitCode + ".";
            if (!string.IsNullOrWhiteSpace(result.Output))
                detail += " " + result.Output;
            string warning = "Startup task was not created: " + detail;
            SetupUpdateLog.Error(warning);
            warnings.Add(warning);
        }

        private static void WriteArpEntry(string installDir, string version)
        {
            string uninstall = "\"" + Path.Combine(installDir, "uninstall.exe") + "\" /uninstall";
            long size = DirSize(new DirectoryInfo(installDir)) / 1024;
            var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["DisplayName"] = AppName, ["DisplayVersion"] = version, ["Publisher"] = "Albix4563",
                ["InstallLocation"] = installDir, ["DisplayIcon"] = Path.Combine(installDir, AppExe) + ",0",
                ["UninstallString"] = uninstall, ["QuietUninstallString"] = uninstall + " /SILENT",
                ["NoModify"] = 1, ["NoRepair"] = 1, ["EstimatedSize"] = (int)size,
                ["URLInfoAbout"] = "https://github.com/Albix4563/VoltManager",
            };
            using var key = Registry.LocalMachine.CreateSubKey(ARP_KEY)
                ?? throw new IOException("Could not open VoltManager registration for writing.");
            foreach (string name in ArpValueNames)
            {
                object value = values[name];
                key.SetValue(name, value, value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
            }
        }

        private static Action CaptureArpValuesForRollback()
        {
            // Capture and rollback under the registration mutex. Do not copy or
            // overwrite unrelated values/subkeys of the existing record.
            using var prior = Registry.LocalMachine.OpenSubKey(ARP_KEY);
            bool existed = prior != null;
            var values = new Dictionary<string, (object Data, RegistryValueKind Kind)>(StringComparer.OrdinalIgnoreCase);
            if (prior != null)
            {
                var existing = new HashSet<string>(prior.GetValueNames(), StringComparer.OrdinalIgnoreCase);
                foreach (string name in ArpValueNames.Where(existing.Contains))
                {
                    object data = prior.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                        ?? throw new IOException("Could not capture previous registration value " + name + ".");
                    values.Add(name, (data, prior.GetValueKind(name)));
                }
            }

            return () =>
            {
                var key = Registry.LocalMachine.OpenSubKey(ARP_KEY, writable: true);
                if (key == null && !existed) return;
                bool removeEmptyRecord;
                using (key ??= Registry.LocalMachine.CreateSubKey(ARP_KEY)
                    ?? throw new IOException("Could not reopen VoltManager registration for rollback."))
                {
                    foreach (string name in ArpValueNames)
                    {
                        if (values.TryGetValue(name, out var previous))
                            key.SetValue(name, previous.Data, previous.Kind);
                        else key.DeleteValue(name, throwOnMissingValue: false);
                    }
                    removeEmptyRecord = !existed && key.ValueCount == 0 && key.SubKeyCount == 0;
                }
                if (removeEmptyRecord) Registry.LocalMachine.DeleteSubKey(ARP_KEY, throwOnMissingSubKey: false);
            };
        }

        private static void WriteInitialAppSettings(SetupPayloadChannel payloadChannel, string settingsDir)
        {
            string? initialChannel = payloadChannel switch
            {
                SetupPayloadChannel.Stable => "stable",
                SetupPayloadChannel.Preview => "preview",
                SetupPayloadChannel.Dev => "dev",
                _ => null,
            };
            // Local/legacy builds without trusted package metadata cannot assign
            // a future update preference. Let the app handle its regular default.
            if (initialChannel == null) return;

            Directory.CreateDirectory(settingsDir);
            string settingsPath = Path.Combine(settingsDir, "settings.json");
            string json = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : "{}";
            var root = SettingsJsonUpdater.ParseRootOrEmpty(json, out bool malformed);
            if (malformed && File.Exists(settingsPath))
                BackupMalformedSettingsSafely(settingsPath);

            string[] updateSections = root.Keys.Where(key => string.Equals(key, "autoUpdates", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (updateSections.Length > 1) return; // No canonical preference can be selected safely.
            string? existingKey = updateSections.FirstOrDefault();
            if (existingKey != null && root[existingKey] is Dictionary<string, object?> autoUpdates)
            {
                if (autoUpdates.Keys.Any(key => string.Equals(key, "updateChannel", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(key, "previewChannel", StringComparison.OrdinalIgnoreCase))) return;
                autoUpdates["updateChannel"] = initialChannel;
            }
            else
            {
                if (existingKey != null)
                {
                    if (root[existingKey] != null)
                        throw new InvalidDataException("Cannot save the update channel: the existing autoUpdates setting is not an object.");
                    root.Remove(existingKey);
                }
                SettingsJsonUpdater.SetUpdateChannelState(root, initialChannel);
            }
            json = SettingsJsonUpdater.Serialize(root);

            string tmpPath = Path.Combine(settingsDir, "settings." + Path.GetRandomFileName() + ".tmp");
            try
            {
                File.WriteAllText(tmpPath, json);
                if (File.Exists(settingsPath))
                    File.Replace(tmpPath, settingsPath, null);
                else
                    File.Move(tmpPath, settingsPath);
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* best-effort: temporary cleanup must not mask the main result. */ }
            }
        }

        private static string BackupMalformedSettingsSafely(string settingsPath)
        {
            // A fixed '.setup-corrupt' pathname may already contain someone's
            // previous recovery data. Never overwrite it, and never proceed to
            // replace malformed settings unless the current bytes were backed up.
            string backup = settingsPath + ".setup-corrupt";
            if (File.Exists(backup) || Directory.Exists(backup))
                backup += "-" + Guid.NewGuid().ToString("N");
            using (var original = new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var copy = new FileStream(backup, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                original.CopyTo(copy);
            return backup;
        }

        private static void CopyUninstaller(string installDir, ICollection<string> warnings)
            => CopyUninstallerFromSource(installDir, warnings, Assembly.GetExecutingAssembly().Location);

        // ARP must never publish an UninstallString before its executable exists.
        // A failed copy is a reported failure with no registry side effects.
        // If ARP later fails, retain the newly copied uninstaller: deleting a
        // pathname after an external side-effect fails is not a safe rollback.
        internal static void RegisterUninstallerAndArp(
            string installDir, ICollection<string> warnings, string verifiedInstallerPath, Action writeArpEntry)
        {
            if (writeArpEntry == null) throw new ArgumentNullException(nameof(writeArpEntry));
            CopyUninstallerFromSource(installDir, warnings, verifiedInstallerPath);
            writeArpEntry();
        }

        private static void CopyUninstallerFromSource(
            string installDir, ICollection<string> warnings, string verifiedInstallerPath)
        {
            string dest = Path.Combine(installDir, "uninstall.exe");
            try
            {
                // The replacement step has already moved the previous uninstaller
                // into its backup. A remaining target may be foreign or hardlinked;
                // CREATE_NEW semantics must reject it rather than overwriting it.
                File.Copy(verifiedInstallerPath, dest, overwrite: false);
            }
            catch (Exception ex)
            {
                string failure = "Could not safely copy the uninstaller: " + ex.Message;
                SetupUpdateLog.Error(failure);
                warnings.Add(failure);
                throw new InvalidOperationException(failure, ex);
            }
        }

        private static long DirSize(DirectoryInfo d)
        {
            long size = 0;
            try
            {
                foreach (var f in d.GetFiles()) size += f.Length;
                foreach (var sub in d.GetDirectories()) size += DirSize(sub);
            }
            catch { /* best-effort: deferred self-cleanup must not change setup outcome. */ }
            return size;
        }

        private static string? ReadInstallLocation()
        {
            using var k = Registry.LocalMachine.OpenSubKey(ARP_KEY);
            return k?.GetValue("InstallLocation") as string;
        }

    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace VoltManager.Setup.Engine
{
    public partial class InstallEngine : IInstallUpdateEngine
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

        protected void Report(string msg, double pct) => Progress?.Invoke(msg, pct);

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

        private static readonly TimeSpan InstallLockTimeout = TimeSpan.FromMinutes(2);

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

    }
}

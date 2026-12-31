using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace VoltManager.Setup.Engine
{
    public partial class InstallEngine
    {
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
    }
}

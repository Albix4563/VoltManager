using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using VoltManager.Services;

namespace VoltManager.Setup.Engine
{
    internal static class SetupStaging
    {
        private const int MoveFileDelayUntilReboot = 0x00000004;

        internal static string DefaultUpdatesRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "VoltManager",
            "Updates");

        internal static string CreateProtectedRunDirectory(string updatesRoot)
        {
            if (string.IsNullOrWhiteSpace(updatesRoot))
                throw new ArgumentException("Updates root is required.", nameof(updatesRoot));

            // Check the entire existing ancestry, not just the immediate parent:
            // a junction further up could redirect ACL changes and staged payloads.
            ThrowIfReparsePointInAncestry(updatesRoot);
            Directory.CreateDirectory(updatesRoot);
            ThrowIfReparsePointInAncestry(updatesRoot);
            ApplyProtectedAcl(updatesRoot);
            string runDirectory = Path.Combine(updatesRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runDirectory);
            try
            {
                ThrowIfReparsePointInAncestry(runDirectory);
                ApplyProtectedAcl(runDirectory);
                return runDirectory;
            }
            catch
            {
                // Nothing should have been extracted yet. Do not recurse into a substituted directory.
                try { Directory.Delete(runDirectory, false); } catch { /* best-effort: stale staging cleanup must not block setup. */ }
                throw;
            }
        }

        internal static bool IsReparsePoint(string path)
            => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        private static void ThrowIfReparsePoint(string path)
        {
            if (IsReparsePoint(path))
                throw new InvalidDataException("Updates directory '" + path + "' is a reparse point (junction/symlink).");
        }

        private static void ThrowIfReparsePointInAncestry(string path)
        {
            string current = Path.GetFullPath(path);
            while (true)
            {
                try
                {
                    ThrowIfReparsePoint(current);
                }
                catch (FileNotFoundException) { /* A new staging path may not exist yet. */ }
                catch (DirectoryNotFoundException) { /* Check existing ancestors above it. */ }

                string? parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    return;
                current = parent;
            }
        }

        internal static void ApplyProtectedAcl(string directory)
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            const FileSystemRights rights = FileSystemRights.FullControl;
            const InheritanceFlags inheritance =
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                rights,
                inheritance,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                rights,
                inheritance,
                PropagationFlags.None,
                AccessControlType.Allow));

            // The owner keeps implicit WRITE_DAC: a directory owned by any other account (including
            // the interactive user, who could rewrite the DACL unelevated) goes to Administrators.
            var owner = Directory.GetAccessControl(directory, AccessControlSections.Owner)
                .GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (!IsTrustedOwner(owner))
                security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));

            Directory.SetAccessControl(directory, security);
        }

        internal static bool IsTrustedOwner(SecurityIdentifier? owner)
        {
            return owner != null &&
                   (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                    owner.IsWellKnown(WellKnownSidType.LocalSystemSid));
        }

        internal static bool IsStagedUpdateExecutable(string executablePath, string updatesRoot)
        {
            try
            {
                string self = Path.GetFullPath(executablePath);
                if (!VoltManagerArtifacts.IsDownloadImage(self, updatesRoot)) return false;
                ThrowIfReparsePointInAncestry(self);
                return true;
            }
            catch { return false; }
        }

        internal static bool IsStagedUninstallerExecutable(string executablePath, string updatesRoot,
            Func<string, string?, bool>? protectedDownload = null)
        {
            try
            {
                string self = Path.GetFullPath(executablePath);
                string? run = Path.GetDirectoryName(self);
                string name = Path.GetFileNameWithoutExtension(self);
                if (run == null || !VoltManagerArtifacts.IsDownloadRun(run, updatesRoot) ||
                    !string.Equals(Path.GetExtension(self), ".exe", StringComparison.OrdinalIgnoreCase) ||
                    name.Length != 32 || !Guid.TryParseExact(name, "N", out _)) return false;
                ThrowIfReparsePointInAncestry(self);
                return File.Exists(self) && (protectedDownload ?? VoltManagerArtifacts.HasProtectedDownloadPath)(run, self);
            }
            catch { return false; }
        }

        internal static void ScheduleDownloadedUpdateCleanup(
            string executablePath, string updatesRoot, string tempRoot, Func<string, bool> queue,
            Action<string> info, Action<string> warn, Func<string, string?, bool>? protectedDownload = null)
        {
            const string notVerified = "Current setup is not a verified staged download; no reboot cleanup queued.";
            try
            {
                string self = Path.GetFullPath(executablePath);
                bool staged = IsStagedUpdateExecutable(self, updatesRoot);
                if (!staged)
                {
                    if (!IsLegacyDownloadedUpdateExecutable(self, tempRoot))
                    {
                        if (VoltManagerArtifacts.IsDownloadImage(self, updatesRoot)) warn(notVerified);
                        else info(notVerified);
                        return;
                    }
                    ThrowIfReparsePointInAncestry(self);
                }
                string run = Path.GetDirectoryName(self)!;
                if (!File.Exists(self) || (staged &&
                    !(protectedDownload ?? VoltManagerArtifacts.HasProtectedDownloadPath)(run, self)))
                {
                    warn(notVerified);
                    return;
                }

                // MoveFileEx queues paths, not a guarantee of deletion at next boot.
                // Never queue a shared directory or an unverified sibling.
                if (!TryQueue(self))
                    warn("Downloaded setup: reboot cleanup could not be queued.");
                else if (staged && !TryQueue(run))
                    warn("Downloaded setup: executable queued for removal at reboot; its run directory was not queued.");
                else
                    info(staged ? "Downloaded setup: executable and run directory queued for removal at reboot."
                                : "Legacy downloaded setup: executable queued for removal at reboot.");
            }
            catch { warn(notVerified); }

            bool TryQueue(string path)
            {
                try { return queue(path); }
                catch { return false; }
            }
        }

        internal static bool IsLegacyDownloadedUpdateExecutable(string executablePath, string tempRoot)
        {
            try
            {
                string expected = Path.Combine(Path.GetFullPath(tempRoot), "VoltManagerUpdate.exe");
                return string.Equals(
                    Path.GetFullPath(executablePath),
                    Path.GetFullPath(expected),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal static bool ScheduleDeleteOnReboot(string path, Action<string>? logFailure = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                return true;

            if (MoveFileEx(path, null, MoveFileDelayUntilReboot))
                return true;

            int error = Marshal.GetLastWin32Error();
            logFailure?.Invoke(
                "Impossibile pianificare la rimozione al riavvio di '" + path + "': " +
                new Win32Exception(error).Message + " (" + error + ").");
            return false;
        }

        internal static void DeleteRunDirectoryBestEffort(string? runDirectory, Action<string>? logFailure = null)
        {
            if (string.IsNullOrWhiteSpace(runDirectory) || !Directory.Exists(runDirectory))
                return;

            // Directory.Delete and the reboot fallback must never traverse a junction
            // that could direct recursive cleanup at files outside this run directory.
            if (!CanSafelyTraverseCleanupTree(runDirectory!, logFailure))
                return;

            try
            {
                Directory.Delete(runDirectory, true);
                return;
            }
            catch (Exception ex)
            {
                logFailure?.Invoke(
                    "Pulizia directory Setup differita per '" + runDirectory + "': " + ex.Message);
            }

            if (!CanSafelyTraverseCleanupTree(runDirectory!, logFailure))
                return;
            ScheduleTreeDeleteOnReboot(runDirectory!, logFailure);
        }

        internal static bool ContainsReparsePointInTree(string root)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                FileAttributes attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    return true;
                if ((attributes & FileAttributes.Directory) == 0)
                    continue;

                // Deliberately avoid SearchOption.AllDirectories: it follows junctions.
                foreach (string entry in Directory.EnumerateFileSystemEntries(current))
                    pending.Push(entry);
            }
            return false;
        }

        private static bool CanSafelyTraverseCleanupTree(string root, Action<string>? logFailure)
        {
            try
            {
                ThrowIfReparsePointInAncestry(root);
                if (!ContainsReparsePointInTree(root))
                    return true;
                logFailure?.Invoke("Pulizia directory Setup rifiutata: reparse point presente in '" + root + "'.");
            }
            catch (Exception ex)
            {
                logFailure?.Invoke("Pulizia directory Setup rifiutata per '" + root + "': " + ex.Message);
            }
            return false;
        }

        private static void ScheduleTreeDeleteOnReboot(string root, Action<string>? logFailure)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    ScheduleDeleteOnReboot(file, logFailure);

                var directories = new List<string>(
                    Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories));
                foreach (string directory in directories.OrderByDescending(path => path.Length))
                    ScheduleDeleteOnReboot(directory, logFailure);
            }
            catch (Exception ex)
            {
                logFailure?.Invoke(
                    "Scansione cleanup differito fallita per '" + root + "': " + ex.Message);
            }

            ScheduleDeleteOnReboot(root, logFailure);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(
            string lpExistingFileName,
            string? lpNewFileName,
            int dwFlags);
    }
}

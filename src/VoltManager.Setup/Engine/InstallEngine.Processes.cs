using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace VoltManager.Setup.Engine
{
    public partial class InstallEngine
    {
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
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace VoltManager.Setup.Engine
{
    public partial class InstallEngine
    {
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

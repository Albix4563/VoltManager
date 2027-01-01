using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using VoltManager.Host;

namespace VoltManager.Setup.Engine
{
    internal interface IUninstallSystemOperations
    {
        string AppDataDirectory { get; }
        Task<bool> StopRunningInstalledProcessesAsync(string installDir, CancellationToken cancellationToken);
        bool DirectoryExists(string path);
        bool TryDeleteDirectoryTree(string path, out string error);
        void DeleteStartupTask(UninstallResult result);
        void RemoveShortcuts(UninstallResult result);
        void RemoveRegistryEntries(UninstallResult result);
        void RemoveLanRemoteControlArtifacts(UninstallResult result);
        void RestoreDefaultPowerPlan(string appData, UninstallResult result);
        void DeleteCreatedPowerPlans(string appData, UninstallResult result);
        UninstallCleanupResult DeleteInstallFiles(string installDir, string? trustedPayloadZipPath);
        IReadOnlyList<string> DeleteSwapLeftovers(string installDir, string? trustedPayloadZipPath);
        /// <summary>Deletes AppData except the kept top-level names; returns the names kept.</summary>
        IReadOnlyList<string> DeleteAppDataEntries(string appData, IReadOnlyCollection<string> keep, UninstallResult result);
        IReadOnlyCollection<string> KeptAppDataEntries { get; set; }
        IEnumerable<string> CleanupOwnedTempArtifacts(string currentExecutable);
        IReadOnlyList<string> FindResidualArtifacts(string installDir, string appData, string currentExecutable);
    }

    internal sealed class SystemUninstallSystemOperations : IUninstallSystemOperations
    {
        // HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND); only this denotes an absent rule.
        private const int FirewallRuleNotFoundHResult = unchecked((int)0x80070002);
        private const string FirewallRuleName = "VoltManager LAN Remote Control";
        private const string CertificateSubject = "CN=VoltManager LAN Remote";
        internal const string BalancedPlanGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";

        private string? _appDataDirectory;

        public string AppDataDirectory => _appDataDirectory ??= InteractiveUserProfile.ResolveAppDataDirectory(
            VoltManagerArtifacts.AppDataDirectory, out _interactiveUserDiffers);

        private bool _interactiveUserDiffers;

        public IReadOnlyCollection<string> KeptAppDataEntries { get; set; } = Array.Empty<string>();

        public UninstallCleanupResult DeleteInstallFiles(string installDir, string? trustedPayloadZipPath)
            => InstallManifest.DeleteOwnedEntriesTolerant(installDir, trustedPayloadZipPath);

        public IReadOnlyList<string> DeleteSwapLeftovers(string installDir, string? trustedPayloadZipPath)
            => InstallManifest.DeleteVerifiedSwapLeftovers(installDir, trustedPayloadZipPath);

        public IReadOnlyList<string> DeleteAppDataEntries(
            string appData, IReadOnlyCollection<string> keep, UninstallResult result)
            => UninstallAppData.DeleteEntries(appData, keep, result);

        public void RestoreDefaultPowerPlan(string appData, UninstallResult result)
            => RestoreDefaultPowerPlan(appData, result, RunPowercfg);

        internal static void RestoreDefaultPowerPlan(string appData, UninstallResult result, Func<string, string> runPowercfg)
        {
            try
            {
                string? active = PowerPlanRestore.ParseActiveGuid(runPowercfg("/getactivescheme"));
                if (active == null || (!PowerPlanRestore.ShouldRestore(active, PowerPlanRestore.ReadManagedPlanGuids(appData)) &&
                    !PowerPlanRestore.ShouldRestore(active, PowerPlanRestore.ReadCreatedPlanGuids(appData))))
                    return;
                runPowercfg("/setactive " + BalancedPlanGuid);
                if (!string.Equals(PowerPlanRestore.ParseActiveGuid(runPowercfg("/getactivescheme")),
                        BalancedPlanGuid, StringComparison.OrdinalIgnoreCase))
                    result.AddWarning("Could not re-activate the Windows Balanced power plan.");
            }
            catch (Exception ex)
            {
                result.AddWarning("Power plan restore: " + ex.Message);
            }
        }

        public void DeleteCreatedPowerPlans(string appData, UninstallResult result)
            => DeleteCreatedPowerPlans(appData, result, RunPowercfg);

        internal static void DeleteCreatedPowerPlans(string appData, UninstallResult result, Func<string, string> runPowercfg)
        {
            try
            {
                var created = PowerPlanRestore.ReadCreatedPlanGuids(appData);
                if (created.Count == 0) return;
                foreach (string guid in created.Intersect(ReadInstalledPowerPlans(runPowercfg)))
                {
                    string? active = PowerPlanRestore.ParseActiveGuid(runPowercfg("/getactivescheme"));
                    if (active == null)
                        throw new InvalidOperationException("Could not identify the active power plan.");
                    if (guid == active)
                    {
                        result.AddWarning("The active power plan " + guid + " was not removed.");
                        continue;
                    }
                    try
                    {
                        runPowercfg("/delete " + guid);
                        if (ReadInstalledPowerPlans(runPowercfg).Contains(guid))
                            result.AddWarning("Could not remove power plan " + guid + ".");
                    }
                    catch (Exception ex)
                    {
                        result.AddWarning("Power plan cleanup (" + guid + "): " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                result.AddWarning("Power plan cleanup: " + ex.Message);
            }
        }

        private static IReadOnlyCollection<string> ReadInstalledPowerPlans(Func<string, string> runPowercfg)
        {
            var plans = runPowercfg("/list").Split('\n')
                .Select(PowerPlanRestore.ParseActiveGuid).OfType<string>().ToArray();
            return plans.Length != 0 ? plans : throw new InvalidOperationException("Could not list Windows power plans.");
        }

        private static string RunPowercfg(string arguments)
            => RunPowercfg(arguments, null);

        internal static string RunPowercfg(
            string arguments,
            Func<System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process?>? startProcess)
        {
            // Percorso assoluto in System32 per evitare risoluzioni tramite PATH (S4036).
            string powercfgPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "powercfg.exe");
            var psi = new System.Diagnostics.ProcessStartInfo(powercfgPath, arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
            };
            using (var process = (startProcess ?? System.Diagnostics.Process.Start)(psi))
            {
                if (process == null) throw new InvalidOperationException("Could not start powercfg.");
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(10000))
                {
                    try { process.Kill(); } catch { /* best-effort: timed-out powercfg may already have exited. */ }
                    throw new TimeoutException("powercfg did not exit in time.");
                }
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("powercfg failed with exit code " + process.ExitCode + ".");
                return output.Wait(1000) ? output.Result : throw new TimeoutException("Could not read powercfg output in time.");
            }
        }

        public Task<bool> StopRunningInstalledProcessesAsync(string installDir, CancellationToken cancellationToken)
            => HardenedInstallEngine.StopRunningInstalledProcessesAsync(installDir, cancellationToken);

        public bool DirectoryExists(string path) => Directory.Exists(path);

        public bool TryDeleteDirectoryTree(string path, out string error)
            => InstallEngine.TryDeleteDirectoryTree(path, out error);

        public void DeleteStartupTask(UninstallResult result)
            => HardenedInstallEngine.DeleteStartupTask(result);

        public void RemoveShortcuts(UninstallResult result)
            => HardenedInstallEngine.RemoveShortcuts(result);

        public void RemoveRegistryEntries(UninstallResult result)
            => HardenedInstallEngine.RemoveRegistryEntries(result);

        public void RemoveLanRemoteControlArtifacts(UninstallResult result)
        {
            // Resolve before touching a CurrentUser certificate store: an over-the-shoulder
            // elevation must not delete the administrator's own VoltManager credentials.
            _ = AppDataDirectory;
            RemoveLanRemoteFirewallRule(result);
            if (!_interactiveUserDiffers) RemoveLanRemoteCertificate(result);
            if (_interactiveUserDiffers)
                result.AddWarning("The LAN remote certificate of the signed-in user could not be removed " +
                                  "because setup runs as a different administrator account.");
        }

        public IEnumerable<string> CleanupOwnedTempArtifacts(string currentExecutable)
        {
            // Elevated recursive delete: never follow the user-settable validation root.
            HardenedInstallEngine.DeleteStaleRunDirectories(SetupStaging.DefaultUpdatesRoot, currentExecutable);
            return VoltManagerArtifacts.CleanupOwnedTempArtifacts(Path.GetTempPath(), currentExecutable);
        }

        public IReadOnlyList<string> FindResidualArtifacts(string installDir, string appData, string currentExecutable)
            => HardenedInstallEngine.FindResidualArtifacts(installDir, appData, currentExecutable,
                KeptAppDataEntries, checkCurrentUserCertificate: !_interactiveUserDiffers);

        internal static bool LanRemoteFirewallRuleExists()
        {
            object? policy = null;
            object? rules = null;
            object? rule = null;
            try
            {
                Type? policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: false);
                if (policyType == null) return false;
                policy = Activator.CreateInstance(policyType);
                if (policy == null) return false;
                rules = policyType.InvokeMember("Rules", BindingFlags.GetProperty, null, policy, null);
                if (rules == null) return false;
                rule = rules.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, rules,
                    new object[] { FirewallRuleName });
                return rule != null;
            }
            catch
            {
                // Not found (0x80070002) and unknown errors alike: only a confirmed rule is a residual.
                return false;
            }
            finally
            {
                ReleaseCom(rule);
                ReleaseCom(rules);
                ReleaseCom(policy);
            }
        }

        internal static bool LanRemoteCertificateExists()
        {
            try
            {
                using (var store = new X509Store(StoreName.My, StoreLocation.CurrentUser))
                {
                    store.Open(OpenFlags.ReadOnly);
                    foreach (X509Certificate2 certificate in store.Certificates)
                    {
                        using (certificate)
                            if (string.Equals(certificate.Subject, CertificateSubject, StringComparison.OrdinalIgnoreCase))
                                return true;
                    }
                }
            }
            catch { /* best-effort: residual probing must not fail the uninstall. */ }
            return false;
        }

        private static void RemoveLanRemoteFirewallRule(UninstallResult result)
        {
            object? policy = null;
            object? rules = null;
            try
            {
                Type? policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: false);
                if (policyType == null) return;
                policy = Activator.CreateInstance(policyType);
                if (policy == null) return;
                rules = policyType.InvokeMember("Rules", BindingFlags.GetProperty, null, policy, null);
                if (rules == null) return;
                TryRemoveFirewallRule(result, () =>
                {
                    rules.GetType().InvokeMember(
                        "Remove",
                        BindingFlags.InvokeMethod,
                        null,
                        rules,
                        new object[] { FirewallRuleName });
                });
            }
            catch (Exception ex)
            {
                result.Add("LAN remote firewall cleanup: " + ex.Message);
            }
            finally
            {
                ReleaseCom(rules);
                ReleaseCom(policy);
            }
        }

        internal static void TryRemoveFirewallRule(UninstallResult result, Action removeRule)
        {
            try { removeRule(); }
            catch (TargetInvocationException ex) when (ex.InnerException is COMException com && com.ErrorCode == FirewallRuleNotFoundHResult)
            {
                // Removing an already absent rule is idempotent.
            }
            catch (COMException ex) when (ex.ErrorCode == FirewallRuleNotFoundHResult)
            {
                // Removing an already absent rule is idempotent.
            }
            catch (Exception ex)
            {
                Exception detail = ex is TargetInvocationException { InnerException: COMException com }
                    ? com
                    : ex;
                result.Add("LAN remote firewall cleanup: " + detail.Message);
            }
        }

        private static void RemoveLanRemoteCertificate(UninstallResult result)
        {
            try
            {
                using (var store = new X509Store(StoreName.My, StoreLocation.CurrentUser))
                {
                    store.Open(OpenFlags.ReadWrite);
                    var matches = new List<X509Certificate2>();
                    foreach (X509Certificate2 certificate in store.Certificates)
                    {
                        if (string.Equals(certificate.Subject, CertificateSubject, StringComparison.OrdinalIgnoreCase))
                            matches.Add(certificate);
                    }

                    foreach (X509Certificate2 certificate in matches)
                    {
                        try
                        {
                            // The app persists the key (PersistKeySet); removing only the
                            // certificate would leave the key file under %APPDATA%\Microsoft\Crypto.
                            TryDeletePrivateKey(certificate, result);
                            store.Remove(certificate);
                        }
                        finally { certificate.Dispose(); }
                    }
                }
            }
            catch (Exception ex)
            {
                result.Add("LAN remote certificate cleanup: " + ex.Message);
            }
        }

        internal static void TryDeletePrivateKey(X509Certificate2 certificate, UninstallResult result)
        {
            if (!certificate.HasPrivateKey) return;
            try
            {
                using (RSA? rsa = certificate.GetRSAPrivateKey())
                {
                    switch (rsa)
                    {
                        case RSACng cng:
                            cng.Key.Delete();
                            break;
                        case RSACryptoServiceProvider csp:
                            csp.PersistKeyInCsp = false;
                            csp.Clear();
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                result.AddWarning("LAN remote certificate private key: " + ex.Message);
            }
        }

        private static void ReleaseCom(object? value)
        {
            if (value == null || !Marshal.IsComObject(value)) return;
            try { Marshal.FinalReleaseComObject(value); } catch { /* best-effort: COM cleanup must not mask uninstall results. */ }
        }
    }
}

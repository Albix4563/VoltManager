using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace VoltManager.Setup.Engine
{
    internal static class LegacyLanUpgradeCleanup
    {
        internal const string PriorLanAsset = "wwwroot/remote/index.html";
        private const string FirewallName = "VoltManager LAN Remote Control";
        private const string FirewallDescription = "VoltManager secure LAN remote control";
        private const int RuleNotFound = unchecked((int)0x80070002);

        internal static void AfterSuccessfulInstall(SetupWorkflowResult result, CancellationToken token,
            string? verifiedPriorExecutable, Func<string, bool> installedHasLan,
            Action<string, Action<string>> cleanup, Action<string> warn)
        {
            if (!result.Success || token.IsCancellationRequested || string.IsNullOrEmpty(verifiedPriorExecutable))
                return;

            // Preview setup can install an older signed payload that still offers LAN.
            // Treat a missing/unverifiable replacement differently from an absent LAN bundle.
            TryCleanup(() =>
            {
                if (!installedHasLan(verifiedPriorExecutable!))
                    cleanup(verifiedPriorExecutable!, warn);
            }, "upgrade artifacts", warn);
        }

        internal static bool InstalledHasLan(string executable)
        {
            string webRoot = Path.Combine(Path.GetDirectoryName(executable)!, "wwwroot");
            if (!File.Exists(executable) || !Directory.Exists(webRoot) ||
                UninstallAppData.HasLinkedAncestor(webRoot))
                throw new IOException("The replacement application could not be verified.");

            try
            {
                File.GetAttributes(Path.Combine(webRoot, "remote"));
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        internal static void Cleanup(string previousExecutable, Action<string> warn)
            => Cleanup(previousExecutable, ResolveProvenAppData, OwnedLegacyLanPinFile.Remove,
                RemoveFirewallRule, warn);

        internal static void Cleanup(string previousExecutable, Func<string?> resolveProvenAppData,
            Action<string> removeFile, Action<string, Action<string>> removeFirewall, Action<string> warn)
        {
            string? appData = resolveProvenAppData();
            if (string.IsNullOrEmpty(appData))
            {
                warn("Legacy LAN artifacts retained: setup could not verify the current user's local profile.");
                return;
            }

            foreach (string name in new[] { "remote-control-auth.json", "remote-control-auth.json.tmp" })
                TryCleanup(() => removeFile(Path.Combine(appData!, name)), name, warn);

            TryCleanup(() => removeFirewall(previousExecutable, warn), "firewall rule", warn);
            warn("Any legacy LAN certificate was retained: no previous release recorded its thumbprint.");
        }

        private static string? ResolveProvenAppData()
        {
            if (!InteractiveUserProfile.IsCurrentDesktopUser())
                return null;

            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(profile) || string.IsNullOrEmpty(roaming))
                return null;

            string appData = Path.GetFullPath(Path.Combine(roaming, "VoltManager"));
            string? volume = Path.GetPathRoot(appData);
            if (volume == null || volume.Length != 3 || new DriveInfo(volume).DriveType != DriveType.Fixed ||
                !string.Equals(appData, Path.GetFullPath(InteractiveUserProfile.ComposeAppData(profile)),
                    StringComparison.OrdinalIgnoreCase) || UninstallAppData.HasLinkedAncestor(appData))
                return null;
            return appData;
        }

        private static void TryCleanup(Action cleanup, string detail, Action<string> warn)
        {
            try { cleanup(); }
            catch (Exception ex) { warn("Legacy LAN cleanup (" + detail + "): " + ex.Message); }
        }

        internal static void RemoveMatchingFirewallRule(string previousExecutable,
            IEnumerable<(string Name, string? Description, string? ApplicationPath)> rules,
            Action<string> remove, Action<string> warn)
        {
            // COM removes by name; never use it if the name is shared or belongs to
            // another executable. The old application stored its full executable path.
            var matchingName = rules.Where(rule =>
                string.Equals(rule.Name, FirewallName, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matchingName.Length == 0)
                return;
            if (matchingName.Length != 1 ||
                !string.Equals(matchingName[0].Name, FirewallName, StringComparison.Ordinal) ||
                !string.Equals(matchingName[0].Description, FirewallDescription, StringComparison.Ordinal) ||
                !string.Equals(matchingName[0].ApplicationPath, previousExecutable, StringComparison.OrdinalIgnoreCase))
            {
                warn("Legacy LAN firewall rule was retained: it did not uniquely match the prior installed application.");
                return;
            }

            remove(FirewallName);
        }

        private static void RemoveFirewallRule(string previousExecutable, Action<string> warn)
        {
            Type policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!;
            object policy = Activator.CreateInstance(policyType)!;
            object? rules = null;
            try
            {
                object firewallRules = policyType.InvokeMember("Rules", BindingFlags.GetProperty, null, policy, null)
                    ?? throw new InvalidOperationException("Windows Firewall did not return its rules collection.");
                rules = firewallRules;
                RemoveMatchingFirewallRule(previousExecutable, ReadMatchingNames((IEnumerable)firewallRules),
                    name => firewallRules.GetType().InvokeMember("Remove", BindingFlags.InvokeMethod, null, firewallRules,
                        new object[] { name }), warn);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is COMException com && com.ErrorCode == RuleNotFound)
            {
                // A rule already removed by the previous app during shutdown is not an error.
            }
            catch (COMException ex) when (ex.ErrorCode == RuleNotFound)
            {
                // Win32 can also report the missing rule without a reflection wrapper.
            }
            finally
            {
                ReleaseCom(rules);
                ReleaseCom(policy);
            }
        }

        private static IEnumerable<(string Name, string? Description, string? ApplicationPath)> ReadMatchingNames(IEnumerable rules)
        {
            foreach (object rule in rules)
            {
                try
                {
                    if (ReadProperty(rule, "Name") is string name &&
                        string.Equals(name, FirewallName, StringComparison.OrdinalIgnoreCase))
                        yield return (name, ReadProperty(rule, "Description"), ReadProperty(rule, "ApplicationName"));
                }
                finally { ReleaseCom(rule); }
            }
        }

        private static string? ReadProperty(object instance, string name)
            => instance.GetType().InvokeMember(name, BindingFlags.GetProperty, null, instance, null) as string;

        private static void ReleaseCom(object? instance)
        {
            if (instance != null && Marshal.IsComObject(instance))
                Marshal.ReleaseComObject(instance);
        }
    }
}

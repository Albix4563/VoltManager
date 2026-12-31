using System;
using System.IO;
using System.Security;
using System.Security.Principal;
using VoltManager.Startup;

namespace VoltManager.Setup.Engine;

internal static class SetupStartupTask
{
    internal static SchtasksResult Register(string executable)
        => Register(executable, GetCurrentAccount, arguments => SchtasksRunner.Run(arguments), SetupUpdateLog.Warn);

    internal static SchtasksResult Register(
        string executable,
        Func<string> account,
        Func<string, SchtasksResult> runSchtasks,
        Action<string> warn,
        Func<DirectoryInfo>? createTempDirectory = null,
        Func<string, StartupLocation>? inspect = null)
    {
        try
        {
            inspect ??= StartupLocationPolicy.Inspect;
            SchtasksResult Refused() => new(-1, false, I18n.T("install_target_title"));
            if (inspect(executable) != StartupLocation.Protected) return Refused();
            return StartupTaskDefinition.RegisterXml(StartupTaskDefinition.ForSetup(executable, account()),
                createTempDirectory ?? (() => CreateTempDirectory(executable)),
                args => inspect(executable) == StartupLocation.Protected ? runSchtasks(args) : Refused(), warn);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Keep the existing non-blocking Setup warning when registration fails.
            return new SchtasksResult(-1, false, "Could not prepare startup task XML: " + ex.Message);
        }
    }

    private static string GetCurrentAccount()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.Name;
    }

    // The Setup already checked the install directory before calling this method.
    // It targets .NET Framework 4.8 (no Directory.CreateTempSubdirectory).
    private static DirectoryInfo CreateTempDirectory(string executable)
        => Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(executable)!,
            "VoltManagerStartup-" + Guid.NewGuid().ToString("N")));
}

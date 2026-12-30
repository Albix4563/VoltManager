using System;
using System.IO;
using System.Security;
using System.Text;

namespace VoltManager.Startup;

internal static class StartupTaskDefinition
{
    internal const string Name = "VoltManagerAutostart";
    internal const string AppLogonDelay = "PT15S";
    private const string SetupLogonDelay = "PT30S";

    internal static string ForApp(string executable, string account)
        => BuildXml(executable, account, forSetup: false);

    internal static string ForSetup(string executable, string account)
        => BuildXml(executable, account, forSetup: true);

    private static string BuildXml(string executable, string account, bool forSetup)
    {
        string? user = SecurityElement.Escape(account);
        string? exe = SecurityElement.Escape(executable);
        // Keep the existing triggers and priority. The Setup CLI previously used an
        // unrestricted logon trigger and let Windows supply the default priority.
        string triggerUser = forSetup ? "" : $"\n      <UserId>{user}</UserId>";
        string delay = forSetup ? SetupLogonDelay : AppLogonDelay;
        string priority = forSetup ? "" : "\n    <Priority>5</Priority>";

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>{triggerUser}
                  <Delay>{delay}</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>{priority}
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{exe}</Command>
                  <Arguments>--minimized</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    internal static T RegisterXml<T>(
        string xml,
        Func<DirectoryInfo> createTempDirectory,
        Func<string, T> runSchtasks,
        Action<string> warn)
    {
        DirectoryInfo tempDirectory = createTempDirectory();
        string xmlPath = Path.Combine(tempDirectory.FullName, "task.xml");
        bool created = false;
        try
        {
            // Task Scheduler expects UTF-16. Never overwrite an existing temp file.
            using (var stream = File.Open(xmlPath, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                using var writer = new StreamWriter(stream, Encoding.Unicode);
                writer.Write(xml);
            }
            return runSchtasks($"/create /f /tn \"{Name}\" /xml \"{xmlPath}\"");
        }
        finally
        {
            try
            {
                if (created) File.Delete(xmlPath);
                tempDirectory.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warn($"Pulizia del task XML non riuscita: {ex.Message}");
            }
        }
    }
}

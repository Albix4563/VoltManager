using System.Windows;
using VoltManager.Setup.Engine;

namespace VoltManager.Setup
{
    public partial class App
    {
        private void OnUninstallerExit(object sender, ExitEventArgs e)
        {
            // A staged uninstaller cannot delete itself while its WPF process is
            // alive. Schedule its reboot-time cleanup only at real process exit.
            HardenedInstallEngine.ScheduleTemporaryUninstallerSelfDeleteIfNeeded();
        }
    }
}

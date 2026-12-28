using System.Windows;
using System.Windows.Controls;
using WinForms = System.Windows.Forms;
using VoltManager.Setup.Engine;

namespace VoltManager.Setup.Pages
{
    public partial class OptionsPage : System.Windows.Controls.UserControl
    {
        public bool DesktopShortcut  => ChkDesktop.IsChecked == true;
        public bool StartWithWindows => ChkStartup.IsChecked == true;
        public bool LaunchAfterInstall => ChkLaunch.IsChecked == true;

        /// <summary>Chosen release channel: "stable" (default) or "preview".</summary>
        public string SelectedChannel => InstallOptions.NormalizeChannel(
            RbnPreview.IsChecked == true ? "preview" : "stable");

        /// <summary>Install directory from the UI; never empty (falls back to default).</summary>
        public string GetInstallDir() => InstallOptions.NormalizeInstallDir(TxtDir.Text);

        public OptionsPage(InstallOptions opts)
        {
            InitializeComponent();
            TitleText.Text    = I18n.T("options_title");
            LabelChannel.Text = I18n.T("options_channel");
            RbnStable.Content  = I18n.T("options_channel_stable");
            RbnPreview.Content = I18n.T("options_channel_preview");
            DescStable.Text    = I18n.T("options_channel_stable_d");
            DescPreview.Text   = I18n.T("options_channel_preview_d");
            LabelFolder.Text  = I18n.T("options_folder");
            BtnBrowse.Content = I18n.T("options_browse");
            ChkDesktop.Content  = I18n.T("options_desktop");
            ChkStartup.Content  = I18n.T("options_startup");
            ChkLaunch.Content   = I18n.T("options_launch");
            DescDesktop.Text    = I18n.T("options_desktop_d");
            DescStartup.Text    = I18n.T("options_startup_d");
            DescLaunch.Text     = I18n.T("options_launch_d");

            // Channel choice: stable by default, preview when previously selected.
            bool preview = InstallOptions.NormalizeChannel(opts.UpdateChannel) == "preview";
            RbnStable.IsChecked  = !preview;
            RbnPreview.IsChecked = preview;

            // Always show a concrete default path (never leave the field blank).
            ApplyInstallDir(opts.InstallDir);
            ChkDesktop.IsChecked   = opts.CreateDesktopShortcut;
            ChkStartup.IsChecked   = opts.StartWithWindows;
            ChkLaunch.IsChecked    = opts.LaunchAfterInstall;

            // Re-apply after layout in case a style/template reset the visual Text.
            Loaded += (_, __) =>
            {
                if (string.IsNullOrWhiteSpace(TxtDir.Text))
                    ApplyInstallDir(null);
            };
        }

        private void ApplyInstallDir(string? preferred)
        {
            string path = InstallOptions.NormalizeInstallDir(preferred);
            TxtDir.Text = path;
            // Ensure the caret is at the start so long paths show the drive letter first.
            TxtDir.CaretIndex = 0;
            TxtDir.ScrollToHome();
        }

        public void SetInstallDir(string path) => ApplyInstallDir(path);

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new WinForms.FolderBrowserDialog
            {
                Description = I18n.T("options_folder"),
                SelectedPath = string.IsNullOrWhiteSpace(TxtDir.Text)
                    ? InstallOptions.GetDefaultInstallDir()
                    : TxtDir.Text,
            };
            if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                ApplyInstallDir(dlg.SelectedPath);
        }
    }
}

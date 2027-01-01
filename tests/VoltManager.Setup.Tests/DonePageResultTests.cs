using System.Windows;
using System.Windows.Controls;
using VoltManager.Setup.Engine;
using VoltManager.Setup.Pages;
using VoltManager.Setup.Windows;

namespace VoltManager.Setup.Tests
{
    [Collection(SetupUiCollection.Name)]
    public sealed class DonePageResultTests
    {
        private readonly WpfSetupHost _host;

        public DonePageResultTests(WpfSetupHost host) => _host = host;

        [Theory]
        [InlineData("it", "Disinstallazione non riuscita")]
        [InlineData("en", "Uninstallation failed")]
        [InlineData("es", "Desinstalación fallida")]
        [InlineData("zh-Hans", "卸载失败")]
        public void Failed_uninstall_names_the_operation_and_shows_the_original_detail(string language, string expectedTitle)
        {
            _host.Run(() =>
            {
                try
                {
                    I18n.Initialize(language);
                    const string detail = "Synthetic error\nDetail";
                    var page = new DonePage(null, success: false, errMsg: detail, uninstall: true);
                    Assert.Equal(expectedTitle, Text(page, "TitleText"));
                    Assert.Equal(detail, Text(page, "ErrText"));
                    Assert.Equal(Visibility.Visible, ((Border)page.FindName("ErrCard")).Visibility);
                }
                finally { I18n.Initialize("en"); }
            });
        }

        [Theory]
        [InlineData("it")]
        [InlineData("en")]
        [InlineData("es")]
        [InlineData("zh-Hans")]
        public void Install_failure_and_success_with_notes_keep_their_own_captions(string language)
        {
            _host.Run(() =>
            {
                try
                {
                    I18n.Initialize(language);
                    var failedInstall = new DonePage(null, success: false);
                    Assert.Equal(I18n.T("done_title_err"), Text(failedInstall, "TitleText"));
                    Assert.Equal(Visibility.Collapsed, ((Border)failedInstall.FindName("ErrCard")).Visibility);

                    const string note = "Synthetic note";
                    foreach (var uninstall in new[] { false, true })
                    {
                        var page = new DonePage(null, uninstall: uninstall, warningMsg: note);
                        Assert.Equal(I18n.T(uninstall ? "uninst_done" : "done_title"), Text(page, "TitleText"));
                        Assert.Equal(I18n.T(uninstall ? "uninst_notes" : "done_warning") + "\n" + note, Text(page, "ErrText"));
                    }
                }
                finally { I18n.Initialize("en"); }
            });
        }

        [Theory]
        [InlineData("it")]
        [InlineData("en")]
        [InlineData("es")]
        [InlineData("zh-Hans")]
        public void Uninstall_steps_and_progress_never_use_install_captions(string language)
        {
            _host.Run(() =>
            {
                try
                {
                    I18n.Initialize(language);
                    var window = new SetupWindow(SetupArgs.Parse(new[] { "/uninstall" }));
                    try
                    {
                        var labels = ((Panel)window.FindName("StepPanel")).Children.Cast<Grid>()
                            .Select(tab => ((TextBlock)((Grid)tab.Children[0]).Children[1]).Text).ToArray();
                        Assert.Equal(new[] { I18n.T("uninst_title"), I18n.T("uninst_progress"), I18n.T("uninst_result") }, labels);
                        foreach (string key in new[] { "progress_title", "done_title", "done_title_err" })
                            Assert.DoesNotContain(I18n.T(key), labels);
                        // Detached page: navigating to Progress would start a real uninstall.
                        Assert.Equal(labels[1], ((TextBlock)new ProgressPage(uninstall: true).FindName("TitleText")).Text);
                    }
                    finally { window.Close(); }
                }
                finally { I18n.Initialize("en"); }
            });
        }

        private static string Text(DonePage page, string name) => ((TextBlock)page.FindName(name)).Text;
    }
}

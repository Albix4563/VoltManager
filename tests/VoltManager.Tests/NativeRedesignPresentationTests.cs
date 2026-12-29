using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using VoltManager.Localization;
using VoltManager.Windows;

namespace VoltManager.Tests;

public sealed class NativeRedesignPresentationTests
{
    // BAML, native bindings and control state are checked on Windows without launching
    // VoltManager, showing a window, clicking Confirm or scheduling a system action.
    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("zh")]
    public void Scheduler_validates_the_real_controls_in_each_language(string language) => OnSta(() =>
    {
        var loc = new LocalizationService();
        loc.SetLanguage(language);
        var window = new SchedulePowerActionWindow(loc);
        try
        {
            var hours = Assert.IsType<TextBox>(window.FindName("HoursTextBox"));
            var minutes = Assert.IsType<TextBox>(window.FindName("MinutesTextBox"));
            var confirm = Assert.IsType<Button>(window.FindName("ConfirmButton"));
            var error = Assert.IsType<TextBlock>(window.FindName("ErrorLabel"));

            Assert.Equal(language, loc.CurrentLanguage);
            Assert.Equal(loc.T("Schedule_CustomTitle"), window.Title);
            Assert.Equal(loc.T("Schedule_Confirm"), confirm.Content);
            Assert.Equal(TimeSpan.FromMinutes(30), window.SelectedDelay);
            Assert.True(confirm.IsEnabled);

            minutes.Text = "60";
            Assert.False(confirm.IsEnabled);
            Assert.Equal(Visibility.Visible, error.Visibility);
            Assert.Equal(loc.T("Schedule_InvalidMinutes"), error.Text);
            hours.Text = "168";
            minutes.Text = "1";
            Assert.False(confirm.IsEnabled); // seven days plus a minute
            minutes.Text = "0";
            Assert.True(confirm.IsEnabled);
            Assert.Equal(TimeSpan.FromDays(7), window.SelectedDelay);
            Assert.Equal(Visibility.Collapsed, error.Visibility);
            Assert.False(confirm.IsDefault); // Enter is not a new shutdown shortcut
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Tray_loads_its_templates_without_initializing_the_tray_or_any_power_service() => OnSta(() =>
    {
        var menu = new ContextMenu();
        menu.Resources.Source = new Uri("/VoltManager;component/Shell/TrayMenuStyles.xaml", UriKind.Relative);
        var branch = new MenuItem { Header = "Branch" };
        var leaf = new MenuItem { Header = "Leaf", IsCheckable = true, IsChecked = true };
        branch.Items.Add(leaf);
        menu.Items.Add(branch);

        menu.ApplyTemplate();
        branch.ApplyTemplate();
        leaf.ApplyTemplate();
        if (SystemParameters.HighContrast)
        {
            Assert.NotSame(menu.Resources["TrayBranch"], branch.Template);
            Assert.NotSame(menu.Resources["TrayLeaf"], leaf.Template);
        }
        else
        {
            var branchTemplate = Assert.IsType<ControlTemplate>(branch.Template);
            var leafTemplate = Assert.IsType<ControlTemplate>(leaf.Template);
            Assert.Same(menu.Resources["TrayBranch"], branchTemplate);
            Assert.Same(menu.Resources["TrayLeaf"], leafTemplate);
            Assert.IsType<Popup>(branchTemplate.FindName("PART_Popup", branch));
            Assert.Null(leafTemplate.FindName("PART_Popup", leaf));
        }
    });

    private static void OnSta(Action check)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { check(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Detached WPF test timed out.");
        failure?.Throw();
    }
}

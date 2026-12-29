using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using VoltManager.Setup.Engine;
using VoltManager.Setup.Pages;
using VoltManager.Setup.Windows;

namespace VoltManager.Setup.Tests
{
    // Localization is process-wide. Other test classes must not change it mid-measure.
    [CollectionDefinition("Localized setup layout", DisableParallelization = true)]
    public sealed class LocalizedSetupLayoutCollection { }

    [Collection("Localized setup layout")]
    public sealed class WizardLayoutTests
    {
        public static IEnumerable<object[]> Viewports()
        {
            foreach (var size in new[] { new Size(680, 460), new Size(900, 600),
                new Size(1366, 768), new Size(1440, 900), new Size(1920, 1080) })
            foreach (var factor in new[] { 1.0, 1.5 })
                yield return new object[] { size.Width, size.Height, factor };
        }

        [Theory]
        [MemberData(nameof(Viewports))]
        public void Pages_fit_the_logical_work_area_and_keep_commands_reachable(
            double pixelsWide, double pixelsHigh, double scale)
        {
            WpfSetupHost.Run(() =>
            {
                try
                {
                    foreach (var language in new[] { "it", "en", "es", "zh" })
                    {
                        I18n.Initialize(language);
                        var shell = new SetupWindow(SetupArgs.Parse(Array.Empty<string>()));
                        try
                        {
                            var size = new Size(Math.Min(shell.Width, pixelsWide / scale),
                                Math.Min(shell.Height, pixelsHigh / scale));
                            var root = (FrameworkElement)shell.Content;
                            var footer = (Border)shell.FindName("Footer");
                            var host = (ContentControl)shell.FindName("PageHost");
                            var steps = (UniformGrid)shell.FindName("StepPanel");
                            var next = (Button)shell.FindName("BtnNext");
                            var cancel = (Button)shell.FindName("BtnCancel");
                            var back = (Button)shell.FindName("BtnBack");
                            // Exercise the longest footer without clicking any wizard command.
                            back.Content = I18n.T("btn_back");
                            back.Visibility = Visibility.Visible;
                            next.Content = I18n.T("btn_install");
                            var opts = new InstallOptions();
                            var progress = new ProgressPage();
                            progress.SetStatus(new string('x', 350), 42);
                            var issue = string.Join("\n", Enumerable.Repeat("Synthetic warning", 30));

                            // Assign detached pages directly. Navigating to Progress would start real work.
                            foreach (UserControl page in new UserControl[] { new WelcomePage(),
                                new OptionsPage(opts), progress, new DonePage(opts),
                                new UninstallConfirmPage(), new DonePage(null, false, issue),
                                new DonePage(null, true, null, uninstall: true, warningMsg: issue) })
                            {
                                host.Content = page;
                                Arrange(root, size);
                                var scroll = Assert.IsType<ScrollViewer>(page.Content);
                                Assert.Equal(PanningMode.VerticalOnly, scroll.PanningMode);
                                Assert.Equal(ScrollBarVisibility.Disabled, scroll.HorizontalScrollBarVisibility);
                                Assert.True(scroll.ViewportHeight > 0);
                                Assert.InRange(scroll.ScrollableWidth, 0, 1);
                                Within(footer, root);
                                Within(steps, root);
                                foreach (var button in new[] { back, cancel, next }) Within(button, footer);
                                Assert.True(Right(back, footer) <= Left(cancel, footer) + 1);
                                Assert.True(Right(cancel, footer) <= Left(next, footer) + 1);
                                Assert.True(steps.TranslatePoint(new Point(0, steps.ActualHeight), root).Y
                                    <= host.TranslatePoint(new Point(), root).Y + 1);
                                Assert.True(host.TranslatePoint(new Point(0, host.ActualHeight), root).Y
                                    <= footer.TranslatePoint(new Point(), root).Y + 1);
                                foreach (TextBlock text in VisibleText(steps)) Within(text, steps);
                                foreach (TextBlock text in VisibleText(page))
                                {
                                    // Vertical overflow is intentional; the entire text must fit horizontally.
                                    Assert.True(Left(text, scroll) >= -1 && Right(text, scroll) <= scroll.ActualWidth + 1,
                                        page.GetType().Name + ": " + text.Name);
                                }
                                if (page is DonePage && ((Border)page.FindName("ErrCard")).Visibility == Visibility.Visible)
                                {
                                    Assert.True(scroll.ScrollableHeight > 0);
                                    scroll.ScrollToEnd();
                                    root.UpdateLayout();
                                    Assert.InRange(Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight), 0, 1);
                                }
                            }
                        }
                        finally { shell.Close(); }
                    }
                }
                finally { I18n.Initialize("en"); }
            });
        }

        [Theory]
        [InlineData(680, 460, 1.0, "it")]
        [InlineData(680, 460, 1.5, "es")]
        [InlineData(900, 600, 1.5, "zh")]
        [InlineData(1366, 768, 1.5, "en")]
        public void Updater_keeps_status_steps_and_failure_commands_reachable(
            double width, double height, double scale, string language)
        {
            WpfSetupHost.Run(() =>
            {
                I18n.Initialize(language);
                var updater = new UpdateWindow();
                try
                {
                    var root = (Grid)updater.Content;
                    var size = new Size(Math.Min(updater.Width, width / scale), height / scale);
                    var close = (Button)updater.FindName("CloseButton");
                    var footer = (Border)updater.FindName("Footer");
                    var scroll = (ScrollViewer)updater.FindName("ContentScroll");
                    updater.SetWaitingForProceed();
                    Arrange(root, size);
                    Within(close, footer);
                    Assert.Equal(I18n.T("btn_cancel"), close.Content);
                    updater.SetUpdateStarted();
                    Assert.Equal(Visibility.Collapsed, close.Visibility);
                    updater.ReportStage(2, "Synthetic stage");
                    var steps = (StackPanel)updater.FindName("StagesPanel");
                    Assert.Equal(4, steps.Children.OfType<Grid>().Count());
                    Assert.Equal("Synthetic stage", ((TextBlock)updater.FindName("CurrentStatusText")).Text);
                    updater.ShowFailure(new InvalidOperationException(string.Join("\n",
                        Enumerable.Repeat("Synthetic error", 40))),
                        () => throw new InvalidOperationException("The test must not execute a retry."));
                    Arrange(root, size);
                    Assert.True(scroll.ScrollableHeight > 0);
                    Assert.InRange(scroll.ScrollableWidth, 0, 1);
                    Within(footer, root);
                    Within(close, footer);
                    Within((Button)updater.FindName("LogButton"), footer);
                    Within((Button)updater.FindName("RetryLaunchButton"), footer);
                    Assert.Equal(Visibility.Collapsed, ((ProgressBar)updater.FindName("BusyIndicator")).Visibility);
                }
                finally
                {
                    updater.SetWaitingForProceed();
                    updater.Close();
                    I18n.Initialize("en");
                }
            });
        }

        [Fact]
        public void Result_keeps_completion_warning_and_failure_distinct()
        {
            WpfSetupHost.Run(() =>
            {
                var done = new DonePage(null);
                var warning = new DonePage(null, true, warningMsg: "Synthetic note");
                var failed = new DonePage(null, false, "Synthetic error");
                Assert.Same(done.FindResource("AccentBrush"), ((Border)done.FindName("Ring")).BorderBrush);
                Assert.Equal(Visibility.Collapsed, ((Border)done.FindName("ErrCard")).Visibility);
                Assert.Same(warning.FindResource("WarningBrush"), ((Border)warning.FindName("ErrCard")).BorderBrush);
                Assert.Same(failed.FindResource("DangerBrush"), ((Border)failed.FindName("ErrCard")).BorderBrush);
                Assert.NotEqual(((TextBlock)done.FindName("TitleText")).Text, ((TextBlock)failed.FindName("TitleText")).Text);
            });
        }

        private static void Arrange(FrameworkElement root, Size size)
        {
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
        }

        private static IEnumerable<TextBlock> VisibleText(DependencyObject node)
        {
            if (node is UIElement element && element.Visibility != Visibility.Visible) yield break;
            if (node is TextBlock text && !string.IsNullOrEmpty(text.Text)) yield return text;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                foreach (var child in VisibleText(VisualTreeHelper.GetChild(node, i))) yield return child;
        }

        private static double Left(FrameworkElement item, FrameworkElement container)
            => item.TranslatePoint(new Point(), container).X;

        private static double Right(FrameworkElement item, FrameworkElement container)
            => item.TranslatePoint(new Point(item.ActualWidth, 0), container).X;

        private static void Within(FrameworkElement item, FrameworkElement container)
        {
            var top = item.TranslatePoint(new Point(), container).Y;
            Assert.True(item.ActualWidth > 0 && item.ActualHeight > 0);
            Assert.InRange(Left(item, container), -1, container.ActualWidth);
            Assert.InRange(Right(item, container), 0, container.ActualWidth + 1);
            Assert.InRange(top, -1, container.ActualHeight);
            Assert.InRange(top + item.ActualHeight, 0, container.ActualHeight + 1);
        }
    }
}

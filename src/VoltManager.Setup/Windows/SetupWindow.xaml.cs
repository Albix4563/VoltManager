using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoltManager.Setup.Engine;
using VoltManager.Setup.Pages;

namespace VoltManager.Setup.Windows
{
    public partial class SetupWindow : Window
    {
        private readonly SetupArgs _args;
        private readonly InstallOptions _opts = new InstallOptions();
        private readonly HardenedInstallEngine _engine = new HardenedInstallEngine();
        private WelcomePage? _welcome;
        private OptionsPage? _options;
        private ProgressPage? _progress;
        private DonePage? _done;
        private enum Step { Welcome, Options, Progress, Done }
        private Step _current;
        private readonly bool _isUninstall;
        private UninstallConfirmPage? _uninstallConfirm;
        // Closing mid-operation would leave a half-removed install with no uninstaller.
        private bool _operationRunning;
        private string[] _stepLabels = Array.Empty<string>();

        public SetupWindow(SetupArgs args)
        {
            _args = args;
            _isUninstall = args.Mode == SetupMode.Uninstall;
            InitializeComponent();
            WindowWorkArea.Attach(this);
            Closing += (_, e) => e.Cancel = _operationRunning;
            AutomationProperties.SetName(BtnMin, I18n.T("btn_minimize"));
            AutomationProperties.SetName(BtnClose, I18n.T("btn_close"));
            SetOperationRunning(false);
            LoadLogo();
            VersionText.Text = "v" + App.GetVersion();
            BuildSteps();
            NavigateTo(Step.Welcome);
        }

        private void LoadLogo()
        {
            try
            {
                var uri = new Uri("/VoltManagerSetup;component/Assets/voltmanager.ico", UriKind.Relative);
                using var stream = Application.GetResourceStream(uri).Stream;
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                LogoBrush.ImageSource = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Unable to load setup logo: " + ex.Message);
            }
        }

        private void BuildSteps()
        {
            _stepLabels = _isUninstall
                ? new[] { I18n.T("uninst_title"), I18n.T("uninst_progress"), I18n.T("uninst_result") }
                : new[] { I18n.T("welcome_title"), I18n.T("options_title"), I18n.T("progress_title"), I18n.T("done_title") };
            StepPanel.Children.Clear();
            for (int i = 0; i < _stepLabels.Length; i++)
                StepPanel.Children.Add(BuildStepTab(i, _stepLabels[i]));
        }

        private Grid BuildStepTab(int idx, string text)
        {
            var tab = new Grid
            {
                MinHeight = 38,
                Margin = new Thickness(0, 0, 4, 0),
                Tag = idx
            };

            var content = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 6, 8, 8)
            };

            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var badge = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(4),
                Background = (Brush)FindResource("SurfaceHighBrush"),
                BorderBrush = (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true
            };

            var num = new TextBlock
            {
                Text = (idx + 1).ToString(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Consolas"),
                Foreground = (Brush)FindResource("TextMutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.Child = num;

            var lbl = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(5, 0, 0, 0)
            };

            content.Children.Add(badge);
            Grid.SetColumn(lbl, 1);
            content.Children.Add(lbl);

            var underline = new Border
            {
                Height = 2,
                Background = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Bottom,
                SnapsToDevicePixels = true
            };

            tab.Children.Add(content);
            tab.Children.Add(underline);
            return tab;
        }

        private void HighlightStep(int stepIdx)
        {
            for (int i = 0; i < StepPanel.Children.Count; i++)
            {
                var tab = (Grid)StepPanel.Children[i];
                var content = (Grid)tab.Children[0];
                var badge = (Border)content.Children[0];
                var num = (TextBlock)badge.Child;
                var lbl = (TextBlock)content.Children[1];
                var underline = (Border)tab.Children[1];
                bool active = i == stepIdx;
                bool done = i < stepIdx;
                tab.Background = active ? (Brush)FindResource("AccentSoftBrush") : Brushes.Transparent;
                bool dangerActive = active && _isUninstall && stepIdx == 0;

                if (dangerActive)
                {
                    tab.Background = (Brush)FindResource("DangerSoftBrush");
                    badge.Background = (Brush)FindResource("DangerBrush");
                    badge.BorderBrush = (Brush)FindResource("DangerBrush");
                    num.Text = (i + 1).ToString();
                    num.Foreground = (Brush)FindResource("OnAccentBrush");
                    lbl.Foreground = (Brush)FindResource("TextPrimaryBrush");
                    lbl.FontWeight = FontWeights.SemiBold;
                    underline.Background = (Brush)FindResource("DangerBrush");
                }
                else if (active)
                {
                    badge.Background = (Brush)FindResource("AccentBrush");
                    badge.BorderBrush = (Brush)FindResource("AccentBrush");
                    num.Text = (i + 1).ToString();
                    num.Foreground = (Brush)FindResource("OnAccentBrush");
                    lbl.Foreground = (Brush)FindResource("TextPrimaryBrush");
                    lbl.FontWeight = FontWeights.SemiBold;
                    underline.Background = (Brush)FindResource("AccentDimBrush");
                }
                else if (done)
                {
                    badge.Background = (Brush)FindResource("AccentSoftBrush");
                    badge.BorderBrush = (Brush)FindResource("AccentBrush");
                    num.Text = "✓";
                    num.Foreground = (Brush)FindResource("AccentDimBrush");
                    lbl.Foreground = (Brush)FindResource("TextSecondaryBrush");
                    lbl.FontWeight = FontWeights.Normal;
                    underline.Background = Brushes.Transparent;
                }
                else
                {
                    badge.Background = (Brush)FindResource("SurfaceHighBrush");
                    badge.BorderBrush = (Brush)FindResource("BorderBrush");
                    num.Text = (i + 1).ToString();
                    num.Foreground = (Brush)FindResource("TextMutedBrush");
                    lbl.Foreground = (Brush)FindResource("TextMutedBrush");
                    lbl.FontWeight = FontWeights.Normal;
                    underline.Background = Brushes.Transparent;
                }
            }

            if (stepIdx >= 0 && stepIdx < _stepLabels.Length)
                HeaderText.Text = (_isUninstall ? "VoltManager  ·  " : "VoltManager Setup  ·  ") + _stepLabels[stepIdx];
        }

        private void NavigateTo(Step step)
        {
            _current = step;
            BtnBack.Visibility = Visibility.Collapsed;
            BtnNext.Style = (Style)FindResource(_isUninstall && step == Step.Welcome ? "DangerBtn" : "PrimaryBtn");

            if (_isUninstall)
            {
                NavigateUninstall(step);
                return;
            }

            switch (step)
            {
                case Step.Welcome:
                    _welcome = new WelcomePage();
                    PageHost.Content = _welcome;
                    HighlightStep(0);
                    BtnCancel.Content = I18n.T("btn_cancel");
                    BtnCancel.Visibility = Visibility.Visible;
                    BtnNext.Content = I18n.T("btn_next");
                    BtnNext.IsEnabled = true;
                    break;
                case Step.Options:
                    _options = new OptionsPage(_opts);
                    PageHost.Content = _options;
                    HighlightStep(1);
                    BtnBack.Visibility = Visibility.Visible;
                    BtnBack.Content = I18n.T("btn_back");
                    BtnCancel.Visibility = Visibility.Visible;
                    BtnNext.Content = I18n.T("btn_install");
                    break;
                case Step.Progress:
                    _progress = new ProgressPage();
                    PageHost.Content = _progress;
                    HighlightStep(2);
                    BtnBack.Visibility = Visibility.Collapsed;
                    BtnCancel.Visibility = Visibility.Collapsed;
                    BtnNext.IsEnabled = false;
                    BtnNext.Content = I18n.T("btn_install");
                    _ = StartInstall();
                    break;
                case Step.Done:
                    _done = new DonePage(_opts);
                    PageHost.Content = _done;
                    HighlightStep(3);
                    BtnCancel.Visibility = Visibility.Collapsed;
                    BtnNext.IsEnabled = true;
                    BtnNext.Content = I18n.T("btn_finish");
                    break;
            }
        }

        private void NavigateUninstall(Step step)
        {
            switch (step)
            {
                case Step.Welcome:
                    _uninstallConfirm = new UninstallConfirmPage();
                    PageHost.Content = _uninstallConfirm;
                    HighlightStep(0);
                    BtnCancel.Content = I18n.T("btn_cancel");
                    BtnCancel.Visibility = Visibility.Visible;
                    BtnNext.Content = I18n.T("btn_uninstall");
                    BtnNext.IsEnabled = true;
                    break;
                case Step.Progress:
                    _progress = new ProgressPage(uninstall: true);
                    PageHost.Content = _progress;
                    HighlightStep(1);
                    BtnCancel.Visibility = Visibility.Collapsed;
                    BtnNext.IsEnabled = false;
                    BtnNext.Content = I18n.T("btn_uninstall");
                    _ = StartUninstall();
                    break;
                case Step.Done:
                    _done = new DonePage(null, uninstall: true);
                    PageHost.Content = _done;
                    HighlightStep(2);
                    BtnCancel.Visibility = Visibility.Collapsed;
                    BtnNext.IsEnabled = true;
                    BtnNext.Content = I18n.T("btn_close");
                    break;
            }
        }

        private async System.Threading.Tasks.Task StartInstall()
        {
            try
            {
                _engine.Progress += (msg, pct) =>
                    Dispatcher.Invoke(() => _progress?.SetStatus(msg, pct));
                bool ok = true;
                string? errMsg = null;
                SetOperationRunning(true);
                try
                {
                    _opts.InstallDir = InstallOptions.NormalizeInstallDir(_options?.GetInstallDir() ?? _opts.InstallDir);
                    _opts.CreateDesktopShortcut = _options?.DesktopShortcut ?? true;
                    _opts.StartWithWindows = _options?.StartWithWindows ?? false;
                    _opts.LaunchAfterInstall = _options?.LaunchAfterInstall ?? true;
                    _opts.UpdateChannel = _options?.SelectedChannel ?? _opts.UpdateChannel;
                    await _engine.InstallAsync(_opts, App.GetVersion());
                }
                catch (Exception ex)
                {
                    ok = false;
                    errMsg = ex.Message;
                    SetupUpdateLog.Error("Interactive install failed: " + ex);
                }
                finally
                {
                    SetOperationRunning(false);
                }
                string? warningMsg = ok && _engine.LastOperationResult?.HasWarnings == true
                    ? _engine.LastOperationResult.WarningSummary
                    : null;
                _done = new DonePage(_opts, ok, errMsg, warningMsg: warningMsg);
                BtnNext.IsEnabled = true;
                BtnNext.Content = I18n.T("btn_finish");
                _current = Step.Done;
                HighlightStep(3);
                PageHost.Content = _done;
                BtnCancel.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                SetupUpdateLog.Error("Interactive install UI completion failed: " + ex);
            }
        }

        private async System.Threading.Tasks.Task StartUninstall()
        {
            try
            {
                _engine.Progress += (msg, pct) =>
                    Dispatcher.Invoke(() => _progress?.SetStatus(msg, pct));
                bool ok = true;
                string? err = null;
                string? notes = null;
                SetOperationRunning(true);
                try
                {
                    _engine.PurgeUserData = _args.PurgeUserData || _uninstallConfirm?.PurgeUserData == true;
                    var result = await _engine.UninstallAsync(_args.TargetDir);
                    ok = result.Success;
                    if (!ok) err = result.Summary;
                    if (result.Warnings.Count > 0) notes = string.Join("\n", result.Warnings);
                }
                catch (Exception ex)
                {
                    ok = false;
                    err = ex.Message;
                    SetupUpdateLog.Error("Interactive uninstall failed: " + ex);
                }
                finally
                {
                    SetOperationRunning(false);
                }
                _done = new DonePage(null, ok, err, uninstall: true, warningMsg: notes);
                BtnNext.IsEnabled = true;
                BtnNext.Content = I18n.T("btn_close");
                _current = Step.Done;
                HighlightStep(2);
                PageHost.Content = _done;
            }
            catch (Exception ex)
            {
                SetupUpdateLog.Error("Interactive uninstall UI completion failed: " + ex);
            }
        }

        private void SetOperationRunning(bool running)
        {
            _operationRunning = running;
            // The managed Closing guard would refuse the exit anyway: the visible
            // control must not offer an action the window cannot honour.
            BtnClose.IsEnabled = !running;
            BtnClose.ToolTip = running ? I18n.T("progress_wait") : I18n.T("btn_close");
        }

        private void BtnNext_Click(object sender, RoutedEventArgs e)
        {
            if (_isUninstall)
            {
                switch (_current)
                {
                    case Step.Welcome: NavigateTo(Step.Progress); break;
                    case Step.Done: Close(); break;
                }
                return;
            }
            switch (_current)
            {
                case Step.Welcome: NavigateTo(Step.Options); break;
                case Step.Options:
                    if (ValidateSelectedInstallTarget())
                        NavigateTo(Step.Progress);
                    break;
                case Step.Done: _done?.LaunchIfRequested(); Close(); break;
            }
        }

        private bool ValidateSelectedInstallTarget()
        {
            if (_options == null) return false;
            string path = _options.GetInstallDir();
            InstallTargetValidationResult validation = InstallTargetValidator.ValidateInstallTarget(path);
            if (validation.Ok) return true;

            if (!string.IsNullOrWhiteSpace(validation.SuggestedPath))
            {
                MessageBoxResult choice = MessageBox.Show(
                    string.Format(I18n.T("install_target_suggest"), validation.Reason, validation.SuggestedPath),
                    I18n.T("install_target_title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (choice == MessageBoxResult.Yes)
                {
                    _options.SetInstallDir(validation.SuggestedPath!);
                    return true;
                }
                return false;
            }

            MessageBox.Show(
                string.Format(I18n.T("install_target_invalid"), validation.Reason),
                I18n.T("install_target_title"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            if (_current == Step.Options) NavigateTo(Step.Welcome);
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
        private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                    // Ignore when mouse button is released before DragMove takes capture.
                }
            }
        }
    }
}

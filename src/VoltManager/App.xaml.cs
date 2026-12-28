using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Reliability;
using VoltManager.Host;
using VoltManager.Shell;
using VoltManager.Shell.Validation;

namespace VoltManager;

internal readonly record struct ColdStartSchedule(
    bool IsColdStart,
    TimeSpan PowerPlanPollDelay,
    TimeSpan HeavyAppsDelay,
    TimeSpan AppProfilesDelay,
    TimeSpan BatteryHistoryDelay,
    TimeSpan WidgetInitialDelay,
    TimeSpan WidgetStaggerDelay,
    TimeSpan PostStartupTrimDelay);

public partial class App : Application
{
    private readonly SingleInstanceHost _singleInstance = new();
    private readonly WebViewEnvironmentHost _webViews = new();
    private RemoteCommandService? _remoteCommands;
    internal ProcessMemoryTrimmer MemoryTrimmer { get; } = new();
    private MainWindow? _mainWindow;

    public Task<CoreWebView2Environment> WebViewEnvironment => _webViews.Environment;

    internal Task<CoreWebView2Environment> RecoverWebViewEnvironment(Task<CoreWebView2Environment> failed)
        => _webViews.RecoverWebViewEnvironment(failed);

    internal Task PrepareWebViewCacheAsync(Microsoft.Web.WebView2.Wpf.WebView2 view)
        => _webViews.PrepareWebViewCacheAsync(view);

    private IReadOnlyList<int> GetWebViewProcessIds() => _webViews.GetProcessIds(Dispatcher);

    public void SetupJumpListPublic() => SetupJumpList();

    private void SetupJumpList() => JumpListService.Rebuild(this, Loc);

    internal void ApplyRemoteCommand(string key) => RemoteCommandDispatcher.Dispatch(this, key,
        () => Dispatcher.Invoke(() => _mainWindow?.ShowSchedulerFromTray()));

    protected override void OnStartup(StartupEventArgs e)
    {
        StartupValidationProbe.Mark("app_start");
        // Init logging + global handlers first so anything below is captured.
        Logger.Init();
        HookGlobalExceptionHandlers();

        try
        {
            StartupCore(e);
        }
        catch (Exception ex)
        {
            // Startup failure leaves no usable app; log, tell the user where the
            // log is, and shut down cleanly instead of dying with a raw crash.
            Logger.Error("Fatal error during startup", ex);
            try
            {
                var fallbackLoc = new LocalizationService();
                try { fallbackLoc.Initialize(new AppSettings()); } catch { /* best-effort: startup error reporting must still continue. */ }
                MessageBox.Show(
                    fallbackLoc.T("Dialog_StartupFailed",
                        Logger.LogFilePath ?? fallbackLoc.T("UpdatePrompt_ND"),
                        ex.Message),
                    fallbackLoc.T("Dialog_VoltManagerTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { /* never let the dialog mask the original failure */ }
            Shutdown(AppExitCodes.StartupFailure);
        }
    }

    private static void HookGlobalExceptionHandlers()
    {
        // UI-thread unhandled exceptions are owned exclusively by App.Reliability
        // (fatal shutdown + crash diagnostic). Do not register a second
        // DispatcherUnhandledException handler that would MessageBox-and-continue.

        // Background-thread exceptions are fatal to the process; log before exit.
        // Crash diagnostic for domain unhandled is also captured by App.Reliability.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                Logger.Error("Unhandled exception (terminating: " + args.IsTerminating + ")", ex);
            else
                Logger.Error("Unhandled non-CLR exception (terminating: " + args.IsTerminating + ")");
        };

        // Faulted Tasks whose exception was never observed: log and swallow.
        // These are not classified as fatal — they may be abandoned background work.
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };
    }

    public void ShowMainWindow() => Dispatcher.Invoke(() => _mainWindow?.ShowFromTray());
}

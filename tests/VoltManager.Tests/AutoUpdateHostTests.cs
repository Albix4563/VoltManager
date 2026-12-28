using System.Diagnostics;
using System.Net;
using System.Net.Http;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Features.Settings;
using VoltManager.Features.Updates;

namespace VoltManager.Tests;

public sealed class AutoUpdateHostTests
{
    private const string InstallerUrl = "https://example.invalid/setup.exe";

    private static UpdateInfo SampleUpdate(string? url = InstallerUrl, string version = "2.0.0")
        => new() { UpdateAvailable = true, LatestVersion = version, DownloadUrl = url };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private static (AutoUpdateHost Host, UpdateCoordinator Coordinator, UpdateService Updates, HttpClient Http) CreateHost(
        SettingsService settings,
        Func<HttpRequestMessage, HttpResponseMessage>? respond = null,
        Func<ProcessStartInfo, Process?>? startProcess = null,
        Func<bool>? isForeground = null,
        Func<UpdateInfo, bool>? tryPush = null,
        Func<UpdateInfo, (UpdatePromptAction, int)>? showPrompt = null,
        Action<Exception>? showError = null,
        Action? exit = null,
        TimeSpan? toastDelay = null)
    {
        var http = new HttpClient(new StubHandler(respond ?? (_ => new HttpResponseMessage(HttpStatusCode.NotFound))));
        var fs = new TestUpdateFileSystem();
        var updates = new UpdateService(settings, http, fs, TimeSpan.FromSeconds(5), () => "1.9.0", ownsHttpClient: false);
        var coordinator = new UpdateCoordinator(updates, settings, () => false);
        coordinator.Start();
        var launcher = new UpdateInstallerLauncher(startProcess: startProcess ?? (_ => Process.GetCurrentProcess()), _ => { }, _ => { });
        var host = new AutoUpdateHost(
            settings,
            new LocalizationService(),
            updates,
            coordinator,
            launcher,
            new AutoUpdateWindowOps
            {
                IsInForeground = isForeground ?? (() => false),
                TryPushUpdateAvailable = tryPush ?? (_ => false),
                ShowPrompt = showPrompt ?? (_ => (UpdatePromptAction.Dismiss, 0)),
                ShowError = showError ?? (_ => { }),
                ExitForUpdate = exit ?? (() => { }),
                Dispatch = action => _ = action(),
                GetPalette = () => "palette",
            },
            toastDelay ?? TimeSpan.FromMilliseconds(15));
        return (host, coordinator, updates, http);
    }

    [Fact]
    public async Task Silent_install_prepares_without_pushing_event_or_prompt()
    {
        var settings = TestSettings.Create();
        settings.Update(s => { s.AutoUpdates.Enabled = true; s.AutoUpdates.SilentInstallEnabled = true; });
        var errors = new List<Exception>();
        int pushed = 0, prompted = 0;

        var (host, coordinator, updates, http) = CreateHost(
            settings,
            showError: errors.Add,
            isForeground: () => true,
            tryPush: _ => { pushed++; return true; },
            showPrompt: _ => { prompted++; return (UpdatePromptAction.Dismiss, 0); });
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;

        await host.HandleUpdateAvailableAsync(SampleUpdate());

        Assert.Single(errors);
        Assert.Equal(0, pushed);
        Assert.Equal(0, prompted);
    }

    [Fact]
    public async Task Foreground_without_silent_install_pushes_event_instead_of_prompt()
    {
        var settings = TestSettings.Create();
        settings.Update(s => { s.AutoUpdates.Enabled = true; s.AutoUpdates.SilentInstallEnabled = false; });
        int requested = 0, pushed = 0, prompted = 0;

        var (host, coordinator, updates, http) = CreateHost(
            settings,
            respond: _ => { requested++; return new HttpResponseMessage(HttpStatusCode.NotFound); },
            isForeground: () => true,
            tryPush: _ => { pushed++; return true; },
            showPrompt: _ => { prompted++; return (UpdatePromptAction.Dismiss, 0); });
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;

        await host.HandleUpdateAvailableAsync(SampleUpdate());

        Assert.Equal(0, requested);
        Assert.Equal(1, pushed);
        Assert.Equal(0, prompted);
    }

    [Fact]
    public async Task Background_without_silent_install_shows_prompt_and_is_not_reentrant()
    {
        var settings = TestSettings.Create();
        settings.Update(s => { s.AutoUpdates.Enabled = true; s.AutoUpdates.SilentInstallEnabled = false; });
        int prompts = 0;

        AutoUpdateHost? self = null;
        Task? nested = null;
        var (host, coordinator, updates, http) = CreateHost(
            settings,
            isForeground: () => false,
            showPrompt: info =>
            {
                prompts++;
                if (prompts == 1)
                    nested = self!.ShowBackgroundUpdatePromptAsync(info);
                return (UpdatePromptAction.Dismiss, 0);
            });
        self = host;
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;

        await self.HandleUpdateAvailableAsync(SampleUpdate());
        if (nested != null) await nested;

        Assert.Equal(1, prompts);
    }

    [Fact]
    public async Task Prompt_actions_route_to_install_snooze_and_skip()
    {
        var settings = TestSettings.Create();
        var errors = new List<Exception>();
        var actions = new Queue<(UpdatePromptAction, int)>([
            (UpdatePromptAction.Install, 0),
            (UpdatePromptAction.Snooze, 60),
            (UpdatePromptAction.Skip, 0),
        ]);

        var (host, coordinator, updates, http) = CreateHost(
            settings,
            showError: errors.Add,
            showPrompt: _ => actions.Dequeue());
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;

        await host.ShowBackgroundUpdatePromptAsync(SampleUpdate("https://example.invalid/a.exe", "2.1.0"));
        Assert.Single(errors);

        await host.ShowBackgroundUpdatePromptAsync(SampleUpdate("https://example.invalid/b.exe", "2.2.0"));
        Assert.NotNull(settings.ReadSnapshot.AutoUpdates.SnoozedUntilUtc);

        await host.ShowBackgroundUpdatePromptAsync(SampleUpdate("https://example.invalid/c.exe", "2.3.0"));
        Assert.Equal("2.3.0", settings.ReadSnapshot.AutoUpdates.SkippedVersion);
        Assert.Null(settings.ReadSnapshot.AutoUpdates.SnoozedUntilUtc);
    }

    [Fact]
    public async Task Install_error_is_reported_and_does_not_exit()
    {
        var settings = TestSettings.Create();
        var errors = new List<Exception>();
        int exits = 0;

        var (host, coordinator, updates, http) = CreateHost(
            settings,
            startProcess: _ => throw new InvalidOperationException("boom"),
            showError: errors.Add,
            exit: () => exits++);
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;

        using var download = UpdateTestHelpers.CreateVerifiedDownload();
        await host.LaunchDownloadedInstallerAsync(download);

        Assert.Single(errors);
        Assert.Equal("boom", errors[0].Message);
        Assert.Equal(0, exits);
    }

    [Fact]
    public async Task Successful_launch_exits_after_installer_completes()
    {
        var settings = TestSettings.Create();
        var order = new List<string>();

        var (host, coordinator, updates, http) = CreateHost(
            settings,
            startProcess: _ => { order.Add("launch"); return Process.GetCurrentProcess(); },
            exit: () => order.Add("exit"));
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;

        using var download = UpdateTestHelpers.CreateVerifiedDownload();
        await host.LaunchDownloadedInstallerAsync(download);

        Assert.Equal(["launch", "exit"], order);
    }

    [Fact]
    public async Task Updated_toast_respects_epoch_cancellation_and_fires_once()
    {
        var settings = TestSettings.Create();
        var (host, coordinator, updates, http) = CreateHost(settings, toastDelay: TimeSpan.FromMilliseconds(30));
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;
        using var cts = new CancellationTokenSource();
        int pushes = 0;

        await host.PushUpdatedToastAsync(() => cts.Token, () => true, _ => pushes++);
        await host.PushUpdatedToastAsync(() => CancellationToken.None, () => true, _ => pushes++);
        Assert.Equal(1, pushes);

        var (cancelledHost, cancelledCoordinator, cancelledUpdates, cancelledHttp) =
            CreateHost(settings, toastDelay: TimeSpan.FromSeconds(5));
        using var _h = cancelledHttp;
        using var _u = cancelledUpdates;
        using var _c = cancelledCoordinator;
        using var cancelNow = new CancellationTokenSource();
        Task toast = cancelledHost.PushUpdatedToastAsync(() => cancelNow.Token, () => true, _ => pushes++);
        await cancelNow.CancelAsync();
        await toast;
        Assert.Equal(1, pushes);
    }
}

using System.Diagnostics;
using System.IO;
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
                GetPalette = () => null,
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

    private static VerifiedUpdateDownload CreateTargetBoundDownload(TestUpdateFileSystem? fileSystem = null)
    {
        // Reuse the harmless managed test image carrying the same capability
        // metadata as modern Setup. No downloaded program is opened or started.
        byte[] image = File.ReadAllBytes(typeof(TargetBoundSetupCapabilityTests).Assembly.Location);
        var download = UpdateTestHelpers.CreateVerifiedDownload(fileSystem, payload: image);
        download.SupportsInteractiveUpdate = true;
        return download;
    }

    [Fact]
    public async Task Install_error_is_reported_and_does_not_exit()
    {
        var settings = TestSettings.Create();
        var errors = new List<Exception>();
        var failure = new InvalidOperationException("boom");
        int launches = 0, exits = 0;

        var (host, coordinator, updates, http) = CreateHost(
            settings,
            startProcess: _ => { launches++; throw failure; },
            showError: errors.Add,
            exit: () => exits++);
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;

        using var download = CreateTargetBoundDownload();
        await host.LaunchDownloadedInstallerAsync(download);

        var reported = Assert.Single(errors);
        Assert.Same(failure, reported);
        Assert.Equal("boom", reported.Message);
        Assert.Equal(1, launches);
        Assert.Equal(0, exits);
    }

    [Fact]
    public async Task Successful_launch_exits_only_after_setup_accepts_the_handoff()
    {
        var settings = TestSettings.Create();
        var order = new List<string>();
        var errors = new List<Exception>();
        var ready = new TaskCompletionSource<UpdateSessionChannels>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = TimeSpan.FromSeconds(5);
        object acceptanceGate = new();
        bool acceptedSignaled = false, acceptedAtExit = false;

        var (host, coordinator, updates, http) = CreateHost(
            settings,
            startProcess: args =>
            {
                order.Add("launch");
                string[] parts = args.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int session = Array.IndexOf(parts, UpdateSessionProtocol.SessionArgument);
                Assert.True(session >= 0 && session + 1 < parts.Length);
                var setup = UpdateSessionProtocol.OpenSetup(parts[session + 1].Trim('"'));
                setup.SignalVisible();
                ready.SetResult(setup);
                return Process.GetCurrentProcess(); // fake process boundary; nothing is launched
            },
            showError: errors.Add,
            exit: () =>
            {
                lock (acceptanceGate)
                {
                    acceptedAtExit = acceptedSignaled;
                    order.Add("exit");
                }
            });
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;

        using var download = CreateTargetBoundDownload();
        Task handoff = host.LaunchDownloadedInstallerAsync(download);
        using var simulatedSetup = await ready.Task.WaitAsync(wait);
        try
        {
            Assert.True(await simulatedSetup.WaitProceedAsync(wait));
            // Give the host a bounded chance to complete an incorrect handoff
            // while Setup deliberately withholds Accepted. An instantaneous
            // check can race the continuation that just sent Proceed.
            Task observation = Task.Delay(TimeSpan.FromMilliseconds(250));
            Assert.Same(observation, await Task.WhenAny(handoff, observation));
            lock (acceptanceGate)
            {
                Assert.False(handoff.IsCompleted);
                Assert.Equal(["launch"], order);
                simulatedSetup.SignalAccepted();
                acceptedSignaled = true;
            }
            await handoff.WaitAsync(wait);
        }
        finally
        {
            if (!handoff.IsCompleted)
            {
                simulatedSetup.SignalAbort();
                await handoff.WaitAsync(wait);
            }
        }

        Assert.Empty(errors);
        Assert.True(acceptedAtExit);
        Assert.Equal(["launch", "exit"], order);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unbound_setup_never_launches_or_exits_even_when_one_capability_hint_exists(bool releaseAdvertised)
    {
        var fileSystem = new TestUpdateFileSystem();
        var settings = TestSettings.Create();
        var errors = new List<Exception>();
        int launches = 0, exits = 0;
        var (host, coordinator, updates, http) = CreateHost(settings,
            startProcess: _ => { launches++; throw new InvalidOperationException("Unbound Setup should not launch."); },
            showError: errors.Add, exit: () => exits++);
        using var _ = http;
        using var __ = updates;
        using var ___ = coordinator;

        // Advertised v1 but no target-bound PE marker, or the reverse. Either
        // individual proof is insufficient, and there is no legacy process fallback.
        using var download = releaseAdvertised ? UpdateTestHelpers.CreateVerifiedDownload(fileSystem) : CreateTargetBoundDownload(fileSystem);
        download.SupportsInteractiveUpdate = releaseAdvertised;
        await host.LaunchDownloadedInstallerAsync(download);

        Assert.IsType<UpdateRequiresManualDownloadException>(Assert.Single(errors));
        Assert.Equal((0, 0), (launches, exits));
        Assert.False(fileSystem.HasRunDirectories);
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

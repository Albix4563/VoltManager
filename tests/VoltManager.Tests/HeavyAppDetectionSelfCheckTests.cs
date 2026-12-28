using VoltManager.Models;
using VoltManager.Features.Gaming;

namespace VoltManager.Tests;

public sealed class HeavyAppDetectionSelfCheckTests
{
    private const long MiB = 1024L * 1024L;
    private const string CyberpunkPath = @"C:\Games\Cyberpunk\bin\x64\Cyberpunk2077.exe";

    private static HashSet<string> CyberpunkGpuPrefs()
        => new(StringComparer.OrdinalIgnoreCase)
        {
            HeavyAppDetectionService.NormalizePath(CyberpunkPath),
        };

    private static HashSet<string> EmptyGpuPrefs()
        => new(StringComparer.OrdinalIgnoreCase);

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\Game\game.exe", "game", 200, true, false, false, "gameInstallPath")]
    [InlineData(@"D:\Epic Games\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe", "FortniteClient-Win64-Shipping", 400, true, false, false, "gameInstallPath")]
    [InlineData(@"C:\Games\MyTitle\Binaries\Win64\MyTitle-Win64-Shipping.exe", "MyTitle-Win64-Shipping", 300, false, false, false, "gameBinaryLayout")]
    [InlineData(CyberpunkPath, "Cyberpunk2077", 100, true, false, false, "windowsGpuPreference")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "chrome", 4096, true, false, false, null)]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\Game\GameLauncher.exe", "GameLauncher", 80, true, false, false, null)]
    [InlineData(@"C:\Program Files\Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe", "EADesktop", 400, true, false, false, null)]
    [InlineData(@"C:\Program Files\Electronic Arts\EA Desktop\EA Desktop\EABackgroundService.exe", "EABackgroundService", 120, true, false, false, null)]
    [InlineData(@"C:\Program Files (x86)\Origin\Origin.exe", "Origin", 300, true, false, false, null)]
    [InlineData(@"C:\Program Files\EA Games\EA SPORTS FC 25\FC25.exe", "FC25", 500, true, false, false, "gameInstallPath")]
    [InlineData(@"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", "EpicGamesLauncher", 250, true, false, false, null)]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe", "steam", 200, true, false, false, null)]
    [InlineData(@"C:\Program Files\Rockstar Games\Launcher\Launcher.exe", "Launcher", 150, true, false, false, null)]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\Game\GameLauncher.exe", "GameLauncher", 2048, true, false, false, null)]
    [InlineData(@"C:\Tools\bigtool.exe", "bigtool", 2048, false, false, false, "resourceHeuristic")]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.XboxApp_1.0.0.0_x64__8wekyb3d8bbwe\XboxApp.exe", "XboxApp", 200, true, false, false, null)]
    [InlineData(@"D:\CustomLibrary\MyGame\Binaries\Win64\MyGame-Win64-Shipping.exe", "MyGame-Win64-Shipping", 400, false, true, false, "gameBinaryLayout")]
    [InlineData(@"D:\Games\World of Warcraft\_retail_\Wow.exe", "Wow", 200, false, false, false, "gameBinaryLayout")]
    [InlineData(@"D:\Games\Overwatch\_retail_\Overwatch.exe", "Overwatch", 300, false, false, false, "gameBinaryLayout")]
    [InlineData(@"D:\CustomLibrary\Standalone\StandaloneGame.exe", "StandaloneGame", 900, false, true, false, "launcherChild")]
    [InlineData(@"D:\CustomLibrary\Standalone\StandaloneGame.exe", "StandaloneGame", 900, false, false, true, "foregroundActive")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "chrome", 900, false, false, true, null)]
    [InlineData(@"C:\Program Files\Riot Games\League of Legends\LeagueClient.exe", "LeagueClient", 600, true, true, false, null)]
    [InlineData(@"C:\Program Files\Riot Games\League of Legends\Game\League of Legends.exe", "League of Legends", 1200, true, true, false, "gameInstallPath")]
    public void ClassifyProcess_MatchesLegacySelfCheckInvariants(
        string path,
        string processName,
        long workingSetMb,
        bool includeCyberpunkGpuPref,
        bool hasLauncherAncestor,
        bool isForeground,
        string? expectedReason)
    {
        var cfg = new HeavyAppDetectionSettings();
        var gpuPrefs = includeCyberpunkGpuPref ? CyberpunkGpuPrefs() : EmptyGpuPrefs();

        string? actual = HeavyAppDetectionService.ClassifyProcess(
            path,
            processName,
            workingSetMb * MiB,
            gpuPrefs,
            cfg,
            hasLauncherAncestor: hasLauncherAncestor,
            isForeground: isForeground);

        Assert.Equal(expectedReason, actual);
    }

    [Theory]
    [InlineData(@"D:\MyStuff\Indie\Indie.exe", "Indie", 700, true, 55.0, true, "game")]
    [InlineData(@"C:\Users\Someone\AppData\Local\Notionish\Notionish.exe", "Notionish", 800, true, 1.5, false, null)]
    [InlineData(@"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe", "blender", 6144, true, 95.0, false, "heavyApp")]
    [InlineData(@"D:\Steam\steamapps\common\Stardewish\Stardewish.exe", "Stardewish", 200, false, 0.0, false, "heavyApp")]
    public void ClassifyKind_MatchesLegacySelfCheckInvariants(
        string path,
        string processName,
        long workingSetMb,
        bool isForeground,
        double gpu3DPercent,
        bool d3dFullscreen,
        string? expectedKind)
    {
        var cfg = new HeavyAppDetectionSettings();
        long workingSetBytes = workingSetMb * MiB;

        var assessment = HeavyAppDetectionService.AssessProcess(
            path,
            processName,
            workingSetBytes,
            EmptyGpuPrefs(),
            cfg,
            startedAtUtc: null,
            nowUtc: null,
            hasLauncherAncestor: false,
            isForeground: isForeground,
            gpu3DPercent: gpu3DPercent,
            d3dFullscreen: d3dFullscreen);

        string? actual = HeavyAppDetectionService.ClassifyKind(
            assessment,
            HeavyAppDetectionService.NormalizePath(path),
            processName,
            workingSetBytes,
            cfg);

        Assert.Equal(expectedKind, actual);
    }

    [Fact]
    public void MergeStickyDetections_DropsMisclassifiedEaDesktop()
    {
        var sticky = new Dictionary<int, DetectedHeavyApp>
        {
            [42] = new DetectedHeavyApp
            {
                ProcessId = 42,
                Name = "EADesktop",
                Path = @"C:\Program Files\Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe",
                Reason = "gameInstallPath",
                Kind = "game",
                WorkingSetMb = 400,
            },
        };

        var merged = HeavyAppDetectionService.MergeStickyDetections(
            sticky,
            Array.Empty<DetectedHeavyApp>(),
            new[]
            {
                new ObservedHeavyProcess(
                    42,
                    @"C:\Program Files\Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe",
                    DateTime.UtcNow,
                    "EADesktop",
                    400),
            });

        Assert.Empty(merged);
        Assert.Empty(sticky);
    }

    [Fact]
    public void MergeStickyDetections_HandsOffInstallRootSuccessorAndPreservesGameKind()
    {
        var handoffSticky = new Dictionary<int, DetectedHeavyApp>
        {
            [91] = new DetectedHeavyApp
            {
                ProcessId = 91,
                Name = "Title",
                Path = @"D:\SteamLibrary\steamapps\common\Title\Title.exe",
                Reason = "gameInstallPath",
                Kind = "game",
                WorkingSetMb = 300,
                StartedAtUtc = DateTime.UtcNow.AddMinutes(-1),
            },
        };

        var handoffMerged = HeavyAppDetectionService.MergeStickyDetections(
            handoffSticky,
            Array.Empty<DetectedHeavyApp>(),
            new[]
            {
                new ObservedHeavyProcess(
                    92,
                    @"D:\SteamLibrary\steamapps\common\Title\Binaries\Win64\Title-Win64-Shipping.exe",
                    DateTime.UtcNow,
                    "Title-Win64-Shipping",
                    500),
            });

        var successor = Assert.Single(handoffMerged);
        Assert.Equal(92, successor.ProcessId);
        Assert.True(handoffSticky.ContainsKey(92));
        Assert.True(HeavyAppDetectionService.IsGame(successor));
    }

    [Fact]
    public void MergeStickyDetections_NeverKeepsHeavyAppSticky()
    {
        var heavySticky = new Dictionary<int, DetectedHeavyApp>();

        HeavyAppDetectionService.MergeStickyDetections(
            heavySticky,
            new[]
            {
                new DetectedHeavyApp
                {
                    ProcessId = 77,
                    Name = "blender",
                    Path = @"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe",
                    Reason = "resourceHeuristic",
                    Kind = "heavyApp",
                    WorkingSetMb = 6000,
                },
            },
            new[]
            {
                new ObservedHeavyProcess(
                    77,
                    @"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe",
                    DateTime.UtcNow,
                    "blender",
                    6000),
            });

        Assert.Empty(heavySticky);
    }
}

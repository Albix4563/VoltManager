#pragma warning disable CA1416
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VoltManager.Models;

namespace VoltManager.Services;

internal sealed partial class LauncherDiscoveryService
{
    // ── Catalog ─────────────────────────────────────────────────────────────

    internal static readonly IReadOnlyList<LauncherDefinition> DefaultCatalog =
    [
        new("steam", "Steam", env =>
        [
            env.ReadRegistryString(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamExe"),
            Combine(env.ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"), "steam.exe"),
            .. FromUninstall(env, "Steam", "steam.exe"),
            .. Defaults(env, @"Steam\steam.exe"),
        ]),
        new("epic", "Epic Games", env =>
        [
            .. FromUninstall(env, "Epic Games Launcher",
                @"Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe",
                @"Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe"),
            .. Defaults(env,
                @"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe",
                @"Epic Games\Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe"),
        ]),
        new("ea", "EA app", env =>
        [
            env.ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Electronic Arts\EA Desktop", "DesktopAppPath"),
            Combine(env.ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Electronic Arts\EA Desktop", "InstallLocation"), @"EA Desktop\EADesktop.exe"),
            .. FromUninstall(env, "EA app", @"EA Desktop\EADesktop.exe", "EADesktop.exe"),
            .. Defaults(env, @"Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe"),
        ]),
        new("ubisoft", "Ubisoft Connect", env =>
        [
            Combine(env.ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Ubisoft\Launcher", "InstallDir"), "UbisoftConnect.exe"),
            Combine(env.ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Ubisoft\Launcher", "InstallDir"), "upc.exe"),
            .. FromUninstall(env, "Ubisoft Connect", "UbisoftConnect.exe", "upc.exe"),
            .. Defaults(env, @"Ubisoft\Ubisoft Game Launcher\UbisoftConnect.exe", @"Ubisoft\Ubisoft Game Launcher\upc.exe"),
        ]),
        new("gog", "GOG Galaxy", env =>
        [
            Combine(env.ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\GalaxyClient\paths", "client"), "GalaxyClient.exe"),
            .. FromUninstall(env, "GOG GALAXY", "GalaxyClient.exe"),
            .. Defaults(env, @"GOG Galaxy\GalaxyClient.exe"),
        ]),
        new("battlenet", "Battle.net", env =>
        [
            .. FromUninstall(env, "Battle.net", "Battle.net Launcher.exe", "Battle.net.exe"),
            .. Defaults(env, @"Battle.net\Battle.net Launcher.exe", @"Battle.net\Battle.net.exe"),
        ]),
        new("riot", "Riot Client", env =>
        [
            .. FromRiotInstalls(env),
            .. FromUninstall(env, "Riot Client", @"Riot Client\RiotClientServices.exe", "RiotClientServices.exe"),
            @"C:\Riot Games\Riot Client\RiotClientServices.exe",
        ]),
        new("rockstar", "Rockstar Games", env =>
        [
            Combine(env.ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Rockstar Games\Launcher", "InstallFolder"), "Launcher.exe"),
            .. FromUninstall(env, "Rockstar Games Launcher", "Launcher.exe"),
            .. Defaults(env, @"Rockstar Games\Launcher\Launcher.exe"),
        ]),
    ];

    private static string? Combine(string? directory, string relative)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return null;
        try { return Path.Combine(directory.Trim().Trim('"'), relative); }
        catch { return null; }
    }

    private static IEnumerable<string?> Defaults(ILauncherEnvironment env, params string[] relatives)
    {
        string[] roots =
        [
            env.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            env.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            env.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ];
        foreach (string root in roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (string relative in relatives)
                yield return Combine(root, relative);
    }

    private static IEnumerable<string?> FromUninstall(ILauncherEnvironment env, string displayName, params string[] relatives)
    {
        foreach (var entry in env.GetUninstallEntries())
        {
            if (!string.Equals(entry.DisplayName?.Trim(), displayName, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (string relative in relatives)
                yield return Combine(entry.InstallLocation, relative);

            // DisplayIcon usually points at the launcher executable itself.
            string? icon = NormalizeCandidate(entry.DisplayIcon);
            if (icon != null && relatives.Any(r => string.Equals(Path.GetFileName(icon), Path.GetFileName(r), StringComparison.OrdinalIgnoreCase)))
                yield return icon;
        }
    }

    private static List<string?> FromRiotInstalls(ILauncherEnvironment env)
    {
        string programData = env.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(programData))
            return [];

        string? json = env.ReadAllText(Path.Combine(programData, @"Riot Games\RiotClientInstalls.json"));
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            using var doc = JsonDocument.Parse(json);
            var paths = new List<string?>();
            foreach (string key in new[] { "rc_default", "rc_live" })
            {
                if (doc.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                    paths.Add(value.GetString());
            }
            return paths;
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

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

/// <summary>Read-only view of the machine used to locate game launchers; injectable for tests.</summary>
internal interface ILauncherEnvironment
{
    /// <summary>Reads a string value from HKLM/HKCU, trying the 64-bit then the 32-bit registry view.</summary>
    string? ReadRegistryString(RegistryHive hive, string keyPath, string valueName);

    /// <summary>DisplayName / InstallLocation / DisplayIcon of every Uninstall entry (HKLM 64+32, HKCU).</summary>
    IEnumerable<UninstallEntry> GetUninstallEntries();

    bool FileExists(string path);
    string? ReadAllText(string path);
    string GetFolderPath(Environment.SpecialFolder folder);
    IEnumerable<string> FindFiles(string directory, string fileName, bool recursive);
}

internal sealed record UninstallEntry(string DisplayName, string? InstallLocation, string? DisplayIcon);

internal sealed record LauncherDefinition(
    string Id,
    string Name,
    Func<ILauncherEnvironment, IEnumerable<string?>> Candidates);

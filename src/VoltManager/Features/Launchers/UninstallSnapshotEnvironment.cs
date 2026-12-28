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

/// <summary>Reads the Uninstall registry tree once per detection pass instead of once per launcher.</summary>
internal sealed class UninstallSnapshotEnvironment(ILauncherEnvironment inner) : ILauncherEnvironment
{
    private List<UninstallEntry>? _entries;

    public string? ReadRegistryString(RegistryHive hive, string keyPath, string valueName)
        => inner.ReadRegistryString(hive, keyPath, valueName);

    public IEnumerable<UninstallEntry> GetUninstallEntries()
        => _entries ??= inner.GetUninstallEntries().ToList();

    public bool FileExists(string path) => inner.FileExists(path);
    public string? ReadAllText(string path) => inner.ReadAllText(path);
    public string GetFolderPath(Environment.SpecialFolder folder) => inner.GetFolderPath(folder);
    public IEnumerable<string> FindFiles(string directory, string fileName, bool recursive)
        => inner.FindFiles(directory, fileName, recursive);
}

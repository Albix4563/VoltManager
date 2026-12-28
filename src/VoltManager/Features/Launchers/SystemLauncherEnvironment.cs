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

internal sealed class SystemLauncherEnvironment : ILauncherEnvironment
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public string? ReadRegistryString(RegistryHive hive, string keyPath, string valueName)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(keyPath);
                if (key?.GetValue(valueName) is string value && !string.IsNullOrWhiteSpace(value))
                    return value;
            }
            catch
            {
                // Missing or unreadable keys simply mean "not found".
            }
        }
        return null;
    }

    public IEnumerable<UninstallEntry> GetUninstallEntries()
    {
        var entries = new List<UninstallEntry>();
        var sources = new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64),
        };
        foreach (var (hive, view) in sources)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(UninstallKey);
                if (uninstall == null)
                    continue;

                foreach (string name in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var app = uninstall.OpenSubKey(name);
                        if (app?.GetValue("DisplayName") is not string displayName)
                            continue;
                        entries.Add(new UninstallEntry(
                            displayName,
                            app.GetValue("InstallLocation") as string,
                            app.GetValue("DisplayIcon") as string));
                    }
                    catch
                    {
                        // best-effort: inaccessible uninstall entries are skipped during discovery.
                    }
                }
            }
            catch
            {
                // best-effort: registry discovery may be unavailable or denied on this machine.
            }
        }
        return entries;
    }

    public bool FileExists(string path) => File.Exists(path);

    public string? ReadAllText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    public string GetFolderPath(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    public IEnumerable<string> FindFiles(string directory, string fileName, bool recursive)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileName) || !Directory.Exists(directory))
            yield break;

        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            string[] files;
            try { files = Directory.GetFiles(current, fileName, SearchOption.TopDirectoryOnly); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (string file in files)
                yield return file;

            if (!recursive)
                continue;

            string[] subdirectories;
            try { subdirectories = Directory.GetDirectories(current); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (string subdirectory in subdirectories)
                pending.Push(subdirectory);
        }
    }
}

using System.IO;
using Microsoft.Win32;
using VoltManager.Host;
using VoltManager.Models;
using VoltManager.Startup;

namespace VoltManager.Features.Updates;

internal sealed class UpdateRequiresManualDownloadException(string? url = null) : InvalidOperationException
{
    internal string? Url => url;
}

internal enum UpdateInstallKind { Unknown, Portable, Installed }
internal enum UpdateDelivery { None, InApp, PortableZip, ManualInstaller, ReleasePage }

internal sealed record ReleasePackage(string Url, string? AssetName, string? ChecksumsUrl, UpdateDelivery Delivery);

internal static class UpdatePackagePolicy
{
    internal static string DownloadKind(this UpdateDelivery delivery) => delivery switch
    {
        UpdateDelivery.InApp => "inApp",
        UpdateDelivery.PortableZip => "portableZip",
        UpdateDelivery.ManualInstaller => "manualInstaller",
        UpdateDelivery.ReleasePage => "releasePage",
        _ => "none",
    };

    internal static bool IsManual(string? kind) => kind is "portableZip" or "manualInstaller" or "releasePage";

    internal static UpdateInstallKind CurrentInstall()
        => Classify(Environment.ProcessPath, ReadInstallDirectory, image =>
            StartupLocationPolicy.Inspect(image) == StartupLocation.Protected &&
            IsRegularPart(image, "uninstall.exe") && IsRegularPart(image, ".voltmanager-install"),
            image => InstallPart(image, "uninstall.exe").HasValue || InstallPart(image, ".voltmanager-install").HasValue);

    private static bool IsRegularPart(string image, string name)
        => InstallPart(image, name) is FileAttributes attributes &&
            (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private static FileAttributes? InstallPart(string image, string name)
    {
        try { return File.GetAttributes(Path.Combine(Path.GetDirectoryName(image)!, name)); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static UpdateInstallKind Classify(string? image, Func<string?> readRegistration, Func<string, bool> verify, Func<string, bool>? hasInstallEvidence = null)
    {
        if (!StartupLocationPolicy.IsImagePath(image)) return UpdateInstallKind.Unknown;
        try
        {
            string? registered = readRegistration();
            if (string.IsNullOrEmpty(registered)) return WithoutRegistration();
            string expected = registered.TrimEnd('\\') + "\\VoltManager.exe";
            if (!StartupLocationPolicy.IsImagePath(expected)) return UpdateInstallKind.Unknown;
            if (!string.Equals(expected, image, StringComparison.OrdinalIgnoreCase)) return WithoutRegistration();
            return verify(image!) ? UpdateInstallKind.Installed : UpdateInstallKind.Unknown;
        }
        catch (Exception) { return UpdateInstallKind.Unknown; }

        UpdateInstallKind WithoutRegistration() => hasInstallEvidence?.Invoke(image!) == true
            ? UpdateInstallKind.Unknown : UpdateInstallKind.Portable;
    }

    private static string? ReadInstallDirectory()
    {
        using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? registration = machine.OpenSubKey(VoltManagerArtifacts.UninstallRegistryKey);
        object? value = registration?.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value is string path ? path : registration == null ? null : throw new InvalidDataException("Install location is not registered.");
    }

    internal static ReleasePackage? Select(GitHubReleaseRecord release, UpdateInstallKind kind)
    {
        string tag = release.TagName;
        string version = UpdateService.VersionCore(tag.TrimStart('v', 'V'));
        if (!Version.TryParse(version, out _) || tag.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '+')))
            return null;

        string releaseBase = "https://github.com/" + AppSettings.DefaultUpdateRepo + "/releases/";
        string assetBase = releaseBase + "download/" + Uri.EscapeDataString(tag) + "/";
        GitHubReleaseAsset? Find(string name)
        {
            string expected = assetBase + name;
            var matches = release.Assets.Where(asset => string.Equals(asset.Name, name, StringComparison.Ordinal) &&
                string.Equals(asset.DownloadUrl, expected, StringComparison.Ordinal)).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        if (kind == UpdateInstallKind.Unknown)
            return new(releaseBase + "tag/" + Uri.EscapeDataString(tag), null, null, UpdateDelivery.ReleasePage);
        if (kind == UpdateInstallKind.Portable)
        {
            var zip = Find($"VoltManager-portable-{version}-win-x64.zip");
            return zip == null ? null : new(zip.DownloadUrl!, zip.Name, null, UpdateDelivery.PortableZip);
        }

        var versioned = Find($"VoltManagerSetup-{version}.exe");
        var setup = versioned ?? Find("VoltManagerSetup.exe");
        if (setup == null) return null;
        string? sums = Find("SHA256SUMS")?.DownloadUrl;
        bool tryInApp = versioned != null && sums != null && Find(UpdateService.InteractiveUpdateProtocolMarker) != null;
        return new(setup.DownloadUrl!, setup.Name, sums, tryInApp ? UpdateDelivery.InApp : UpdateDelivery.ManualInstaller);
    }
}

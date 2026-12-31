using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace VoltManager.Setup.Engine
{
    internal enum SetupPayloadChannel { Unknown, Stable, Preview, Dev }

    public partial class InstallEngine
    {
        // ── Private helpers ──────────────────────────────────────────────

        internal static SetupPayloadChannel ParsePayloadChannel(string? value)
            => value switch
            {
                "stable" => SetupPayloadChannel.Stable,
                "preview" => SetupPayloadChannel.Preview,
                "dev" => SetupPayloadChannel.Dev,
                _ => SetupPayloadChannel.Unknown,
            };

        // Missing metadata is distinct from an explicit but unknown declaration.
        // A release tag can identify a legacy Preview; it cannot overrule a newer
        // installer's conflicting claim for the bytes it actually embeds.
        internal static SetupPayloadChannel? ReadPayloadChannel(Assembly image)
        {
            var matching = image.GetCustomAttributesData()
                .Where(attribute => attribute.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute" &&
                    attribute.ConstructorArguments.Count == 2 &&
                    string.Equals(attribute.ConstructorArguments[0].Value as string, PayloadChannelMetadata, StringComparison.Ordinal))
                .Take(2).ToArray();
            if (matching.Length == 0) return null;
            return matching.Length == 1 ? ParsePayloadChannel(matching[0].ConstructorArguments[1].Value as string)
                : SetupPayloadChannel.Unknown;
        }

        internal static void RequirePreviewPayloadChannel(SetupPayloadChannel? declared)
        {
            if (declared.HasValue && declared != SetupPayloadChannel.Preview)
                throw new InvalidDataException("The downloaded package does not match the selected Preview release channel.");
        }

        private static string VersionForPayload(string version, SetupPayloadChannel channel)
        {
            string suffix = channel == SetupPayloadChannel.Dev ? "-alpha" : channel == SetupPayloadChannel.Preview ? "-beta" : "";
            return version.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? version : version + suffix;
        }

        private static bool IsPreviewChannel(InstallOptions opts)
            => InstallOptions.NormalizeChannel(opts?.UpdateChannel) == "preview";

        internal static string ResolveUninstallerSource(bool previewChannel, PreviewReleaseDownload? previewRelease)
        {
            if (!previewChannel)
                return Assembly.GetExecutingAssembly().Location;
            return previewRelease?.ExePath
                ?? throw new InvalidOperationException("Verified Preview uninstaller is missing.");
        }

        /// <summary>
        /// Reads the payload.zip embedded resource out of the downloaded Preview
        /// setup exe in a temporary AppDomain so the downloaded VoltManagerSetup
        /// assembly never enters the WPF application's AppDomain.
        /// </summary>
        private static string ExtractPreviewPayloadZip(string previewSetupExe, CancellationToken ct)
        {
            string tempDir = CreateUniqueTempDirectory();
            try
            {
                return ExtractPreviewPayloadZipIntoDirectory(previewSetupExe, tempDir, ct);
            }
            catch
            {
                DeleteOwnedTempFile(Path.Combine(tempDir, "VoltManagerPreviewPayload.zip"), tempDir);
                TryDeleteTempDirectory(tempDir);
                throw;
            }
        }

        private static string ExtractPreviewPayloadZipIntoDirectory(
            string previewSetupExe, string extractionDirectory, CancellationToken ct)
        {
            AppDomain? extractionDomain = null;
            try
            {
                ct.ThrowIfCancellationRequested();
                string zipPath = Path.Combine(extractionDirectory, "VoltManagerPreviewPayload.zip");

                extractionDomain = AppDomain.CreateDomain(
                    "VoltManagerPreviewPayload-" + Guid.NewGuid().ToString("N"),
                    null,
                    new AppDomainSetup { ApplicationBase = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) });
                var extractor = (PreviewPayloadExtractor)extractionDomain.CreateInstanceFromAndUnwrap(
                    Assembly.GetExecutingAssembly().Location,
                    typeof(PreviewPayloadExtractor).FullName);

                if (!extractor.CopyEmbeddedPayload(previewSetupExe, zipPath))
                    throw new InvalidOperationException(I18n.T("err_preview_payload"));

                ct.ThrowIfCancellationRequested();
                return zipPath;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    I18n.T("err_preview_payload") + " " + ex.Message, ex);
            }
            finally
            {
                if (extractionDomain != null)
                    AppDomain.Unload(extractionDomain);
            }
        }

        private static void CleanupPreviewRelease(PreviewReleaseDownload? release, string? extractedZip)
        {
            if (release == null) return;
            release.Dispose();
            string runDirectory = release.StagingDirectory;
            try
            {
                if (!Directory.Exists(runDirectory)) return;
                string? current = Path.GetFullPath(runDirectory);
                while (!string.IsNullOrEmpty(current))
                {
                    if (Directory.Exists(current) &&
                        (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Preview staging ancestry contains a link: " + current);
                    string? parent = Path.GetDirectoryName(current);
                    if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
                    current = parent;
                }

                // Only the two files created/verified during this download belong to
                // the current run; unknown files are retained for manual review.
                if (!string.IsNullOrWhiteSpace(extractedZip))
                    DeletePreviewOwnedFile(extractedZip!, runDirectory);
                DeletePreviewOwnedFile(release.ExePath, runDirectory);
                if (!Directory.EnumerateFileSystemEntries(runDirectory).Any())
                    Directory.Delete(runDirectory, recursive: false);
                else
                    SetupUpdateLog.Warn("Preview staging retained for manual review: " + runDirectory);
            }
            catch (Exception ex)
            {
                SetupUpdateLog.Warn("Preview staging cleanup could not be verified: " + ex.Message);
            }
        }

        private static void DeletePreviewOwnedFile(string filePath, string runDirectory)
        {
            string fullFile = Path.GetFullPath(filePath);
            if (!string.Equals(Path.GetDirectoryName(fullFile), Path.GetFullPath(runDirectory), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Preview artifact is outside its download directory: " + fullFile);
            if (Directory.Exists(fullFile))
                throw new InvalidOperationException("Preview artifact was replaced with a directory: " + fullFile);
            if (!File.Exists(fullFile)) return;
            if ((File.GetAttributes(fullFile) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Preview artifact is a link: " + fullFile);
            File.Delete(fullFile);
        }

        public sealed class InstalledPayloadReader : MarshalByRefObject
        {
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Executed via MarshalByRefObject proxy across AppDomain boundary.")]
            public byte[]? Read(string setupImagePath)
            {
                Assembly image = Assembly.ReflectionOnlyLoadFrom(setupImagePath);
                string[] names = Array.FindAll(image.GetManifestResourceNames(),
                    n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
                if (names.Length == 0)
                    return null;
                if (names.Length > 1)
                    throw new InvalidDataException("Installed uninstaller declares multiple payload archives.");
                using (Stream source = image.GetManifestResourceStream(names[0])!)
                {
                    if (source.Length > int.MaxValue)
                        throw new InvalidDataException("Installed payload exceeds safety limits.");
                    using (var copy = new MemoryStream((int)source.Length))
                    {
                        source.CopyTo(copy, 81920);
                        return copy.ToArray();
                    }
                }
            }
        }
    }
}

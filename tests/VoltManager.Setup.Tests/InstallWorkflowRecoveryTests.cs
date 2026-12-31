using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VoltManager.Setup.Engine;

namespace VoltManager.Setup.Tests
{
    public sealed class InstallWorkflowRecoveryTests
    {
        [Fact]
        public async Task Missing_webview2_cannot_leave_a_fresh_partial_install_and_retry_succeeds()
        {
            using var f = new Fixture();
            f.Platform.RuntimeFailure = true;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(f.InstallStable);
            Assert.Contains("ensure-webview2", error.Message);
            Assert.False(Directory.Exists(f.Destination));
            Assert.Equal(0, f.Processes.Stops);
            Assert.Empty(f.Platform.Registration);
            f.AssertNoSwapDirectories();

            f.Platform.RuntimeFailure = false;
            await f.InstallPreview();
            f.AssertInstalled("preview");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Partial_arp_write_restores_exact_installation_and_previous_channel(bool alreadyInstalled)
        {
            using var f = new Fixture();
            if (alreadyInstalled) await f.SeedStableInstallation();
            var originalFiles = f.SnapshotInstall();
            byte[] originalSettings = File.ReadAllBytes(f.SettingsPath);
            var originalRegistration = f.Platform.Registration.ToArray();
            f.Platform.ArpFailure = true;

            var error = await Assert.ThrowsAsync<InvalidOperationException>(f.InstallPreview);
            Assert.Contains("synthetic registration failed", error.Message);
            Assert.Equal(originalFiles, f.SnapshotInstall());
            Assert.Equal(originalSettings, File.ReadAllBytes(f.SettingsPath));
            Assert.Equal(originalRegistration, f.Platform.Registration.ToArray());
            Assert.Equal(alreadyInstalled, Directory.Exists(f.Destination));
            f.AssertNoSwapDirectories();

            f.Platform.ArpFailure = false;
            await f.InstallStable();
            f.AssertInstalled("stable");
            if (alreadyInstalled) Assert.Equal("untouched", File.ReadAllText(f.ForeignFile));
        }

        [Fact]
        public async Task Channel_save_failure_after_arp_write_restores_files_and_registration()
        {
            using var f = new Fixture();
            await f.SeedStableInstallation();
            var originalFiles = f.SnapshotInstall();
            var originalRegistration = f.Platform.Registration.ToArray();
            byte[] originalSettings = File.ReadAllBytes(f.SettingsPath);
            f.Platform.ChannelFailure = true;

            var error = await Assert.ThrowsAsync<InvalidOperationException>(f.InstallPreview);
            Assert.Contains("synthetic settings cannot be saved", error.Message);
            Assert.Equal(originalFiles, f.SnapshotInstall());
            Assert.Equal(originalRegistration, f.Platform.Registration.ToArray());
            Assert.Equal(originalSettings, File.ReadAllBytes(f.SettingsPath));
            f.AssertNoSwapDirectories();

            f.Platform.ChannelFailure = false;
            await f.InstallPreview();
            f.AssertInstalled("preview");
            Assert.Equal("untouched", File.ReadAllText(f.ForeignFile));
        }

        [Fact]
        public async Task Incompatible_channel_configuration_does_not_claim_success_or_overwrite_user_data()
        {
            using var f = new Fixture();
            File.WriteAllText(f.SettingsPath, "{\"userProfile\":\"only synthetic data\",\"autoUpdates\":\"legacy\"}");
            byte[] original = File.ReadAllBytes(f.SettingsPath);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(f.InstallPreview);
            Assert.Contains("update channel", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(original, File.ReadAllBytes(f.SettingsPath));
            Assert.False(Directory.Exists(f.Destination));
            Assert.Empty(f.Platform.Registration);
            f.AssertNoSwapDirectories();
        }

        [Fact]
        public async Task Failed_install_to_a_new_folder_does_not_replace_a_different_registered_installation()
        {
            using var f = new Fixture();
            string prior = Path.Combine(f.Root, "another-install");
            Directory.CreateDirectory(prior);
            string priorUninstaller = Path.Combine(prior, "uninstall.exe");
            File.WriteAllText(priorUninstaller, "previous installation data");
            f.Platform.Registration["InstallLocation"] = prior;
            f.Platform.Registration["DisplayVersion"] = "0.9";
            f.Platform.Registration["UnrelatedValue"] = 42;
            var before = f.Platform.Registration.ToArray();
            f.Platform.ArpFailure = true;

            await Assert.ThrowsAsync<InvalidOperationException>(f.InstallStable);
            Assert.Equal(before, f.Platform.Registration.ToArray());
            Assert.Equal("previous installation data", File.ReadAllText(priorUninstaller));
            Assert.False(Directory.Exists(f.Destination));
            f.AssertNoSwapDirectories();
        }

        [Fact]
        public async Task Failed_registry_rollback_retains_an_uninstaller_and_verified_previous_backup()
        {
            using var f = new Fixture();
            await f.SeedStableInstallation();
            byte[] oldProgram = File.ReadAllBytes(Path.Combine(f.Destination, "VoltManager.exe"));
            f.Platform.ArpFailure = true;
            f.Platform.ArpRestoreFailure = true;

            var error = await Assert.ThrowsAsync<InvalidOperationException>(f.InstallPreview);
            Assert.Contains("registration rollback", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(f.Engine.LastOperationResult!.Success);
            Assert.True(File.Exists(Path.Combine(f.Destination, "uninstall.exe")));
            string backup = Assert.Single(Directory.GetDirectories(f.Root, ".VoltManager.backup-*"));
            Assert.Equal(oldProgram, File.ReadAllBytes(Path.Combine(backup, "VoltManager.exe")));
            Assert.Equal("untouched", File.ReadAllText(f.ForeignFile));
        }

        [Fact]
        public async Task Cancellation_before_commit_rolls_back_but_after_commit_does_not_report_failure()
        {
            using var f = new Fixture();
            using var before = new CancellationTokenSource();
            f.Platform.AfterRegister = before.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Engine.InstallAsync(f.Options("stable"), "1.0", before.Token));
            Assert.False(Directory.Exists(f.Destination));
            Assert.Empty(f.Platform.Registration);
            f.AssertNoSwapDirectories();

            using var after = new CancellationTokenSource();
            f.Platform.AfterRegister = null;
            f.Platform.AfterWriteSettings = after.Cancel;
            await f.Engine.InstallAsync(f.Options("stable"), "1.0", after.Token);
            Assert.True(after.IsCancellationRequested);
            Assert.True(f.Engine.LastOperationResult!.Success);
            f.AssertInstalled("stable");
        }

        [Fact]
        public async Task Cancellation_during_extraction_removes_the_verified_complete_staging_tree()
        {
            using var f = new Fixture();
            await f.SeedStableInstallation();
            string[] oldFiles = f.SnapshotInstall();
            var oldArp = f.Platform.Registration.ToArray();
            using var abort = new CancellationTokenSource();
            f.Platform.AfterExtract = abort.Cancel;

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                f.Engine.InstallAsync(f.Options("preview"), "placeholder", abort.Token));
            Assert.True(f.Engine.LastOperationResult!.Cancelled);
            Assert.Equal(oldFiles, f.SnapshotInstall());
            Assert.Equal(oldArp, f.Platform.Registration.ToArray());
            f.AssertNoSwapDirectories();
        }

        [Theory]
        [InlineData("uninstaller")]
        [InlineData("manifest")]
        [InlineData("last move")]
        public async Task Late_file_failure_does_not_touch_registration_or_lose_the_previous_install(string failure)
        {
            using var f = new Fixture();
            await f.SeedStableInstallation();
            string[] oldFiles = f.SnapshotInstall();
            byte[] oldSettings = File.ReadAllBytes(f.SettingsPath);
            int registrationCount = f.Platform.RegistrationCount;
            f.Platform.FileFailure = failure;

            var error = await Assert.ThrowsAsync<InvalidOperationException>(f.InstallPreview);
            Assert.Contains("synthetic " + failure, error.Message);
            Assert.Equal(registrationCount, f.Platform.RegistrationCount);
            Assert.Equal(oldFiles, f.SnapshotInstall());
            Assert.Equal(oldSettings, File.ReadAllBytes(f.SettingsPath));
            f.AssertNoSwapDirectories();

            f.Platform.FileFailure = null;
            await f.InstallPreview();
            f.AssertInstalled("preview");
            Assert.Equal("untouched", File.ReadAllText(f.ForeignFile));
        }

        [Fact]
        public async Task Optional_shortcuts_and_startup_fail_after_commit_as_independent_warnings()
        {
            using var f = new Fixture();
            f.Platform.OptionalFailure = true;
            await f.InstallStable();
            Assert.True(f.Engine.LastOperationResult!.Success);
            Assert.Collection(f.Engine.LastOperationResult.Warnings,
                warning => Assert.Contains("synthetic shortcut failure", warning),
                warning => Assert.Contains("synthetic startup failure", warning));
            Assert.DoesNotContain("startWithWindows", File.ReadAllText(f.SettingsPath));
            f.AssertInstalled("stable");
        }

        [Fact]
        public async Task Setup_never_attempts_startup_without_opt_in_even_after_commit()
        {
            using var f = new Fixture();
            f.Platform.OptionalFailure = true;
            InstallOptions options = f.Options("stable");
            options.StartWithWindows = false;
            await f.Engine.InstallAsync(options, "1.0");
            Assert.True(f.Engine.LastOperationResult!.Success);
            Assert.Contains("synthetic shortcut failure", Assert.Single(f.Engine.LastOperationResult.Warnings));
            Assert.DoesNotContain("startWithWindows", File.ReadAllText(f.SettingsPath));
            f.AssertInstalled("stable");
        }

        [Fact]
        public async Task Failed_update_cannot_relaunch_and_restores_the_installed_version_and_registration()
        {
            using var f = new Fixture();
            await f.SeedStableInstallation();
            var oldFiles = f.SnapshotInstall();
            var oldArp = f.Platform.Registration.ToArray();
            var oldSettings = File.ReadAllBytes(f.SettingsPath);
            f.Platform.UsePreviewAsUpdate = true;
            f.Platform.ArpFailure = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Engine.UpdateAsync(0, "3.0"));
            Assert.False(f.Engine.UpdatePayloadInstalled);
            Assert.Throws<InvalidOperationException>(() => f.Engine.RelaunchUpdatedApp());
            Assert.Equal(oldFiles, f.SnapshotInstall());
            Assert.Equal(oldArp, f.Platform.Registration.ToArray());
            Assert.Equal(oldSettings, File.ReadAllBytes(f.SettingsPath));
            f.AssertNoSwapDirectories();

            using var afterCommit = new CancellationTokenSource();
            var transitions = new List<string>();
            f.Engine.UpdateStepTransition += (name, complete) => transitions.Add(name + ":" + complete);
            f.Platform.ArpFailure = false;
            f.Platform.AfterRegister = afterCommit.Cancel;
            await f.Engine.UpdateAsync(0, "3.0", afterCommit.Token);
            Assert.True(afterCommit.IsCancellationRequested);
            Assert.True(f.Engine.UpdatePayloadInstalled);
            Assert.True(f.Engine.LastOperationResult!.Success);
            Assert.Equal("preview:VoltManager.exe", File.ReadAllText(Path.Combine(f.Destination, "VoltManager.exe")));
            Assert.Equal("3.0", f.Platform.Registration["DisplayVersion"]);
            Assert.Equal(oldSettings, File.ReadAllBytes(f.SettingsPath));
            Assert.Contains("extract-payload:False", transitions);
            Assert.Contains("register-update:False", transitions);
            Assert.Equal("complete-installation:True", transitions.Last());
        }

        [Fact]
        public async Task Changed_update_target_is_rejected_again_under_the_commit_lock()
        {
            using var f = new Fixture();
            await f.SeedStableInstallation();
            var oldFiles = f.SnapshotInstall();
            var oldArp = f.Platform.Registration.ToArray();
            f.Processes.AfterStopInstalled = () => f.RegistrationLocation = Path.Combine(f.Root, "another-install");

            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Engine.UpdateAsync(0, "3.0"));
            Assert.False(f.Engine.UpdatePayloadInstalled);
            Assert.Equal(oldFiles, f.SnapshotInstall());
            Assert.Equal(oldArp, f.Platform.Registration.ToArray());
            f.AssertNoSwapDirectories();
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly string Root;
            internal readonly string Destination;
            internal readonly string ForeignFile;
            internal readonly string SettingsPath;
            internal readonly FakePlatform Platform;
            internal readonly FakeProcesses Processes = new FakeProcesses();
            internal readonly InstallEngine Engine;
            internal string? RegistrationLocation;
            private string? _installedTrustedZip;

            internal Fixture()
            {
                Root = Path.Combine(Path.GetTempPath(), "VoltManagerSetupTests", Guid.NewGuid().ToString("N"));
                Destination = Path.Combine(Root, "VoltManager");
                ForeignFile = Path.Combine(Destination, "private.txt");
                string settingsDir = Path.Combine(Root, "profile");
                SettingsPath = Path.Combine(settingsDir, "settings.json");
                Directory.CreateDirectory(settingsDir);
                File.WriteAllText(SettingsPath, "{\"userProfile\":\"only synthetic data\"}");
                string stableZip = CreatePackage("stable");
                string previewZip = CreatePackage("preview");
                Platform = new FakePlatform(stableZip, previewZip, settingsDir);
                Engine = new InstallEngine(Processes, new FakePreview(Root), () => null,
                    (_, _) => throw new InvalidOperationException("Tests must not launch installers"),
                    () => RegistrationLocation ?? Destination, RequireFixturePath, () => _installedTrustedZip, Platform);
            }

            private string CreatePackage(string channel)
            {
                string path = Path.Combine(Root, channel + ".zip");
                using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (string relative in new[] { "VoltManager.exe", "VoltManager.dll", "wwwroot/page.html" })
                    using (var writer = new StreamWriter(archive.CreateEntry(relative).Open()))
                        writer.Write(channel + ":" + relative);
                return path;
            }

            internal InstallOptions Options(string channel) => new InstallOptions
            {
                InstallDir = Destination,
                UpdateChannel = channel,
                StartWithWindows = true,
            };
            internal Task InstallStable() => Engine.InstallAsync(Options("stable"), "1.0");
            internal Task InstallPreview() => Engine.InstallAsync(Options("preview"), "placeholder");
            internal async Task SeedStableInstallation()
            {
                await InstallStable();
                _installedTrustedZip = Platform.StablePayloadZip;
                File.WriteAllText(ForeignFile, "untouched");
            }

            private void RequireFixturePath(string path)
            {
                if (!Path.GetFullPath(path).StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Path is outside the synthetic installation fixture");
            }

            internal string[] SnapshotInstall() => Directory.Exists(Destination)
                ? Directory.GetFiles(Destination, "*", SearchOption.AllDirectories)
                    .Select(file => file.Substring(Destination.Length) + "=" + Convert.ToBase64String(File.ReadAllBytes(file)))
                    .OrderBy(item => item, StringComparer.Ordinal).ToArray()
                : Array.Empty<string>();
            internal void AssertNoSwapDirectories()
            {
                Assert.Empty(Directory.GetDirectories(Root, ".VoltManager.staging-*"));
                Assert.Empty(Directory.GetDirectories(Root, ".VoltManager.backup-*"));
            }
            internal void AssertInstalled(string channel)
            {
                Assert.Equal(channel + ":VoltManager.exe", File.ReadAllText(Path.Combine(Destination, "VoltManager.exe")));
                Assert.True(File.Exists(Path.Combine(Destination, "uninstall.exe")));
                Assert.Contains("VoltManager.exe", InstallManifest.ReadOwnedEntries(Destination));
                Assert.Equal(Destination, Platform.Registration["InstallLocation"]);
                Assert.Equal(channel == "preview" ? "2.0-beta" : "1.0", Platform.Registration["DisplayVersion"]);
                Assert.Contains("\"updateChannel\":\"" + channel + "\"", File.ReadAllText(SettingsPath));
                Assert.Contains("only synthetic data", File.ReadAllText(SettingsPath));
                AssertNoSwapDirectories();
            }

            public void Dispose() => Directory.Delete(Root, recursive: true);
        }

        private sealed class FakePlatform(string stableZip, string previewZip, string settingsDirectory) : InstallEngine.InstallPlatform
        {
            internal override string? StablePayloadZip => UsePreviewAsUpdate ? previewZip : stableZip;
            internal override string SettingsDirectory => settingsDirectory;
            internal bool RuntimeFailure;
            internal bool ArpFailure;
            internal bool ArpRestoreFailure;
            internal bool ChannelFailure;
            internal bool OptionalFailure;
            internal bool UsePreviewAsUpdate;
            internal string? FileFailure;
            internal int RegistrationCount;
            internal Action? AfterRegister;
            internal Action? AfterWriteSettings;
            internal Action? AfterExtract;
            internal readonly SortedDictionary<string, object> Registration = new SortedDictionary<string, object>(StringComparer.Ordinal);
            internal override Task EnsureWebView2(CancellationToken token, Action reportMissing)
                => RuntimeFailure ? throw new IOException("synthetic WebView2 unavailable") : Task.CompletedTask;
            internal override string ExtractPreview(PreviewReleaseDownload release, CancellationToken token)
            {
                string extract = Path.Combine(release.StagingDirectory, "payload.zip");
                File.Copy(previewZip, extract);
                return extract;
            }
            internal override Action CaptureArpRollback()
            {
                var original = Registration.ToArray();
                return () =>
                {
                    if (ArpRestoreFailure) throw new IOException("synthetic registration rollback failed");
                    Registration.Clear();
                    foreach (var item in original) Registration.Add(item.Key, item.Value);
                };
            }
            internal override void RegisterArp(string installDir, string version)
            {
                if (!File.Exists(Path.Combine(installDir, "uninstall.exe")))
                    throw new InvalidOperationException("ARP must not reference a missing uninstall executable.");
                Registration["InstallLocation"] = installDir;
                Registration["DisplayVersion"] = version;
                RegistrationCount++;
                if (ArpFailure) throw new IOException("synthetic registration failed after writing values");
                AfterRegister?.Invoke();
            }
            internal override void SaveChannel(InstallOptions options)
            {
                if (ChannelFailure) throw new IOException("synthetic settings cannot be saved");
                base.SaveChannel(options);
                AfterWriteSettings?.Invoke();
            }
            internal override void ExtractPayload(string zipPath, string destination)
            {
                base.ExtractPayload(zipPath, destination);
                AfterExtract?.Invoke();
            }
            internal override void CopyUninstaller(string source, Stream destination)
            {
                if (FileFailure == "uninstaller")
                {
                    destination.WriteByte(0x4d);
                    throw new IOException("synthetic uninstaller write failed mid-copy");
                }
                base.CopyUninstaller(source, destination);
            }
            internal override void WriteManifest(Stream destination, string[] entries)
            {
                if (FileFailure == "manifest")
                {
                    destination.WriteByte(0x7b);
                    throw new IOException("synthetic manifest write failed mid-copy");
                }
                base.WriteManifest(destination, entries);
            }
            internal override void MovePayloadEntry(string source, string destination)
            {
                if (FileFailure == "last move" && Path.GetFileName(source) == "wwwroot" &&
                    Path.GetFileName(Path.GetDirectoryName(source)!).StartsWith(".VoltManager.staging-", StringComparison.Ordinal))
                    throw new IOException("synthetic last move failed after prior moves");
                base.MovePayloadEntry(source, destination);
            }
            internal override void ApplyShortcuts(InstallOptions options)
            {
                if (OptionalFailure) throw new IOException("synthetic shortcut failure");
            }
            internal override void ApplyStartup(string installDir, List<string> warnings)
            {
                if (OptionalFailure) throw new IOException("synthetic startup failure");
            }
        }

        private sealed class FakePreview(string root) : IPreviewReleaseClient
        {
            public Task<PreviewReleaseDownload> DownloadLatestAsync(Action<double> onProgress, CancellationToken cancellationToken)
            {
                string run = Path.Combine(root, "preview-download-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(run);
                string image = Path.Combine(run, "setup.exe");
                File.Copy(typeof(InstallEngine).Assembly.Location, image);
                return Task.FromResult(new PreviewReleaseDownload(image, "2.0-beta", run, File.OpenRead(image)));
            }
        }

        private sealed class FakeProcesses : IInstallProcessOperations
        {
            internal int Stops;
            internal Action? AfterStopInstalled;
            public bool StopForInstall(string installDir) { Stops++; return true; }
            public bool StopInstalled(string installDir) { Stops++; AfterStopInstalled?.Invoke(); return true; }
            public Task<bool> WaitForExitAsync(int processId, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(true);
            public void Start(string fileName, string arguments) => throw new InvalidOperationException("Tests must not launch executables");
        }
    }
}

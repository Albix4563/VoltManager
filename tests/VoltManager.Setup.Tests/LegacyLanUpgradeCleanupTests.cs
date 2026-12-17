using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VoltManager.Setup.Engine;

namespace VoltManager.Setup.Tests
{
    public sealed class LegacyLanUpgradeCleanupTests
    {
        private const string PreviousExe = @"C:\Program Files\VoltManager\VoltManager.exe";

        [Theory]
        [InlineData(true, false, false, true)]
        [InlineData(false, false, false, false)]
        [InlineData(false, true, false, false)]
        [InlineData(true, false, true, false)]
        public async Task Only_a_completed_workflow_replacing_the_LAN_payload_can_clean(
            bool installSucceeded, bool cancelled, bool nextHasLan, bool shouldClean)
        {
            using var cts = new CancellationTokenSource();
            if (cancelled)
                cts.Cancel();
            var workflow = await SetupWorkflowRunner.RunAsync(new[]
            {
                new SetupWorkflowStep("replace-payload", _ => Task.CompletedTask),
                new SetupWorkflowStep("register-installation", _ => installSucceeded
                    ? Task.CompletedTask
                    : Task.FromException(new IOException("scripted failed registration")))
            }, cts.Token);
            var cleaned = new List<string>();

            LegacyLanUpgradeCleanup.AfterSuccessfulInstall(workflow, cts.Token, PreviousExe,
                _ => nextHasLan, (executable, _) => cleaned.Add(executable), _ => { });

            if (shouldClean)
                Assert.Equal(new[] { PreviousExe }, cleaned);
            else
                Assert.Empty(cleaned);
        }

        [Fact]
        public async Task Cancellation_before_cleanup_does_not_touch_the_previous_artifacts()
        {
            using var cts = new CancellationTokenSource();
            var workflow = await SetupWorkflowRunner.RunAsync(
                new[] { new SetupWorkflowStep("install", _ => Task.CompletedTask) }, cts.Token);
            cts.Cancel();
            var cleaned = new List<string>();

            LegacyLanUpgradeCleanup.AfterSuccessfulInstall(workflow, cts.Token, PreviousExe,
                _ => false, (executable, _) => cleaned.Add(executable), _ => { });

            Assert.Empty(cleaned);
        }

        [Fact]
        public async Task Fresh_install_does_not_probe_or_clean_legacy_artifacts()
        {
            var workflow = await SetupWorkflowRunner.RunAsync(
                new[] { new SetupWorkflowStep("install", _ => Task.CompletedTask) }, CancellationToken.None);

            LegacyLanUpgradeCleanup.AfterSuccessfulInstall(workflow, CancellationToken.None, null,
                _ => throw new InvalidOperationException("Fresh install inspected existing LAN assets"),
                (_, _) => throw new InvalidOperationException("Fresh install attempted cleanup"),
                warning => throw new InvalidOperationException(warning));
        }

        [Fact]
        public void Proven_profile_limits_attempts_to_the_two_owned_PIN_file_names()
        {
            string root = @"C:\Users\Test\AppData\Roaming\VoltManager";
            var files = new List<string>();
            var warnings = new List<string>();
            var firewallOwners = new List<string>();

            LegacyLanUpgradeCleanup.Cleanup(PreviousExe, () => root, files.Add,
                (exe, _) => firewallOwners.Add(exe), warnings.Add);

            Assert.Equal(new[] { Path.Combine(root, "remote-control-auth.json"),
                Path.Combine(root, "remote-control-auth.json.tmp") }, files);
            Assert.Equal(new[] { PreviousExe }, firewallOwners);
            Assert.Contains(warnings, s => s.Contains("certificate"));
        }

        [Fact]
        public void DesktopOwnershipRequiresEveryExplorerOwnerToMatchAndAtLeastOneKnownOwner()
        {
            const string setupUser = "S-1-5-21-1";
            const string otherUser = "S-1-5-21-2";

            Assert.True(InteractiveUserProfile.IsSoleDesktopOwner(setupUser, new[] { setupUser }));
            Assert.True(InteractiveUserProfile.IsSoleDesktopOwner(setupUser, new[] { setupUser, setupUser }));
            Assert.False(InteractiveUserProfile.IsSoleDesktopOwner(setupUser, Array.Empty<string?>()));
            Assert.False(InteractiveUserProfile.IsSoleDesktopOwner(null, new[] { setupUser }));
            Assert.False(InteractiveUserProfile.IsSoleDesktopOwner(setupUser, new string?[] { setupUser, null }));
            Assert.False(InteractiveUserProfile.IsSoleDesktopOwner(setupUser, new[] { setupUser, otherUser }));
            Assert.False(InteractiveUserProfile.IsSoleDesktopOwner(setupUser, new[] { otherUser, setupUser }));
        }

        [Fact]
        public void Unverified_or_different_profile_is_not_touched()
        {
            var warnings = new List<string>();

            LegacyLanUpgradeCleanup.Cleanup(PreviousExe, () => null,
                _ => throw new InvalidOperationException("Unverified profile reached file cleanup"),
                (_, _) => throw new InvalidOperationException("Unverified profile reached firewall cleanup"),
                warnings.Add);

            Assert.Single(warnings);
            Assert.Contains("profile", warnings[0]);
        }

        [Fact]
        public void Locked_PIN_file_does_not_block_independent_cleanup_or_fail_the_installation()
        {
            var visited = new List<string>();
            var warnings = new List<string>();

            LegacyLanUpgradeCleanup.Cleanup(PreviousExe, () => @"C:\Users\Test\AppData\Roaming\VoltManager",
                path =>
                {
                    visited.Add(Path.GetFileName(path));
                    if (path.EndsWith(".tmp", StringComparison.Ordinal))
                        return;
                    throw new IOException("scripted sharing violation");
                }, (exe, _) => visited.Add(exe), warnings.Add);

            Assert.Equal(new[] { "remote-control-auth.json", "remote-control-auth.json.tmp", PreviousExe }, visited);
            Assert.Contains(warnings, warning => warning.Contains("scripted sharing violation"));
        }

        [Theory]
        [InlineData(@"\\?\C:\Users\Test\AppData\Roaming\VoltManager\remote-control-auth.json", FileAttributes.Archive, true)]
        [InlineData(@"\\?\C:\Users\Test\AppData\Roaming\VoltManager\remote-control-auth.json", FileAttributes.ReparsePoint, false)]
        [InlineData(@"\\?\C:\Users\Test\AppData\Roaming\VoltManager\remote-control-auth.json", FileAttributes.Directory, false)]
        [InlineData(@"\\?\C:\Users\Else\AppData\Roaming\VoltManager\remote-control-auth.json", FileAttributes.Archive, false)]
        [InlineData(@"\\?\C:\Users\Test\AppData\Roaming\VoltManager\settings.json", FileAttributes.Archive, false)]
        public void PIN_cleanup_accepts_only_the_verified_regular_file(
            string resolvedPath, FileAttributes attributes, bool expected)
        {
            const string eligible = @"C:\Users\Test\AppData\Roaming\VoltManager\remote-control-auth.json";
            Assert.Equal(expected, OwnedLegacyLanPinFile.IsVerifiedHandle(eligible, resolvedPath, attributes));
        }

        [Theory]
        [InlineData("VoltManager LAN Remote Control", "VoltManager secure LAN remote control",
            @"C:\Program Files\VoltManager\VoltManager.exe", false, true)]
        [InlineData("VoltManager LAN Remote Control", "VoltManager secure LAN remote control",
            @"C:\Elsewhere\VoltManager.exe", false, false)]
        [InlineData("VoltManager LAN Remote Control", "unrelated owner",
            @"C:\Program Files\VoltManager\VoltManager.exe", false, false)]
        [InlineData("VoltManager LAN Remote Control", "VoltManager secure LAN remote control",
            @"C:\Program Files\VoltManager\VoltManager.exe", true, false)]
        [InlineData("Other firewall rule", "VoltManager secure LAN remote control",
            @"C:\Program Files\VoltManager\VoltManager.exe", false, false)]
        public void Firewall_removal_requires_unambiguous_name_description_and_verified_executable(
            string name, string description, string appPath, bool duplicate, bool shouldRemove)
        {
            var candidates = new List<(string, string?, string?)> { (name, description, appPath) };
            if (duplicate)
                candidates.Add(("VoltManager LAN Remote Control", null, @"C:\Elsewhere\Other.exe"));
            var removed = new List<string>();

            LegacyLanUpgradeCleanup.RemoveMatchingFirewallRule(PreviousExe, candidates, removed.Add, _ => { });

            if (shouldRemove)
                Assert.Equal(new[] { "VoltManager LAN Remote Control" }, removed);
            else
                Assert.Empty(removed);
        }
    }
}

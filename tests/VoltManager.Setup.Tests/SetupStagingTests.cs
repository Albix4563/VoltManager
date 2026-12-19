using System.Security.AccessControl;
using System.Security.Principal;
using VoltManager.Setup.Engine;

namespace VoltManager.Setup.Tests;

public sealed class SetupStagingTests
{
    [Fact]
    public void Only_admins_or_system_are_trusted_owners_of_the_updates_root()
    {
        Assert.True(SetupStaging.IsTrustedOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)));
        Assert.True(SetupStaging.IsTrustedOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)));
        // The interactive user could rewrite the DACL unelevated: ownership must move to Administrators.
        Assert.False(SetupStaging.IsTrustedOwner(WindowsIdentity.GetCurrent().User));
        Assert.False(SetupStaging.IsTrustedOwner(new SecurityIdentifier("S-1-5-21-1111111111-2222222222-3333333333-1001")));
        Assert.False(SetupStaging.IsTrustedOwner(null));
    }

    [Fact]
    public void Staged_update_path_must_be_a_file_directly_inside_one_child_directory()
    {
        string root = Path.Combine(Path.GetTempPath(), "ProgramData", "VoltManager", "Updates");
        string child = Path.Combine(root, "0123456789abcdef0123456789abcdef");

        const string image = "VoltManagerSetup-1a2b3c4d.exe";
        Assert.True(SetupStaging.IsStagedUpdateExecutable(Path.Combine(child, image), root));
        Assert.False(SetupStaging.IsStagedUpdateExecutable(Path.Combine(child, "random.exe"), root));
        Assert.False(SetupStaging.IsStagedUpdateExecutable(Path.Combine(child, "VoltManagerSetup-1.0.522.exe"), root));
        Assert.False(SetupStaging.IsStagedUpdateExecutable(Path.Combine(root, "foreign", image), root));
        Assert.False(SetupStaging.IsStagedUpdateExecutable(Path.Combine(root, image), root));
        Assert.False(SetupStaging.IsStagedUpdateExecutable(Path.Combine(child, "nested", image), root));
        Assert.False(SetupStaging.IsStagedUpdateExecutable(Path.Combine(root + "-other", Path.GetFileName(child), image), root));
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public void Reboot_queue_targets_only_this_setup_and_run_and_reports_partial_outcomes(
        bool queueFile, bool queueDirectory, bool throws)
    {
        string root = Path.Combine(Path.GetTempPath(), "VoltManagerStagingTests", Guid.NewGuid().ToString("N"));
        string updates = Path.Combine(root, "ProgramData", "VoltManager", "Updates");
        string run = Path.Combine(updates, "0123456789abcdef0123456789abcdef");
        string image = Path.Combine(run, "VoltManagerSetup-123456ab.exe");
        string sibling = Path.Combine(run, "foreign.txt");
        Directory.CreateDirectory(run);
        File.WriteAllText(image, "synthetic current setup"); File.WriteAllText(sibling, "preserve");
        var queued = new List<string>(); var info = new List<string>(); var warnings = new List<string>();
        try
        {
            SetupStaging.ScheduleDownloadedUpdateCleanup(image, updates, root, path =>
            {
                queued.Add(path);
                if (throws && path == run) throw new IOException("Fixture queue failure.");
                return path == image ? queueFile : queueDirectory;
            }, info.Add, warnings.Add, (dir, file) => dir == run && file == image);
            Assert.Equal(queueFile ? new[] { image, run } : new[] { image }, queued);
            Assert.Equal("preserve", File.ReadAllText(sibling));
            Assert.True(File.Exists(image)); // Queue acceptance is not immediate removal.
            if (queueFile && queueDirectory)
            {
                Assert.Contains("reboot", Assert.Single(info)); Assert.Empty(warnings);
            }
            else
            {
                Assert.Empty(info);
                string warning = Assert.Single(warnings);
                Assert.Contains(queueFile ? "directory was not queued" : "could not be queued", warning);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [ElevatedWindowsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Native_staging_ACLs_control_update_cleanup_and_GUID_uninstaller_recognition(bool protectRun)
    {
        // Use the real ProgramData ACL (read only) and a unique disposable product sibling.
        // Neither the installed product nor a user's download/temp directory is opened.
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.True(Path.IsPathRooted(programData), "Windows did not provide an absolute ProgramData path.");
        string product = Path.Combine(programData, "VoltManager.StagingTest." + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(product));
        Directory.CreateDirectory(product);
        string updates = Path.Combine(product, "Updates");
        var directories = new Stack<string>(new[] { product, updates });
        string? setup = null, uninstaller = null;
        try
        {
            // Exactly the production ACL writer and GUID-run creation, not a recreated test DACL.
            string run = SetupStaging.CreateProtectedRunDirectory(updates);
            directories.Push(run);
            if (!protectRun)
            {
                // A fresh sibling only inherits the restricted ACL. No permissions are widened.
                run = Directory.CreateDirectory(Path.Combine(updates, Guid.NewGuid().ToString("N"))).FullName;
                directories.Push(run);
            }
            Assert.Equal(protectRun, Directory.GetAccessControl(run).AreAccessRulesProtected);
            setup = Path.Combine(run, "VoltManagerSetup-123456ab.exe");
            uninstaller = Path.Combine(run, Guid.NewGuid().ToString("N") + ".exe");
            const string contents = "inert, test-owned setup image";
            File.WriteAllText(setup, contents);
            File.Copy(setup, uninstaller); // Same copy and GUID naming as a staged uninstaller; never launched.

            AssertNativeStagingOutcomes(setup, uninstaller, updates, protectRun);
            Assert.Equal(contents, File.ReadAllText(setup));
            Assert.Equal(contents, File.ReadAllText(uninstaller));
        }
        finally
        {
            // Only our named fixture files and empty fixture directories, never a recursive sweep.
            if (uninstaller != null) File.Delete(uninstaller);
            if (setup != null) File.Delete(setup);
            foreach (string directory in directories)
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: false);
        }
    }

    private static void AssertNativeStagingOutcomes(string setup, string uninstaller, string updates, bool protectRun)
    {
        string run = Path.GetDirectoryName(setup)!;
        string unusedTemp = Path.Combine(updates, "unused-temp");
        var queued = new List<string>();
        var warnings = new List<string>();
        bool RecordOnly(string path) { queued.Add(path); return true; } // Never call MoveFileEx.
        SetupStaging.ScheduleDownloadedUpdateCleanup(setup, updates, unusedTemp, RecordOnly, _ => { }, warnings.Add);
        if (protectRun)
        {
            // In particular, a verifier that rejects every real ACL must fail this row.
            Assert.Equal(new[] { setup, run }, queued);
            Assert.Empty(warnings);
        }
        else
        {
            Assert.Empty(queued);
            Assert.Contains("not a verified", Assert.Single(warnings));
        }

        Assert.Equal(protectRun, SetupStaging.IsStagedUninstallerExecutable(uninstaller, updates));
        Assert.False(SetupStaging.IsStagedUninstallerExecutable(setup, updates));
        queued.Clear();
        SetupStaging.ScheduleDownloadedUpdateCleanup(uninstaller, updates, unusedTemp, RecordOnly, _ => { }, warnings.Add);
        Assert.Empty(queued); // Even a verified GUID uninstaller is not a downloaded update.
    }

    [Fact]
    public void Manual_unprotected_foreign_and_uninstaller_images_are_not_update_cleanup_targets()
    {
        string fixture = Path.Combine(Path.GetTempPath(), "VoltManagerStagingTests", Guid.NewGuid().ToString("N"));
        string root = Path.Combine(fixture, "Updates");
        string run = Path.Combine(root, "0123456789abcdef0123456789abcdef");
        string modern = Path.Combine(run, "VoltManagerSetup-123456ab.exe");
        string uninstall = Path.Combine(run, "abcdefff0123456789abcdef01234567.exe");
        Directory.CreateDirectory(run);
        try
        {
            foreach (string image in new[] { modern, uninstall, Path.Combine(fixture, "VoltManagerSetup-123456ab.exe"),
                Path.Combine(run, "VoltManagerSetup-1.0.522.exe") })
            {
                File.WriteAllText(image, "keep");
                var queued = new List<string>(); var warnings = new List<string>(); var info = new List<string>();
                SetupStaging.ScheduleDownloadedUpdateCleanup(image, root, fixture, path => { queued.Add(path); return true; },
                    info.Add, warnings.Add, (dir, file) => file != modern);
                Assert.Empty(queued);
                Assert.Equal("keep", File.ReadAllText(image));
                Assert.Contains("not a verified", Assert.Single(info.Concat(warnings)));
            }
            Assert.True(SetupStaging.IsStagedUninstallerExecutable(uninstall, root, (dir, file) => dir == run && file == uninstall));
            Assert.False(SetupStaging.IsStagedUninstallerExecutable(uninstall, root, (_, _) => false));
            Assert.False(SetupStaging.IsStagedUninstallerExecutable(modern, root, (_, _) => true));
        }
        finally { Directory.Delete(fixture, true); }
    }

    [Fact]
    public void Legacy_cleanup_only_queues_the_exact_running_image_not_the_temp_folder()
    {
        string root = Path.Combine(Path.GetTempPath(), "VoltManagerLegacyTests", Guid.NewGuid().ToString("N"));
        string temp = Path.Combine(root, "Temp");
        string image = Path.Combine(temp, "VoltManagerUpdate.exe");
        string nested = Path.Combine(temp, "user", "VoltManagerUpdate.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        File.WriteAllText(image, "legacy"); File.WriteAllText(nested, "manual");
        var queue = new List<string>(); var notes = new List<string>(); var warnings = new List<string>();
        try
        {
            foreach (string self in new[] { nested, image })
                SetupStaging.ScheduleDownloadedUpdateCleanup(self, Path.Combine(root, "Updates"), temp,
                    path => { queue.Add(path); return true; }, notes.Add, warnings.Add);
            Assert.Equal(new[] { image }, queue);
            Assert.Empty(warnings); Assert.Contains(notes, message => message.Contains("reboot"));
            Assert.Equal("manual", File.ReadAllText(nested));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Junction_run_directory_cannot_authorize_deferred_deletion_of_external_executable()
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "VoltManagerStagingPathTests", Guid.NewGuid().ToString("N"));
        string updatesRoot = Path.Combine(sandbox, "Updates");
        string unrelated = Path.Combine(sandbox, "unrelated");
        string runDirectory = Path.Combine(updatesRoot, Guid.NewGuid().ToString("N"));
        string externalExecutable = Path.Combine(unrelated, "VoltManagerSetup-123456ab.exe");
        Directory.CreateDirectory(updatesRoot);
        Directory.CreateDirectory(unrelated);
        File.WriteAllText(externalExecutable, "sentinel");

        try
        {
            using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", "/c mklink /J \"" + runDirectory + "\" \"" + unrelated + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            mklink!.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
            Assert.True(SetupStaging.IsReparsePoint(runDirectory));

            // The path looks like a staging child, but resolves to an unrelated file.
            // This validation must not authorize MoveFileEx(delete-on-reboot).
            Assert.False(SetupStaging.IsStagedUpdateExecutable(
                Path.Combine(runDirectory, "VoltManagerSetup-123456ab.exe"), updatesRoot));
            Assert.Equal("sentinel", File.ReadAllText(externalExecutable));
        }
        finally
        {
            try { if (Directory.Exists(runDirectory)) Directory.Delete(runDirectory, false); } catch { }
            try { Directory.Delete(sandbox, true); } catch { }
        }
    }

    [Fact]
    public void Protected_acl_disables_inheritance_and_grants_only_admins_and_system()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "VoltManagerAclTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        DirectorySecurity original = Directory.GetAccessControl(root);

        try
        {
            if (!IsElevated())
            {
                // Unelevated the owner cannot be handed to Administrators: the call must fail closed.
                Assert.ThrowsAny<Exception>(() => SetupStaging.ApplyProtectedAcl(root));
                return;
            }

            SetupStaging.ApplyProtectedAcl(root);
            Assert.Equal(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                Directory.GetAccessControl(root, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));

            DirectorySecurity actual = Directory.GetAccessControl(root);
            Assert.True(actual.AreAccessRulesProtected);
            var rules = actual.GetAccessRules(
                    includeExplicit: true,
                    includeInherited: true,
                    targetType: typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToArray();

            Assert.Equal(2, rules.Length);
            Assert.All(rules, rule =>
            {
                Assert.False(rule.IsInherited);
                Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
                Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights & FileSystemRights.FullControl);
            });

            string[] sids = rules
                .Select(rule => ((SecurityIdentifier)rule.IdentityReference).Value)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            string[] expected =
            {
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value,
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value,
            };
            Array.Sort(expected, StringComparer.Ordinal);
            Assert.Equal(expected, sids);
        }
        finally
        {
            try { Directory.SetAccessControl(root, original); } catch { }
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void Junction_updates_root_is_rejected_before_anything_is_staged()
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "VoltManagerJunctionTests", Guid.NewGuid().ToString("N"));
        string target = Path.Combine(sandbox, "target");
        string root = Path.Combine(sandbox, "Updates");
        Directory.CreateDirectory(target);
        try
        {
            using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", "/c mklink /J \"" + root + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            }))
            {
                mklink!.WaitForExit();
                Assert.Equal(0, mklink.ExitCode);
            }
            Assert.True(SetupStaging.IsReparsePoint(root));

            Assert.Throws<InvalidDataException>(() => SetupStaging.CreateProtectedRunDirectory(root));
            Assert.Empty(Directory.GetFileSystemEntries(target));
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, false); } catch { }
            try { Directory.Delete(sandbox, true); } catch { }
        }
    }

    [Fact]
    public void Junction_above_updates_root_is_rejected_without_creating_or_resecuring_directories()
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "VoltManagerStagingAncestryTests", Guid.NewGuid().ToString("N"));
        string outside = Path.Combine(sandbox, "outside");
        string alias = Path.Combine(sandbox, "alias");
        string updatesRoot = Path.Combine(alias, "VoltManager", "Updates");
        Directory.CreateDirectory(outside);

        try
        {
            using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", "/c mklink /J \"" + alias + "\" \"" + outside + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            mklink!.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);

            Assert.Throws<InvalidDataException>(() => SetupStaging.CreateProtectedRunDirectory(updatesRoot));
            Assert.Empty(Directory.GetFileSystemEntries(outside));
        }
        finally
        {
            try { if (Directory.Exists(alias)) Directory.Delete(alias, false); } catch { }
            try { Directory.Delete(sandbox, true); } catch { }
        }
    }

    [Fact]
    public void Deferred_cleanup_rejects_nested_junction_without_scheduling_or_removing_external_content()
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "VoltManagerStagingCleanupTests", Guid.NewGuid().ToString("N"));
        string run = Path.Combine(sandbox, "run");
        string outside = Path.Combine(sandbox, "outside");
        string junction = Path.Combine(run, "nested-junction");
        string externalFile = Path.Combine(outside, "personal.txt");
        Directory.CreateDirectory(run);
        Directory.CreateDirectory(outside);
        File.WriteAllText(externalFile, "unrelated sentinel");

        try
        {
            using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", "/c mklink /J \"" + junction + "\" \"" + outside + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            mklink!.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);

            // Unlike Directory.EnumerateFiles(..., AllDirectories), the cleanup preflight
            // must find the junction without descending into the external target.
            Assert.True(SetupStaging.ContainsReparsePointInTree(run));
            var warnings = new List<string>();
            SetupStaging.DeleteRunDirectoryBestEffort(run, warnings.Add);

            Assert.True(Directory.Exists(run)); // fail closed, never call MoveFileEx
            Assert.Contains(warnings, warning => warning.IndexOf("reparse point", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.Equal("unrelated sentinel", File.ReadAllText(externalFile));
        }
        finally
        {
            try { if (Directory.Exists(junction)) Directory.Delete(junction, false); } catch { }
            try { Directory.Delete(sandbox, true); } catch { }
        }
    }

    private sealed class ElevatedWindowsTheoryAttribute : TheoryAttribute
    {
        public ElevatedWindowsTheoryAttribute()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                Skip = "Requires Windows filesystem ACLs.";
            else if (!IsElevated() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
                Skip = "Requires an elevated Windows test process to create authentic protected staging.";
            // On hosted Windows CI, lack of the expected elevation must fail the test, not silently skip it.
        }
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

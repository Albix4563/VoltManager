using System.IO;
using System.Text.Json;
using VoltManager.Features.Settings;

namespace VoltManager.Tests;

public sealed class SettingsUnreadMainTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void First_save_after_locked_start_preserves_original_bytes_independently_of_rotating_backup(bool hasBackup)
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup);
        byte[] unread = File.ReadAllBytes(sample.Path);
        byte[]? lastKnownGood = hasBackup ? File.ReadAllBytes(sample.Backup) : null;

        var settings = sample.LoadWhileLocked();
        Assert.Equal(hasBackup ? "en" : "", settings.Current.Language);
        Assert.Equal(unread, File.ReadAllBytes(sample.Path));
        Assert.Empty(sample.Archives());
        settings.Update(state => state.Language = "es");

        string archive = Assert.Single(sample.Archives());
        Assert.Equal(unread, File.ReadAllBytes(archive));
        Assert.Equal("es", new SettingsService(sample.Path).Current.Language);
        if (lastKnownGood != null)
            Assert.Equal(lastKnownGood, File.ReadAllBytes(sample.Backup));

        settings.Update(state => state.Language = "zh");
        Assert.Equal(archive, Assert.Single(sample.Archives()));
        Assert.Equal(unread, File.ReadAllBytes(archive));
        Assert.Equal("zh", new SettingsService(sample.Path).Current.Language);
    }

    [Fact]
    public void Failed_preservation_rejects_the_save_and_retry_keeps_the_original()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        byte[] unread = File.ReadAllBytes(sample.Path);
        byte[] backup = File.ReadAllBytes(sample.Backup);
        bool fail = true;
        var settings = sample.LoadWhileLocked((source, destination, archive) =>
        {
            if (fail) throw new IOException("Synthetic preservation failure");
            File.Replace(source, destination, archive);
        });
        int changes = 0;
        settings.SettingsChanged += _ => changes++;

        Assert.Throws<IOException>(() => settings.Update(state => state.Language = "es"));
        Assert.Equal(unread, File.ReadAllBytes(sample.Path));
        Assert.Equal(backup, File.ReadAllBytes(sample.Backup));
        Assert.Equal("en", settings.Current.Language);
        Assert.Equal(0, changes);
        Assert.Empty(sample.Archives());
        Assert.Empty(sample.TemporaryFiles());

        fail = false;
        settings.Update(state => state.Language = "es");
        Assert.Equal(unread, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal("es", settings.Current.Language);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Blocked_archive_path_keeps_the_unread_files_and_allows_a_retry()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        byte[] unread = File.ReadAllBytes(sample.Path);
        byte[] backup = File.ReadAllBytes(sample.Backup);
        var settings = sample.LoadWhileLocked();
        File.WriteAllText(sample.ArchiveDirectory, "synthetic directory obstruction");

        Assert.ThrowsAny<IOException>(() => settings.Save());
        Assert.Equal(unread, File.ReadAllBytes(sample.Path));
        Assert.Equal(backup, File.ReadAllBytes(sample.Backup));
        Assert.Equal("en", settings.Current.Language);
        Assert.Empty(sample.TemporaryFiles());

        File.Delete(sample.ArchiveDirectory);
        settings.Save();
        Assert.Equal(unread, File.ReadAllBytes(Assert.Single(sample.Archives())));
    }

    [Fact]
    public void First_save_does_not_overwrite_a_backup_that_was_also_unreadable_at_startup()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        byte[] unread = File.ReadAllBytes(sample.Path);
        byte[] backup = File.ReadAllBytes(sample.Backup);
        SettingsService settings;
        using (new FileStream(sample.Backup, FileMode.Open, FileAccess.Read, FileShare.None))
            settings = sample.LoadWhileLocked();

        Assert.Equal("", settings.Current.Language);
        settings.Update(state => state.Language = "es");

        Assert.Equal(backup, File.ReadAllBytes(sample.Backup));
        Assert.Equal(unread, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal("es", settings.Current.Language);
    }

    [Fact]
    public void Uses_the_actual_file_at_replace_time_not_a_copy_of_an_earlier_version()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        byte[] fresh = "{\"language\":\"zh\",\"themeColor\":\"Blue\"}\n "u8.ToArray();
        var settings = sample.LoadWhileLocked((source, destination, archive) =>
        {
            // An independent writer completed a replacement after recovery was prepared.
            Assert.Equal(sample.Path, destination);
            File.WriteAllBytes(destination, fresh);
            File.Replace(source, destination, archive);
        });

        settings.Update(state => state.Language = "es");

        Assert.Equal(fresh, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal("es", settings.Current.Language);
    }

    [Fact]
    public void A_file_appearing_after_first_run_defaults_is_also_preserved()
    {
        using var sample = new FakeProfile();
        var settings = new SettingsService(sample.Path);
        byte[] appeared = "{\"language\":\"zh\",\"themeColor\":\"Blue\"}\r\n"u8.ToArray();
        File.WriteAllBytes(sample.Path, appeared);

        settings.Update(state => state.Language = "es");

        Assert.Equal(appeared, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal("es", new SettingsService(sample.Path).Current.Language);
    }

    [Fact]
    public void Partial_replace_does_not_remove_the_already_archived_original_or_publish_the_save()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        byte[] unread = File.ReadAllBytes(sample.Path);
        byte[] backup = File.ReadAllBytes(sample.Backup);
        var settings = sample.LoadWhileLocked((_, destination, archive) =>
        {
            // ReplaceFileW can report failure with the old file already under its backup name.
            File.Move(destination, archive);
            throw new IOException("Synthetic partial replace");
        });
        int changes = 0;
        settings.SettingsChanged += _ => changes++;

        Assert.Throws<IOException>(() => settings.Update(state => state.Language = "es"));
        Assert.False(File.Exists(sample.Path));
        Assert.Equal(backup, File.ReadAllBytes(sample.Backup));
        Assert.Equal("en", settings.Current.Language);
        Assert.Equal(0, changes);
        Assert.Empty(sample.TemporaryFiles());
        string preserved = Assert.Single(sample.Archives());
        Assert.Equal(unread, File.ReadAllBytes(preserved));

        settings.Update(state => state.Language = "es");
        Assert.Equal("es", new SettingsService(sample.Path).Current.Language);
        Assert.Equal(1, changes);
        Assert.Equal(preserved, Assert.Single(sample.Archives()));
        Assert.Equal(unread, File.ReadAllBytes(preserved));
    }

    [Fact]
    public void Blocked_corrupt_copy_cannot_bypass_protection_during_startup_restore_or_legacy_migration()
    {
        using var sample = new FakeProfile();
        byte[] corrupt = "{ broken main"u8.ToArray();
        byte[] legacyBackup = "{\"language\":\"en\",\"theme\":\"dark\"}"u8.ToArray();
        File.WriteAllBytes(sample.Path, corrupt);
        File.WriteAllBytes(sample.Backup, legacyBackup);
        Directory.CreateDirectory(sample.Path + ".corrupt"); // Make the legacy diagnostic copy fail.
        File.WriteAllText(sample.ArchiveDirectory, "synthetic directory obstruction");

        var recovered = new SettingsService(sample.Path);
        Assert.Equal("en", recovered.Current.Language);
        Assert.Equal(corrupt, File.ReadAllBytes(sample.Path));
        Assert.Equal(legacyBackup, File.ReadAllBytes(sample.Backup));
        Assert.Empty(sample.TemporaryFiles());

        File.Delete(sample.ArchiveDirectory);
        recovered.Update(state => state.Language = "es");
        Assert.Equal(corrupt, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal(legacyBackup, File.ReadAllBytes(sample.Backup));
        Assert.Equal("es", new SettingsService(sample.Path).Current.Language);
    }

    [Fact]
    public async Task Concurrent_first_saves_create_one_archive_and_keep_all_mutations()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        byte[] unread = File.ReadAllBytes(sample.Path);
        var settings = sample.LoadWhileLocked();
        const int count = 24;
        await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Run(() =>
            settings.Update(state => state.PlanGuidMap["temporary-" + i] = "fake-" + i))));

        Assert.Equal(unread, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal(count, new SettingsService(sample.Path).Current.PlanGuidMap.Count);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Two_saves_after_an_unread_backup_preserve_its_bytes_and_resume_normal_rotation(
        bool corruptMain, bool useFallback)
    {
        using var sample = new FakeProfile();
        byte[] unread = sample.WriteBackupForRotation(corruptMain);
        int rotations = 0;
        var settings = sample.LoadWithBackupLocked((source, destination, archive) =>
        {
            if (archive == sample.Backup)
            {
                rotations++;
                if (useFallback) throw new PlatformNotSupportedException("Synthetic ordinary replace fallback");
            }
            File.Replace(source, destination, archive);
        });
        Assert.Equal("", settings.Current.Language);

        settings.Update(state => state.Language = "es");
        settings.Update(state => state.Language = "zh");

        string copy = Assert.Single(sample.Archives().Where(file => unread.SequenceEqual(File.ReadAllBytes(file))));
        Assert.Equal("zh", new SettingsService(sample.Path).Current.Language);
        Assert.Equal("es", sample.ReadBackupLanguage());

        settings.Update(state => state.Language = "it");
        Assert.Equal(1, rotations); // The next write uses the usual replace or copy/move fallback.
        Assert.Equal(copy, Assert.Single(sample.Archives().Where(file => unread.SequenceEqual(File.ReadAllBytes(file)))));
        Assert.Equal("zh", sample.ReadBackupLanguage());
        Assert.Equal("it", new SettingsService(sample.Path).Current.Language);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Archive_failure_does_not_change_main_backup_or_runtime_and_second_save_can_retry(bool corruptMain)
    {
        using var sample = new FakeProfile();
        byte[] unread = sample.WriteBackupForRotation(corruptMain);
        var settings = sample.LoadWithBackupLocked();
        settings.Update(state => state.Language = "es");
        byte[] firstMain = File.ReadAllBytes(sample.Path);
        int changes = 0;
        settings.SettingsChanged += _ => changes++;

        string parked = sample.ArchiveDirectory + "-parked";
        if (Directory.Exists(sample.ArchiveDirectory)) Directory.Move(sample.ArchiveDirectory, parked);
        File.WriteAllText(sample.ArchiveDirectory, "synthetic archive obstruction");

        try
        {
            Assert.True(Record.Exception(() => settings.Update(state => state.Language = "zh"))
                is IOException or UnauthorizedAccessException);
            Assert.Equal(firstMain, File.ReadAllBytes(sample.Path));
            Assert.Equal(unread, File.ReadAllBytes(sample.Backup));
            Assert.Equal("es", settings.Current.Language);
            Assert.Equal(0, changes);
            Assert.Empty(sample.TemporaryFiles());
        }
        finally
        {
            File.Delete(sample.ArchiveDirectory);
            if (Directory.Exists(parked)) Directory.Move(parked, sample.ArchiveDirectory);
        }

        settings.Update(state => state.Language = "zh");
        Assert.Equal("zh", settings.Current.Language);
        Assert.Equal(1, changes);
        Assert.Single(sample.Archives().Where(file => unread.SequenceEqual(File.ReadAllBytes(file))));
    }

    [Fact]
    public void An_unread_backup_is_protected_on_the_first_rotation_even_when_main_loaded()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        byte[] unread = File.ReadAllBytes(sample.Backup);
        var settings = sample.LoadWithBackupLocked();
        Assert.Equal("it", settings.Current.Language);

        settings.Update(state => state.Language = "es");

        Assert.Equal(unread, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal("it", sample.ReadBackupLanguage());
        Assert.Equal("es", settings.Current.Language);
    }

    [Fact]
    public void Legacy_main_defers_migration_save_while_backup_is_unreadable()
    {
        using var sample = new FakeProfile();
        byte[] unread = sample.WriteBackupForRotation(corruptMain: false);
        byte[] legacyMain = "{\"language\":\"it\",\"theme\":\"dark\"}\r\n"u8.ToArray();
        File.WriteAllBytes(sample.Path, legacyMain);

        var settings = sample.LoadWithBackupLocked();

        Assert.Equal("it", settings.Current.Language);
        Assert.Equal(legacyMain, File.ReadAllBytes(sample.Path));
        Assert.Equal(unread, File.ReadAllBytes(sample.Backup));
        Assert.Empty(sample.Archives());
        settings.Save();
        Assert.Equal(unread, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.NotEqual(legacyMain, File.ReadAllBytes(sample.Path));
    }

    [Fact]
    public void A_directory_at_the_unread_backup_path_is_not_moved_or_overwritten()
    {
        using var sample = new FakeProfile();
        sample.WriteBackupForRotation(corruptMain: false);
        var settings = sample.LoadWithBackupLocked();
        settings.Update(state => state.Language = "es");
        byte[] firstMain = File.ReadAllBytes(sample.Path);
        string sentinel = sample.OccupyBackupPathWithDirectory();

        settings.Update(state => state.Language = "zh");

        Assert.Equal("synthetic directory contents", File.ReadAllText(sentinel));
        Assert.Equal(firstMain, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal("zh", new SettingsService(sample.Path).Current.Language);
        Assert.Empty(sample.TemporaryFiles());
    }

    [Fact]
    public void Healthy_main_saves_with_persistently_unusable_backup_and_reuses_one_recovery_slot()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        string sentinel = sample.OccupyBackupPathWithDirectory();
        var settings = new SettingsService(sample.Path);

        string? firstSlot = null;
        for (int i = 0; i < 5; i++)
        {
            if (i == 3) settings = new SettingsService(sample.Path);
            byte[] previous = File.ReadAllBytes(sample.Path);
            int index = i;
            settings.Update(state => state.PlanGuidMap["test"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture));

            string currentSlot = Assert.Single(sample.Archives());
            firstSlot ??= currentSlot;
            Assert.Equal(firstSlot, currentSlot);
            Assert.Equal(previous, File.ReadAllBytes(currentSlot));
            Assert.Equal("synthetic directory contents", File.ReadAllText(sentinel));
            Assert.Empty(sample.TemporaryFiles());
        }

        Assert.Equal("4", new SettingsService(sample.Path).Current.PlanGuidMap["test"]);
    }

    [Fact]
    public void Healthy_main_archives_the_actual_bytes_at_replace_boundary()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        string sentinel = sample.OccupyBackupPathWithDirectory();
        byte[] refreshed = "{\"language\":\"zh\",\"themeColor\":\"Blue\"}\n "u8.ToArray();
        var settings = new SettingsService(sample.Path, (source, destination, archive) =>
        {
            Assert.Equal(sample.Path, destination);
            Assert.NotEqual(sample.Backup, archive);
            File.WriteAllBytes(destination, refreshed);
            File.Replace(source, destination, archive);
        });

        settings.Update(state => state.Language = "es");

        Assert.Equal(refreshed, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal("synthetic directory contents", File.ReadAllText(sentinel));
        Assert.Equal("es", settings.Current.Language);
    }

    [Fact]
    public void Unavailable_backup_and_failed_main_archive_do_not_publish_and_allow_retry()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        string sentinel = sample.OccupyBackupPathWithDirectory();
        byte[] previous = File.ReadAllBytes(sample.Path);
        bool fail = true;
        var settings = new SettingsService(sample.Path, (source, destination, archive) =>
        {
            if (fail) throw new IOException("Synthetic protected main replacement refusal");
            File.Replace(source, destination, archive);
        });
        int changes = 0;
        settings.SettingsChanged += _ => changes++;

        Assert.Throws<IOException>(() => settings.Update(state => state.Language = "es"));
        Assert.Equal(previous, File.ReadAllBytes(sample.Path));
        Assert.Equal("synthetic directory contents", File.ReadAllText(sentinel));
        Assert.Equal("it", settings.Current.Language);
        Assert.Equal(0, changes);
        Assert.Empty(sample.Archives());

        fail = false;
        settings.Update(state => state.Language = "es");
        Assert.Equal(previous, File.ReadAllBytes(Assert.Single(sample.Archives())));
        Assert.Equal("es", settings.Current.Language);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Backup_unavailable_during_degraded_save_is_still_archived_after_unlock_and_restart()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        byte[] originalBackup = File.ReadAllBytes(sample.Backup);
        string sentinel = sample.OccupyBackupPathWithDirectory();
        byte[] originalMain = File.ReadAllBytes(sample.Path);

        var degraded = new SettingsService(sample.Path);
        degraded.Update(state => state.Language = "es");
        string mainRecovery = Assert.Single(sample.Archives());
        Assert.Equal(originalMain, File.ReadAllBytes(mainRecovery));
        Assert.True(File.Exists(sample.PendingMarker));

        File.Delete(sentinel);
        Directory.Delete(sample.Backup);
        File.WriteAllBytes(sample.Backup, originalBackup);
        var restarted = new SettingsService(sample.Path);
        Assert.Equal("es", restarted.Current.Language);

        restarted.Update(state => state.Language = "zh");

        Assert.False(File.Exists(sample.PendingMarker));
        Assert.Equal(originalMain, File.ReadAllBytes(mainRecovery));
        Assert.Single(sample.Archives(), file => originalBackup.SequenceEqual(File.ReadAllBytes(file)));
        Assert.Equal("es", sample.ReadBackupLanguage());
        Assert.Equal("zh", new SettingsService(sample.Path).Current.Language);
    }

    [Fact]
    public void Unavailable_backup_and_occupied_marker_path_fail_without_replacing_main()
    {
        using var sample = new FakeProfile();
        sample.WriteNewerMain(hasBackup: true);
        string sentinel = sample.OccupyBackupPathWithDirectory();
        byte[] previous = File.ReadAllBytes(sample.Path);
        Directory.CreateDirectory(sample.ArchiveDirectory);
        File.WriteAllText(sample.PendingMarker, "not a recovery transaction id");
        var settings = new SettingsService(sample.Path);

        Assert.True(Record.Exception(() => settings.Update(state => state.Language = "es"))
            is IOException or UnauthorizedAccessException);
        Assert.Equal(previous, File.ReadAllBytes(sample.Path));
        Assert.Equal("synthetic directory contents", File.ReadAllText(sentinel));
        Assert.Equal("not a recovery transaction id", File.ReadAllText(sample.PendingMarker));
        Assert.Equal("it", settings.Current.Language);
    }

    [Fact]
    public void Removed_unread_backup_does_not_block_the_next_save_or_create_phantom_archives()
    {
        using var sample = new FakeProfile();
        sample.WriteBackupForRotation(corruptMain: false);
        var settings = sample.LoadWithBackupLocked();
        settings.Update(state => state.Language = "es");
        File.Delete(sample.Backup);

        settings.Update(state => state.Language = "zh");

        Assert.Empty(sample.Archives());
        Assert.Equal("es", sample.ReadBackupLanguage());
        Assert.Equal("zh", settings.Current.Language);
    }

    private sealed class FakeProfile : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("VoltManager-unread-test-").FullName;

        public string Path => System.IO.Path.Combine(_root, "settings.json");
        public string Backup => Path + ".bak";
        public string ArchiveDirectory => System.IO.Path.Combine(_root, SettingsStore.ImportBackupFolder);
        public string PendingMarker => System.IO.Path.Combine(ArchiveDirectory, "settings-backup-preservation.pending");
        public IEnumerable<string> Archives() => Directory.Exists(ArchiveDirectory)
            ? Directory.EnumerateFiles(ArchiveDirectory, "settings-before-recovery-*.json")
            : [];
        public IEnumerable<string> TemporaryFiles() => Directory.EnumerateFiles(_root, "*.tmp");

        public void WriteNewerMain(bool hasBackup)
        {
            var settings = new SettingsService(Path);
            settings.Update(state => state.Language = "en");
            settings.Update(state =>
            {
                state.Language = "it";
                state.PlanGuidMap["unread-only"] = "sample-guid";
            });
            File.AppendAllText(Path, "\r\n  \r\n");
            if (!hasBackup) File.Delete(Backup);
        }

        public string OccupyBackupPathWithDirectory()
        {
            File.Delete(Backup);
            Directory.CreateDirectory(Backup);
            string sentinel = System.IO.Path.Combine(Backup, "keep.txt");
            File.WriteAllText(sentinel, "synthetic directory contents");
            return sentinel;
        }

        public string? ReadBackupLanguage()
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(Backup));
            return json.RootElement.GetProperty("language").GetString();
        }

        public byte[] WriteBackupForRotation(bool corruptMain)
        {
            byte[] unread = "{\"language\":\"en\",\"themeColor\":\"Blue\"}\r\n  "u8.ToArray();
            File.WriteAllBytes(Backup, unread);
            if (corruptMain) File.WriteAllText(Path, "{ synthetic corrupt main");
            return unread;
        }

        public SettingsService LoadWithBackupLocked(Action<string, string, string>? replace = null)
        {
            using var locked = new FileStream(Backup, FileMode.Open, FileAccess.Read, FileShare.None);
            return replace == null ? new SettingsService(Path) : new SettingsService(Path, replace);
        }

        public SettingsService LoadWhileLocked(Action<string, string, string>? replace = null)
        {
            using var locked = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.None);
            return replace == null ? new SettingsService(Path) : new SettingsService(Path, replace);
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}

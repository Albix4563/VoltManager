using System.IO;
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

    private sealed class FakeProfile : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("VoltManager-unread-test-").FullName;

        public string Path => System.IO.Path.Combine(_root, "settings.json");
        public string Backup => Path + ".bak";
        public string ArchiveDirectory => System.IO.Path.Combine(_root, SettingsStore.ImportBackupFolder);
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

        public SettingsService LoadWhileLocked(Action<string, string, string>? replace = null)
        {
            using var locked = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.None);
            return replace == null ? new SettingsService(Path) : new SettingsService(Path, replace);
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}

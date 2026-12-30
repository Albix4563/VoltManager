using System.IO;
using VoltManager.Setup.Engine;

namespace VoltManager.Setup.Tests;

public sealed class ImportBackupRetentionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preimport_copy_follows_the_existing_keep_data_or_purge_choice(bool purge)
    {
        string root = Path.Combine(Path.GetTempPath(), "VoltManagerImportRetentionTests", Guid.NewGuid().ToString("N"));
        string backupDirectory = Path.Combine(root, "settings-import-backups");
        string snapshot = Path.Combine(backupDirectory, "settings-before-import.json");
        Directory.CreateDirectory(backupDirectory);
        File.WriteAllText(snapshot, """{"language":"it","closeToTray":false}""");
        try
        {
            var result = new UninstallResult();
            var keep = purge ? Array.Empty<string>() : HardenedInstallEngine.KeptUserDataEntries;
            var kept = UninstallAppData.DeleteEntries(root, keep, result,
                _ => throw new InvalidOperationException("The test must not schedule system changes."));

            Assert.Empty(result.Failures);
            if (purge)
            {
                Assert.Empty(kept);
                Assert.False(Directory.Exists(root));
            }
            else
            {
                Assert.Contains("settings-import-backups", kept);
                Assert.Equal("""{"language":"it","closeToTray":false}""", File.ReadAllText(snapshot));
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}

using System.IO;
using System.Reflection;
using VoltManager.Host;

namespace VoltManager.Tests;

[Collection("RuntimeServiceValidationEnvironment")]
public sealed class TestLoggingIsolationTests
{
    [Fact]
    public async Task Parallel_logs_use_the_suite_temp_directory_even_when_the_validation_root_changes()
    {
        string suiteLog = Path.Combine(TestLogging.DirectoryPath, "voltmanager.log");
        Assert.Equal(suiteLog, Logger.LogFilePath);
        string? previousRoot = Environment.GetEnvironmentVariable(ValidationEnvironment.RootVariable);
        string unusedRoot = Directory.CreateTempSubdirectory("vm-other-validation-").FullName;
        try
        {
            Environment.SetEnvironmentVariable(ValidationEnvironment.RootVariable, unusedRoot);
            string marker = $"synthetic-logger-probe-{Guid.NewGuid():N}";
            await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(() =>
            {
                Logger.Init();
                Logger.Info($"{marker}-{i:D2}");
            })));
            Logger.Flush();

            Assert.Equal(suiteLog, Logger.LogFilePath);
            Assert.Empty(Directory.EnumerateFileSystemEntries(unusedRoot));
            string content = File.ReadAllText(suiteLog);
            for (int i = 0; i < 12; i++)
                Assert.Contains($"{marker}-{i:D2}", content, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ValidationEnvironment.RootVariable, previousRoot);
            Directory.Delete(unusedRoot, recursive: true);
        }
    }

    [Fact]
    public void Leaving_a_file_specific_logger_fixture_restores_the_suite_sink()
    {
        string suiteLog = Path.Combine(TestLogging.DirectoryPath, "voltmanager.log");
        string queued = $"synthetic-before-fixture-{Guid.NewGuid():N}";
        object fileLock = typeof(Logger).GetField("FileLock", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        lock (fileLock) // Don't let the timer flush the marker in place of the fixture.
        {
            Logger.Info(queued);
            using var fixture = new LoggerTests();
            Assert.NotEqual(suiteLog, Logger.LogFilePath);
        }

        Assert.Equal(suiteLog, Logger.LogFilePath);
        Assert.Contains(queued, File.ReadAllText(suiteLog), StringComparison.Ordinal);
        string marker = $"synthetic-after-fixture-{Guid.NewGuid():N}";
        Logger.Error(marker);
        Assert.Contains(marker, File.ReadAllText(suiteLog), StringComparison.Ordinal);
    }

    [Fact]
    public void An_initialized_logger_cannot_be_redirected_away_from_the_suite_temp_directory()
    {
        string dir = Directory.CreateTempSubdirectory("vm-rejected-log-pin-").FullName;
        try
        {
            Assert.Throws<InvalidOperationException>(() => Logger.ConfigureTestLogDirectory(dir));
            Assert.Equal(Path.Combine(TestLogging.DirectoryPath, "voltmanager.log"), Logger.LogFilePath);
            Assert.Empty(Directory.EnumerateFileSystemEntries(dir));
        }
        finally
        {
            Directory.Delete(dir);
        }
    }
}

using System.IO;
using System.Runtime.CompilerServices;
using VoltManager.Host;

namespace VoltManager.Tests;

internal static class TestLogging
{
    internal static string DirectoryPath { get; private set; } = null!;

#pragma warning disable CA2255 // This test assembly must pin logging before discovery or any test can log.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize()
    {
        DirectoryPath = Directory.CreateTempSubdirectory("vm-test-logs-").FullName;
        Logger.ConfigureTestLogDirectory(DirectoryPath);
        Logger.Init();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            Logger.Flush();
            try { Directory.Delete(DirectoryPath, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}

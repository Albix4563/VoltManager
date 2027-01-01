using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace VoltManager.Host;

/// <summary>
/// Windows object names that VoltManager's processes use to find each other.
/// Different versions can run side by side during an update: never rename them.
/// </summary>
internal static class NamedObjects
{
    internal const string SupervisorMutex = "VoltManager_Supervisor_Mutex";
    internal const string SupervisorWakeEvent = "VoltManager_Supervisor_Wake_Event";

    /// <summary>Isolates the name when the Windows harness sets a validation root.</summary>
    internal static string ForValidationRoot(string productionName)
    {
        string? root = Environment.GetEnvironmentVariable("VOLTMANAGER_VALIDATION_ROOT");
        if (string.IsNullOrWhiteSpace(root)) return productionName;
        byte[] path = Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant());
#if NETFRAMEWORK
        byte[] digest;
        using (SHA256 sha = SHA256.Create())
            digest = sha.ComputeHash(path);
#else
        byte[] digest = SHA256.HashData(path);
#endif
        return productionName + "_Validation_" + BitConverter.ToString(digest, 0, 6).Replace("-", string.Empty);
    }
}

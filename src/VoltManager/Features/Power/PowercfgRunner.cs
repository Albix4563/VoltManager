using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using VoltManager.Host;
using VoltManager.Interop;

namespace VoltManager.Features.Power;

internal static partial class PowercfgRunner
{
    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr memory);

    internal static Guid? ReadActiveScheme()
    {
        IntPtr pointer = IntPtr.Zero;
        uint error = PowerGetActiveScheme(IntPtr.Zero, out pointer);
        try
        {
            if (error != 0)
                throw new Win32Exception(unchecked((int)error));
            return Marshal.PtrToStructure<Guid>(pointer);
        }
        finally
        {
            if (pointer != IntPtr.Zero) LocalFree(pointer);
        }
    }

    internal static string Run(string args)
        => RunPowercfgCore(args, validateFailure: IsValidatedListPowercfg(args));

    internal static string RunValidatedRead(string args)
        => RunPowercfgCore(args, validateFailure: true);

    private static string RunPowercfgCore(string args, bool validateFailure)
        => RunPowercfgCore(args, validateFailure, null);

    internal static string RunPowercfgCore(
        string args,
        bool validateFailure,
        IExternalProcessFactory? processFactory)
    {
        if (ValidationEnvironment.SuppressPowerChanges && IsMutatingPowercfg(args))
        {
            Logger.Info("Validation run suppressed powercfg mutation: " + args);
            return "";
        }
        // Percorso assoluto in System32 per evitare risoluzioni tramite PATH (S4036).
        string powercfgPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "powercfg.exe");
        var psi = new ProcessStartInfo
        {
            FileName = powercfgPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        ExternalProcessResult result = ExternalProcessRunner.Run(psi, TimeSpan.FromSeconds(10), processFactory);
        if (!result.Started)
        {
            if (result.Error != null) Logger.Error($"powercfg {args} failed", result.Error);
            else Logger.Warn($"powercfg {args}: process did not start");
            if (validateFailure)
                throw new InvalidOperationException("Unable to read Windows power plans.", result.Error);
            return "";
        }
        if (result.TimedOut)
        {
            Logger.Warn($"powercfg {args}: timed out after 10s, killed");
            if (validateFailure)
                throw new InvalidOperationException("Windows power plan query timed out.");
            return "";
        }
        if (result.Error != null)
        {
            Logger.Error($"powercfg {args} failed", result.Error);
            if (validateFailure)
                throw new InvalidOperationException("Unable to read Windows power plans.", result.Error);
            return "";
        }
        if (result.ExitCode != 0)
        {
            if (result.StandardError.Trim().Length > 0)
                Logger.Warn($"powercfg {args}: exit {result.ExitCode}: {result.StandardError.Trim()}");
            else
                Logger.Warn($"powercfg {args}: exit {result.ExitCode}");
            if (validateFailure)
                throw new InvalidOperationException($"Windows power plan query failed with exit code {result.ExitCode}.");
        }
        return result.StandardOutput;
    }

    private static bool IsValidatedListPowercfg(string args)
    {
        string normalized = (args ?? "").TrimStart();
        return normalized.StartsWith("/list", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("-list", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsMutatingPowercfg(string args)
    {
        string normalized = (args ?? "").TrimStart();
        return normalized.StartsWith("/setactive", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("-setactive", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("/change", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("-change", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("/setacvalueindex", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("-setacvalueindex", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("/setdcvalueindex", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("-setdcvalueindex", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("/duplicatescheme", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("-duplicatescheme", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("/delete", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("-delete", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("/changename", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("-changename", StringComparison.OrdinalIgnoreCase);
    }
}

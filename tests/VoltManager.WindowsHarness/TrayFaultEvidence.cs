using System.Diagnostics;

namespace VoltManager.WindowsHarness;

// Only metadata from the first UI fault in the disposable harness, never exception text, arguments or PDB paths.
internal sealed record TrayFaultEvidence(string Type, string HResult, string[] Frames)
{
    internal static TrayFaultEvidence From(Exception error)
    {
        static string TypeName(System.Type type) =>
            (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName ?? type.Name;
        static string Bound(string name) => name.Length <= 192 ? name : name[..192];

        var frames = new StackTrace(error, false).GetFrames()
            .Select(frame => frame.GetMethod())
            .Where(method => method?.DeclaringType is not null)
            .Take(12)
            .Select(method => Bound(TypeName(method!.DeclaringType!) + "." + method.Name))
            .ToArray();
        return new(Bound(TypeName(error.GetType())), $"0x{error.HResult:X8}", frames);
    }
}

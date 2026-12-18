using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VoltManager.WindowsHarness;

internal readonly record struct ProcessReading(long? Birth, long? CpuTicks, long? PrivateBytes, long? WorkingSet);

internal static partial class BenchmarkEvidence
{
    internal static bool HasTargets(Dictionary<int, ProcessReading> snapshot,
        (int Pid,long Birth) root, (int Pid,long Birth) app)
        => snapshot.TryGetValue(root.Pid, out var r) && root.Birth > 0 && r.Birth == root.Birth &&
           snapshot.TryGetValue(app.Pid, out var a) && app.Birth > 0 && a.Birth == app.Birth;

    internal static bool ReusedPid(Dictionary<int, ProcessReading> before, Dictionary<int, ProcessReading> after) =>
        after.Any(entry => before.TryGetValue(entry.Key, out var old) && old.Birth != entry.Value.Birth);

    internal static double? CpuPercent(Dictionary<int, ProcessReading> previous,
        Dictionary<int, ProcessReading> current, TimeSpan elapsed, int processors)
    {
        if (current.Count == 0 || current.Count != previous.Count || elapsed.Ticks <= 0 || processors <= 0) return null;
        double ticks = 0;
        foreach (var (pid, next) in current)
        {
            if (!previous.TryGetValue(pid, out var old) || next.Birth is not > 0 || next.Birth != old.Birth ||
                old.CpuTicks is not long from || next.CpuTicks is not long to || from < 0 || to < from) return null;
            ticks += to - from;
        }
        return ticks / elapsed.Ticks / processors * 100;
    }

    internal static long? Sum(Dictionary<int, ProcessReading> group, Func<ProcessReading,long?> field)
    {
        if (group.Count == 0) return null;
        long total = 0;
        foreach (var p in group.Values)
        {
            if (p.Birth is not > 0 || field(p) is not long value || value < 0) return null;
            total = checked(total + value);
        }
        return total;
    }

    internal static long? ReadPrivateBytesAndDispose(IReadOnlyList<Process> processes)
    {
        bool complete = processes.Count > 0;
        long total = 0;
        foreach (Process process in processes)
        {
            using (process)
            {
                try
                {
                    process.Refresh();
                    total += process.PrivateMemorySize64;
                    if (process.HasExited) complete = false;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { complete = false; }
            }
        }
        return complete ? total : null;
    }

    // ID Process and bytes must be read from the SAME category snapshot. Windows
    // can renumber name#N instances when a same-named process exits.
    internal static long? PrivateWorkingSet(Dictionary<int, ProcessReading> group,
        IEnumerable<(string Name,int Pid)> instances, Func<string,long?> bytes, Func<int,long?> liveBirth)
    {
        if (group.Count == 0) return null;
        var seen = new HashSet<int>();
        long total = 0;
        foreach (var (name,pid) in instances)
        {
            if (!group.TryGetValue(pid, out var expected)) continue;
            if (expected.Birth is not > 0 || !seen.Add(pid) || bytes(name) is not long value ||
                value < 0 || liveBirth(pid) != expected.Birth) return null;
            total = checked(total + value);
        }
        return seen.Count == group.Count ? total : null;
    }

    internal static string DecodeRenderer(string json)
    {
        try { return JsonSerializer.Deserialize<string>(json)?.Trim() ?? "unavailable"; }
        catch (JsonException) { return "unavailable"; }
    }

    // Deliberately conservative. Unknown vendors or masked API names are not
    // proof that WebView ran on physical hardware. ETW corroborates the actual app.
    internal static bool IsHardware(string? renderer) =>
        !string.IsNullOrWhiteSpace(renderer) && !SoftwareOrMasked().IsMatch(renderer) && NamedAdapter().IsMatch(renderer);

    [GeneratedRegex(@"swiftshader|llvmpipe|lavapipe|softpipe|software|basic (render|display)|\bwarp\b|\bnull\b|undefined|unavailable|unknown|generic|webkit webgl|virtual|vmware|parallels|virgl|remote display|hyper-v", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SoftwareOrMasked();

    [GeneratedRegex(@"\b(?:radeon(?:\(tm\))?\s+(?:rx\b|pro\b|vega\b|graphics\b|r[579]\b|hd\s+\d|\d)|geforce\s+\w|quadro\s+\w|nvidia\s+(?:rtx|tesla)\s+\w|intel(?:\(r\))?\s+(?:(?:uhd|hd)\s+graphics|iris\b|arc\b)|adreno(?:\(tm\))?\s+\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedAdapter();
}

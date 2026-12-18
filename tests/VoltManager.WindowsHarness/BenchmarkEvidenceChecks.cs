namespace VoltManager.WindowsHarness;

// Deterministic fixtures; no Windows counters or WebView are substituted for native measurements.
internal static class BenchmarkEvidenceChecks
{
    internal static bool CpuIntervals()
    {
        const long second = TimeSpan.TicksPerSecond;
        var before = new Dictionary<int, ProcessReading> {
            [7] = new(101, second, 2, 4), [8] = new(102, 3 * second, 3, 5) };
        Dictionary<int, ProcessReading> With(int pid, ProcessReading item) => new(before) { [pid] = item };
        double? Read(Dictionary<int, ProcessReading> after) => BenchmarkEvidence.CpuPercent(before, after, TimeSpan.FromSeconds(2), 4);
        return Read(before) == 0 && Read(With(8, before[8] with { CpuTicks = 4 * second })) == 12.5 &&
            !BenchmarkEvidence.ReusedPid(before,before) && BenchmarkEvidence.ReusedPid(before,With(8, before[8] with { Birth=202 })) &&
            Read(new() { [7] = before[7] }) is null && Read(With(9, new(110, 50 * second, 8, 9))) is null &&
            Read(With(8, before[8] with { Birth = 202, CpuTicks = 9 * second })) is null &&
            Read(With(8, before[8] with { CpuTicks = null })) is null &&
            Read(With(8, before[8] with { CpuTicks = second })) is null &&
            BenchmarkEvidence.CpuPercent([], [], TimeSpan.FromSeconds(1), 2) is null;
    }

    internal static bool MemoryAndTargets()
    {
        var group = new Dictionary<int, ProcessReading> { [7]=new(101,0,0,8), [8]=new(102,0,0,null) };
        return BenchmarkEvidence.HasTargets(group, (7,101), (8,102)) &&
            !BenchmarkEvidence.HasTargets(group, (7,101), (8,999)) &&
            !BenchmarkEvidence.HasTargets(group, (7,101), (99,102)) &&
            !BenchmarkEvidence.HasTargets([], (7,101), (8,102)) &&
            BenchmarkEvidence.Sum(group, x=>x.PrivateBytes) == 0 &&
            BenchmarkEvidence.Sum(group, x=>x.WorkingSet) is null &&
            BenchmarkEvidence.Sum([], x=>x.PrivateBytes) is null &&
            BenchmarkEvidence.ReadPrivateBytesAndDispose([]) is null &&
            BenchmarkEvidence.ReadPrivateBytesAndDispose([new System.Diagnostics.Process()]) is null;
    }

    internal static bool PrivateWorkingSetOwners()
    {
        var group = new Dictionary<int, ProcessReading> { [7]=new(101,0,0,8), [8]=new(102,0,0,5) };
        // chrome#1 now belongs to PID 99; the matching PID and byte instance must come from the same snapshot.
        (string Name,int Pid)[] ids=[("volt",7),("chrome",8),("chrome#1",99)];
        var bytes = new Dictionary<string,long?> { ["volt"]=2,["chrome"]=3,["chrome#1"]=900 };
        long? Read((string,int)[] owners, long? birth=102) =>
            BenchmarkEvidence.PrivateWorkingSet(group, owners, name=>bytes.GetValueOrDefault(name), pid=>pid==7 ? 101 : birth);
        if (Read(ids)!=5 || Read([("volt",7),("chrome#1",99)]) is not null ||
            Read([..ids, ("chrome#1",8)]) is not null || Read(ids,202) is not null) return false;
        bytes["chrome"]=null;
        if (Read(ids) is not null) return false;
        bytes["chrome"]=bytes["volt"]=0;
        return Read(ids)==0;
    }

    internal static bool RendererIdentification()
    {
        string[] ambiguous = ["null","undefined","WebGL","WebKit WebGL","ANGLE","WebGL 2.0 (OpenGL ES 3.0 Chromium)",
            "ANGLE (NVIDIA, Generic Renderer, D3D11)","ANGLE (Microsoft, Microsoft Basic Render Driver)",
            "ANGLE (AMD, Radeon RX, software fallback)", "SwiftShader", "llvmpipe", "unavailable"];
        string[] adapters = ["ANGLE (AMD, Radeon RX, D3D11)", "ANGLE (NVIDIA, NVIDIA GeForce RTX 4070, D3D11)",
            "ANGLE (Intel, Intel(R) UHD Graphics 770, D3D11)", "Qualcomm Adreno 740"];
        return !BenchmarkEvidence.IsHardware(null) && !ambiguous.Any(BenchmarkEvidence.IsHardware) &&
            adapters.All(BenchmarkEvidence.IsHardware) &&
            new[] { "null", "undefined", "{}", "42", "\" \"" }.All(raw=>!BenchmarkEvidence.IsHardware(BenchmarkEvidence.DecodeRenderer(raw))) &&
            BenchmarkEvidence.IsHardware(BenchmarkEvidence.DecodeRenderer("\"NVIDIA GeForce RTX 4070\""));
    }
}

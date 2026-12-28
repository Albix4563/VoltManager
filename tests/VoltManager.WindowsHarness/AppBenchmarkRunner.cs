using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using VoltManager.Models;
using VoltManager.Features.Monitoring;
using VoltManager.Features.SystemTools;
using VoltManager.Host;

namespace VoltManager.WindowsHarness;

internal static partial class AppBenchmarkRunner
{
    private const uint Th32csSnapProcess = 0x00000002;
    private const int SwRestore = 9;
    private const uint WmClose = 0x0010;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static int Run(HarnessOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.AppPath) || !File.Exists(options.AppPath))
            throw new FileNotFoundException("--app must point to VoltManager.exe", options.AppPath);

        string appPath = Path.GetFullPath(options.AppPath);
        string appDir = Path.GetDirectoryName(appPath)!;
        string validationRoot = Path.Combine(options.OutputDirectory, "isolated-appdata");
        Directory.CreateDirectory(validationRoot);

        Environment.SetEnvironmentVariable(ValidationEnvironment.RootVariable, validationRoot);
        Environment.SetEnvironmentVariable(ValidationEnvironment.SuppressPowerVariable, "1");
        Environment.SetEnvironmentVariable(ValidationEnvironment.RendererVariable, options.Renderer);
        ValidationMetrics.Reset();

        string harnessExe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Harness executable path unavailable.");
        string supervisorPath = ResolveSupervisorPath(appDir, options, harnessExe);
        bool usingSupervisor = !string.Equals(supervisorPath, harnessExe, StringComparison.OrdinalIgnoreCase);
        WriteBenchmarkSettings(validationRoot, options, harnessExe);
        string appLogPath = Path.Combine(validationRoot, "VoltManager", "logs", "voltmanager.log");
        int initialLogOffset = ReadTextLength(appLogPath);

        string proxyState = Path.Combine(options.OutputDirectory, "app-proxy.json");
        try { File.Delete(proxyState); } catch { }

        Process? synthetic = null;
        Process? focusHelper = null;
        Process root = StartVoltManager(
            appPath,
            appDir,
            validationRoot,
            options,
            harnessExe,
            supervisorPath,
            usingSupervisor);
        try
        {
            using Process app = WaitForAppProcess(proxyState, root, TimeSpan.FromSeconds(20));
            bool navigation = options.Scenario == "dashboard-navigation";
            bool warmTray = options.Scenario == "tray-warm-memory";
            string[]? warmValues = null;
            int navigationCount = 0;
            IntPtr hwnd = warmTray || options.Scenario.StartsWith("dashboard", StringComparison.OrdinalIgnoreCase)
                || options.Scenario.Equals("restore", StringComparison.OrdinalIgnoreCase)
                ? WaitForMainWindow(app, TimeSpan.FromSeconds(20))
                : IntPtr.Zero;

            if (warmTray || navigation)
            {
                Activate(hwnd);
                DashboardReplay.OpenMemory(hwnd);
                warmValues = DashboardReplay.ReadMemory(hwnd);
                if (warmTray && (!PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero)
                    || !SpinWait.SpinUntil(() => !IsWindowVisible(hwnd), TimeSpan.FromSeconds(10))))
                    throw new TimeoutException("Loaded dashboard did not hide; no warm-tray sample taken.");
            }
            else if (options.Scenario.Equals("dashboard-active", StringComparison.OrdinalIgnoreCase))
                Activate(hwnd);
            else if (options.Scenario.Equals("dashboard-inactive", StringComparison.OrdinalIgnoreCase))
            {
                focusHelper = StartFocusHelper();
                Activate(WaitForMainWindow(focusHelper, TimeSpan.FromSeconds(10)));
            }
            else if (options.Scenario.Equals("protected-cpu", StringComparison.OrdinalIgnoreCase))
            {
                string loadOutput = Path.Combine(options.OutputDirectory, "synthetic-load");
                Directory.CreateDirectory(loadOutput);
                synthetic = StartSyntheticLoad(harnessExe, loadOutput,
                    options.SettleDuration + options.MeasureDuration + TimeSpan.FromSeconds(15));
            }
            else if (options.Scenario.Equals("restore", StringComparison.OrdinalIgnoreCase))
            {
                if (!WaitForTextAfterOffset(appLogPath, initialLogOffset,
                        "NavigationCompleted in ", TimeSpan.FromSeconds(20)))
                    throw new TimeoutException("Dashboard did not finish its initial navigation before the restore benchmark.");
                PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(1000);
            }

            Thread.Sleep(options.SettleDuration);
            if ((navigation || options.Scenario == "dashboard-active") && GetForegroundWindow() != hwnd)
                throw new InvalidOperationException("Dashboard is not foreground; would measure the wrong scenario.");

            double? restoreMs = null;
            double? visibleMarkerMs = null;
            if (options.Scenario.Equals("restore", StringComparison.OrdinalIgnoreCase))
            {
                int logOffset = ReadTextLength(appLogPath);
                var sw = Stopwatch.StartNew();
                SignalShowWindow();
                IntPtr restored = WaitForMainWindow(app, TimeSpan.FromSeconds(10));
                WaitForResponsive(restored, TimeSpan.FromSeconds(10));
                restoreMs = sw.Elapsed.TotalMilliseconds;
                if (WaitForTextAfterOffset(appLogPath, logOffset,
                        "Validation marker: dashboard restored and visible.",
                        TimeSpan.FromSeconds(3)))
                    visibleMarkerMs = sw.Elapsed.TotalMilliseconds;
                else
                    throw new TimeoutException("Dashboard did not become visible after tray restore.");
                sw.Stop();
            }

            Action? checkSample = options.Scenario switch
            {
                "dashboard-active" or "dashboard-navigation" => () =>
                {
                    if (GetForegroundWindow() != hwnd) throw new InvalidOperationException("Dashboard lost foreground during measurement.");
                    if (!navigation) return;
                    DashboardReplay.SelectTab(hwnd, navigationCount % 2 == 0 ? "hardware" : "processes");
                    navigationCount++;
                },
                "tray-warm-memory" => () =>
                {
                    if (IsWindowVisible(hwnd)) throw new InvalidOperationException("Warm dashboard became visible during measurement.");
                },
                _ => null
            };
            BenchmarkRun run = Measure(root, app, options.MeasureDuration, out Dictionary<string, long> providerActivity, checkSample);
            if (warmTray)
            {
                if (IsWindowVisible(hwnd)) throw new InvalidOperationException("Dashboard became visible during warm-tray measurement.");
                // Reopen only after the last resource sample; retain visible values without claiming freshness from unchanged data.
                SignalShowWindow();
                IntPtr restored = WaitForMainWindow(app, TimeSpan.FromSeconds(10));
                WaitForResponsive(restored, TimeSpan.FromSeconds(10));
                run.MemoryValuesAfterRestore = DashboardReplay.ReadMemory(restored);
            }
            run.RootProcessId = root.Id;
            run.AppProcessId = app.Id;
            run.MemoryValuesBeforeMeasurement = warmValues;
            run.ReplayedTabChanges = navigationCount;
            run.Label = options.Label;
            run.Scenario = options.Scenario;
            run.Iteration = options.Iteration;
            run.Renderer = options.Renderer;
            run.SettledSeconds = options.SettleDuration.TotalSeconds;
            run.AppPath = appPath;
            run.SupervisorPath = usingSupervisor ? supervisorPath : "";
            run.SupervisorCommit = usingSupervisor
                ? FileVersionInfo.GetVersionInfo(supervisorPath).ProductVersion ?? "unknown"
                : "harness-fallback";
            run.Machine = Environment.MachineName;
            run.Os = Environment.OSVersion.VersionString;
            run.Runtime = Environment.Version.ToString();
            run.WebViewRuntime = TryReadWebViewRuntimeVersion();
            run.RestoreLatencyMs = restoreMs;
            run.RestoreVisibleMarkerLatencyMs = visibleMarkerMs;
            run.Commit = FileVersionInfo.GetVersionInfo(appPath).ProductVersion ?? "unknown";
            run.ProtectedWorkloadObserved = options.Scenario.Equals("protected-cpu", StringComparison.OrdinalIgnoreCase)
                ? WaitForProtectedWorkload(validationRoot, TimeSpan.FromSeconds(1))
                : null;
            run.SyntheticOperationsPerSecond = ReadSyntheticThroughput(options.OutputDirectory);
            run.ProviderActivity = providerActivity;

            string jsonPath = Path.Combine(options.OutputDirectory, "benchmark-run.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(run, JsonOptions));
            File.WriteAllText(Path.Combine(options.OutputDirectory, "benchmark-run.csv"), ToCsv(run));
            return 0;
        }
        finally
        {
            TrySignalShutdown();
            if (!root.WaitForExit(8000)) TryKill(root);
            if (synthetic != null) TryKill(synthetic);
            if (focusHelper != null) TryKill(focusHelper);
            root.Dispose();
            synthetic?.Dispose();
            focusHelper?.Dispose();
        }
    }

    internal static void WriteBenchmarkSettings(string validationRoot, HarnessOptions options, string harnessExe)
    {
        var settings = new AppSettings
        {
            Language = options.Scenario is "dashboard-navigation" or "tray-warm-memory" ? "en" : "",
            MasterAutomationEnabled = false,
            CloseToTray = true,
            WelcomeCompleted = true,
            TourCompleted = true,
            AutostartTaskSchemaVersion = StartupService.CurrentTaskSchemaVersion,
        };
        settings.AutoUpdates.Enabled = false;
        settings.AppPowerProfiles.Enabled = false;
        settings.PowerSourcePlan.Enabled = false;
        settings.HeavyAppDetection.Enabled = false;
        settings.HeavyAppDetection.PriorityApplicationPaths = options.Scenario.Equals("protected-cpu", StringComparison.OrdinalIgnoreCase)
            ? new List<string> { Path.GetFullPath(harnessExe) }
            : new List<string>();
        settings.Widgets.Enabled = options.Scenario.Equals("tray-widget", StringComparison.OrdinalIgnoreCase);
        foreach (WidgetItem item in settings.Widgets.Items)
            item.Enabled = settings.Widgets.Enabled && item.Type == "usage";

        string directory = Path.Combine(validationRoot, "VoltManager");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "settings.json"), JsonSerializer.Serialize(settings, JsonOptions));
    }

    internal static Process StartVoltManager(
        string appPath,
        string appDir,
        string root,
        HarnessOptions options,
        string harnessExe,
        string supervisorPath,
        bool usingSupervisor)
    {
        string appDll = Path.ChangeExtension(appPath, ".dll");
        if (!File.Exists(appDll))
            throw new FileNotFoundException("VoltManager.dll was not found next to the benchmark apphost.", appDll);

        var psi = new ProcessStartInfo
        {
            FileName = supervisorPath,
            WorkingDirectory = appDir,
            UseShellExecute = false,
        };
        if (usingSupervisor)
        {
            psi.ArgumentList.Add("--reset-state");
            psi.ArgumentList.Add("--child");
            psi.ArgumentList.Add(harnessExe);
            psi.ArgumentList.Add("--");
        }
        psi.ArgumentList.Add("--mode");
        psi.ArgumentList.Add("app-proxy");
        psi.ArgumentList.Add("--app");
        psi.ArgumentList.Add(appDll);
        psi.ArgumentList.Add("--output");
        psi.ArgumentList.Add(options.OutputDirectory);
        psi.ArgumentList.Add("--scenario");
        psi.ArgumentList.Add(options.Scenario);
        psi.Environment[ValidationEnvironment.RootVariable] = root;
        psi.Environment[ValidationEnvironment.SuppressPowerVariable] = "1";
        psi.Environment[ValidationEnvironment.RendererVariable] = options.Renderer;
        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch VoltManager benchmark process.");
    }

    internal static string ResolveSupervisorPath(string appDir, HarnessOptions options, string harnessExe)
    {
        string requested = !string.IsNullOrWhiteSpace(options.SupervisorPath)
            ? Path.GetFullPath(options.SupervisorPath)
            : Path.Combine(appDir, "VoltManager.Supervisor.exe");
        return File.Exists(requested) ? requested : harnessExe;
    }

    internal static Process WaitForAppProcess(string proxyState, Process root, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (root.HasExited)
                throw new InvalidOperationException($"Benchmark root exited before VoltManager started (exit {root.ExitCode}).");
            try
            {
                if (File.Exists(proxyState))
                {
                    using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(proxyState));
                    int pid = doc.RootElement.GetProperty("pid").GetInt32();
                    Process process = Process.GetProcessById(pid);
                    if (!process.HasExited) return process;
                    process.Dispose();
                }
            }
            catch (IOException) { }
            catch (JsonException) { }
            catch (ArgumentException) { }
            Thread.Sleep(100);
        }
        throw new TimeoutException("VoltManager proxy did not publish a live app process.");
    }

    internal static IntPtr WaitForMainWindow(Process process, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                process.Refresh();
                if (process.MainWindowHandle != IntPtr.Zero) return process.MainWindowHandle;
            }
            catch { }
            Thread.Sleep(100);
        }
        throw new TimeoutException("Expected benchmark window did not become available.");
    }

    internal static void WaitForResponsive(IntPtr hwnd, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (IsWindowVisible(hwnd) && !IsHungAppWindow(hwnd)) return;
            Thread.Sleep(50);
        }
        throw new TimeoutException("Restored VoltManager window did not become responsive.");
    }

    private static void Activate(IntPtr hwnd)
    {
        ShowWindow(hwnd, SwRestore);
        _ = SetForegroundWindow(hwnd);
        Thread.Sleep(300);
    }

    private static Process StartFocusHelper()
        => StartFocusHelper(Process.Start);

    internal static Process StartFocusHelper(Func<ProcessStartInfo, Process?> startProcess)
    {
        // Percorso assoluto in System32 per evitare risoluzioni tramite PATH (S4036).
        string notepadPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "notepad.exe");
        Process process = startProcess(new ProcessStartInfo(notepadPath) { UseShellExecute = true })
            ?? throw new InvalidOperationException("Could not start focus helper.");
        process.WaitForInputIdle(5000);
        return process;
    }

    private static Process StartSyntheticLoad(string harnessExe, string output, TimeSpan duration)
    {
        var psi = new ProcessStartInfo(harnessExe)
        {
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("--mode");
        psi.ArgumentList.Add("synthetic-cpu");
        psi.ArgumentList.Add("--output");
        psi.ArgumentList.Add(output);
        psi.ArgumentList.Add("--duration-seconds");
        psi.ArgumentList.Add(duration.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Process.Start(psi) ?? throw new InvalidOperationException("Could not start synthetic CPU load.");
    }

    private static BenchmarkRun Measure(Process root, Process app, TimeSpan duration, out Dictionary<string, long> providerActivity, Action? checkSample = null)
    {
        var cpuSamples = new List<double>();
        var gpuSamples = new List<double>();
        var groupVramSamples = new List<long>();
        var privateSamples = new List<long>();
        var workingSamples = new List<long>();
        var privateWorkingSamples = new List<long>();
        int maxChildren = 0;
        int attempts = 0, liveTargetSamples = 0;
        var rootIdentity = (root.Id, root.StartTime.ToUniversalTime().Ticks);
        var appIdentity = (app.Id, app.StartTime.ToUniversalTime().Ticks);
        using var groupGpu = TargetGpuCounters.ThreeD();
        using var groupVram = TargetGpuCounters.DedicatedBytes();
        using var vram = new VramCounterProvider();
        HashSet<int> warmPids = DescendantsAndSelf(root.Id);
        groupGpu.Warm(warmPids);
        groupVram.Warm(warmPids);
        _ = vram.Read(force: true);
        IReadOnlyDictionary<string, long> providersBefore = ValidationMetrics.Snapshot();
        var previous = CaptureTree(rootIdentity, appIdentity);
        long previousAt = Stopwatch.GetTimestamp();
        var samplePids = new HashSet<int>();
        var started = DateTime.UtcNow;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < duration)
        {
            Thread.Sleep(1000);
            checkSample?.Invoke();
            if (root.HasExited || app.HasExited)
                throw new InvalidOperationException("The original benchmark root or application exited during measurement.");
            var current = CaptureTree(rootIdentity, appIdentity);
            long now = Stopwatch.GetTimestamp();
            attempts++;
            if (current.Count != 0) liveTargetSamples++;
            if (BenchmarkEvidence.CpuPercent(previous, current, Stopwatch.GetElapsedTime(previousAt, now),
                    Environment.ProcessorCount) is double cpu) cpuSamples.Add(cpu);
            bool reusedPid = BenchmarkEvidence.ReusedPid(previous, current);
            previous = current;
            previousAt = now;
            if (BenchmarkEvidence.Sum(current, p => p.PrivateBytes) is long committed) privateSamples.Add(committed);
            if (BenchmarkEvidence.Sum(current, p => p.WorkingSet) is long resident) workingSamples.Add(resident);
            var pids = current.Where(p => p.Value.Birth is > 0).Select(p => p.Key).ToHashSet();
            maxChildren = Math.Max(maxChildren, pids.Count);
            samplePids.UnionWith(pids);
            if (pids.Count != 0 && pids.Count == current.Count)
            {
                if (ReadPrivateWorkingSet(current) is long privateWorking) privateWorkingSamples.Add(privateWorking);
                if (reusedPid) { groupGpu.Invalidate(); groupVram.Invalidate(); }
                if (groupGpu.Read(pids) is double gpu) gpuSamples.Add(gpu);
                if (groupVram.Read(pids) is double bytes) groupVramSamples.Add((long)bytes);
            }
            else
            {
                // Invalidate rate-counter priming across an unidentified process window.
                groupGpu.Invalidate();
                groupVram.Invalidate();
            }
            _ = vram.Read();
        }
        sw.Stop();
        var ended = DateTime.UtcNow;
        VramMemorySnapshot finalVram = vram.Read(force: true);
        IReadOnlyDictionary<string, long> providersAfter = ValidationMetrics.Snapshot();
        providerActivity = providersAfter.ToDictionary(
            pair => pair.Key,
            pair => Math.Max(0, pair.Value - (providersBefore.TryGetValue(pair.Key, out long before) ? before : 0)),
            StringComparer.Ordinal);
        bool Full(int count) => attempts > 0 && count == attempts;
        return new BenchmarkRun
        {
            MeasurementStartedUtc = started, MeasurementEndedUtc = ended,
            SampledProcessIds = samplePids.Order().ToArray(),
            CpuAveragePercent = Full(cpuSamples.Count) ? cpuSamples.Average() : null,
            CpuP95Percent = Full(cpuSamples.Count) ? Percentile(cpuSamples, 0.95) : null,
            CpuSampleCount = cpuSamples.Count,
            GpuAveragePercent = Full(gpuSamples.Count) ? gpuSamples.Average() : null,
            GpuP95Percent = Full(gpuSamples.Count) ? Percentile(gpuSamples, 0.95) : null,
            GpuSampleCount = gpuSamples.Count,
            GpuMeasurementStatus = TargetGpuCounters.ObservedCoverage(gpuSamples.Count, attempts),
            VramPressurePercent = finalVram.Available ? finalVram.PressurePercent : null,
            VramMeasurementStatus = finalVram.Available ? "measured" : "not_verified",
            GroupVramBytesAverage = Full(groupVramSamples.Count) ? (long)groupVramSamples.Average() : null,
            GroupVramBytesMax = Full(groupVramSamples.Count) ? groupVramSamples.Max() : null,
            GroupVramSampleCount = groupVramSamples.Count,
            GroupVramMeasurementStatus = TargetGpuCounters.ObservedCoverage(groupVramSamples.Count, attempts),
            PrivateBytesAverage = Full(privateSamples.Count) ? (long)privateSamples.Average() : null,
            PrivateBytesMax = Full(privateSamples.Count) ? privateSamples.Max() : null,
            PrivateBytesSampleCount = privateSamples.Count,
            WorkingSetAverage = Full(workingSamples.Count) ? (long)workingSamples.Average() : null,
            WorkingSetSampleCount = workingSamples.Count,
            PrivateWorkingSetAverage = Full(privateWorkingSamples.Count) ? (long)privateWorkingSamples.Average() : null,
            PrivateWorkingSetSampleCount = privateWorkingSamples.Count,
            MaxProcessCount = maxChildren,
            LiveTargetSampleCount = liveTargetSamples,
            SampleCount = attempts,
            MeasuredSeconds = sw.Elapsed.TotalSeconds,
        };
    }

    internal static Dictionary<int, ProcessReading> CaptureTree((int Pid,long Birth) root, (int Pid,long Birth) app)
    {
        var group = new Dictionary<int, ProcessReading>();
        foreach (int pid in DescendantsAndSelf(root.Pid))
        {
            // Keep a slot for every expected member. Losing one field must not turn a partial sum into a full one.
            group[pid] = default;
            try
            {
                using var process = Process.GetProcessById(pid);
                var reading = new ProcessReading(TryLong(() => process.StartTime.ToUniversalTime().Ticks),
                    TryLong(() => process.TotalProcessorTime.Ticks), TryLong(() => process.PrivateMemorySize64),
                    TryLong(() => process.WorkingSet64));
                if (!process.HasExited) group[pid] = reading;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return BenchmarkEvidence.HasTargets(group, root, app) ? group : [];
    }

    private static long? TryLong(Func<long> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static long? ReadPrivateWorkingSet(Dictionary<int, ProcessReading> group)
    {
        try
        {
            var data = new PerformanceCounterCategory("Process").ReadCategory();
            var ids = data["ID Process"];
            var memory = data["Working Set - Private"];
            if (ids is null || memory is null) return null;
            var owners = ids.Values.Cast<InstanceData>().Select(x => (x.InstanceName, (int)x.RawValue));
            return BenchmarkEvidence.PrivateWorkingSet(group, owners, name => memory[name]?.RawValue, pid =>
            {
                using var process = Process.GetProcessById(pid);
                return process.HasExited ? null : process.StartTime.ToUniversalTime().Ticks;
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception) { return null; }
    }

    internal static HashSet<int> DescendantsAndSelf(int rootPid)
    {
        var result = new HashSet<int> { rootPid };
        var parentByPid = SnapshotParents();
        if (!parentByPid.ContainsKey(rootPid)) return [];
        bool changed;
        do
        {
            changed = false;
            foreach (var pair in parentByPid)
                if (result.Contains(pair.Value) && result.Add(pair.Key)) changed = true;
        } while (changed);
        return result;
    }

    private static Dictionary<int, int> SnapshotParents()
    {
        var result = new Dictionary<int, int>();
        IntPtr snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == new IntPtr(-1)) return result;
        try
        {
            var entry = new ProcessEntry32 { dwSize = (uint)System.Runtime.CompilerServices.Unsafe.SizeOf<ProcessEntry32>() };
            if (!Process32First(snapshot, ref entry)) return result;
            do { result[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID; }
            while (Process32Next(snapshot, ref entry));
            if (Marshal.GetLastPInvokeError() != 18) result.Clear(); // ERROR_NO_MORE_FILES is the normal end.
        }
        finally { CloseHandle(snapshot); }
        return result;
    }

    private static double Percentile(IReadOnlyList<double> values, double p)
    {
        double[] ordered = values.OrderBy(x => x).ToArray();
        return ordered[Math.Clamp((int)Math.Ceiling(ordered.Length * p) - 1, 0, ordered.Length - 1)];
    }

    private static bool? WaitForProtectedWorkload(string root, TimeSpan timeout)
    {
        string log = Path.Combine(root, "VoltManager", "logs", "voltmanager.log");
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                if (File.Exists(log) && File.ReadAllText(log).Contains("Resource profile: Workload", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
            Thread.Sleep(100);
        }
        return false;
    }

    private static double? ReadSyntheticThroughput(string output)
    {
        string path = Path.Combine(output, "synthetic-load", "synthetic-cpu.json");
        if (!File.Exists(path)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.GetProperty("operationsPerSecond").GetDouble();
        }
        catch { return null; }
    }

    private static int ReadTextLength(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Length : 0; }
        catch { return 0; }
    }

    private static bool WaitForTextAfterOffset(string path, int offset, string marker, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                if (File.Exists(path))
                {
                    string text = File.ReadAllText(path);
                    int start = offset <= text.Length ? Math.Max(0, offset) : 0;
                    if (text.AsSpan(start).Contains(marker, StringComparison.Ordinal)) return true;
                }
            }
            catch { }
            Thread.Sleep(50);
        }
        return false;
    }

    private static string ToCsv(BenchmarkRun run)
    {
        string Header = "label,scenario,iteration,renderer,commit,supervisor_path,supervisor_commit,machine,os,runtime,webview_runtime,cpu_avg_pct,cpu_p95_pct,gpu_avg_pct,gpu_p95_pct,gpu_status,vram_pct,vram_status,group_vram_bytes_avg,group_vram_bytes_max,group_vram_status,private_bytes_avg,private_bytes_max,working_set_avg,private_working_set_avg,max_process_count,sample_count,settled_seconds,measured_seconds,restore_latency_ms,fresh_data_latency_ms,synthetic_ops_per_sec,protected_workload_observed,provider_monitor_ticks,provider_process_snapshots,provider_gpu_samples,provider_vram_samples,provider_ui_metric_publications,gpu_3d_valid_samples,group_vram_valid_samples,replayed_tab_changes,restore_visibility_marker_ms,private_working_set_valid_samples,cpu_valid_samples,private_bytes_valid_samples,working_set_valid_samples,live_target_samples";
        string Row = string.Join(',', new[]
        {
            Csv(run.Label), Csv(run.Scenario), run.Iteration.ToString(), Csv(run.Renderer), Csv(run.Commit),
            Csv(run.SupervisorPath), Csv(run.SupervisorCommit),
            Csv(run.Machine), Csv(run.Os), Csv(run.Runtime), Csv(run.WebViewRuntime),
            run.CpuAveragePercent?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            run.CpuP95Percent?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            run.GpuAveragePercent?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            run.GpuP95Percent?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            run.GpuMeasurementStatus,
            run.VramPressurePercent?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            run.VramMeasurementStatus,
            run.GroupVramBytesAverage?.ToString() ?? "",
            run.GroupVramBytesMax?.ToString() ?? "",
            run.GroupVramMeasurementStatus,
            run.PrivateBytesAverage?.ToString() ?? "", run.PrivateBytesMax?.ToString() ?? "", run.WorkingSetAverage?.ToString() ?? "",
            run.PrivateWorkingSetAverage?.ToString() ?? "", run.MaxProcessCount.ToString(), run.SampleCount.ToString(),
            run.SettledSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            run.MeasuredSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            run.RestoreLatencyMs?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            "", // fresh_data_latency_ms: the native marker is not a DOM sample
            run.SyntheticOperationsPerSecond?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            run.ProtectedWorkloadObserved?.ToString() ?? "",
            Provider(run, "MonitorTicks"), Provider(run, "ProcessSnapshots"), Provider(run, "GpuSamples"),
            Provider(run, "VramSamples"), Provider(run, "UiMetricPublications"),
            run.GpuSampleCount.ToString(), run.GroupVramSampleCount.ToString(), run.ReplayedTabChanges.ToString(),
            run.RestoreVisibleMarkerLatencyMs?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            run.PrivateWorkingSetSampleCount.ToString(), run.CpuSampleCount.ToString(), run.PrivateBytesSampleCount.ToString(),
            run.WorkingSetSampleCount.ToString(), run.LiveTargetSampleCount.ToString(),
        });
        return Header + Environment.NewLine + Row + Environment.NewLine;
    }

    private static string Csv(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";

    private static string TryReadWebViewRuntimeVersion()
    {
        try { return Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch { return "unavailable"; }
    }

    private static string Provider(BenchmarkRun run, string name)
        => run.ProviderActivity.TryGetValue(name, out long value) ? value.ToString() : "0";

    internal static void SignalShowWindow(TimeSpan? timeout = null)
    {
        TimeSpan wait = timeout ?? TimeSpan.FromSeconds(10);
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < wait)
        {
            try
            {
                using EventWaitHandle show = EventWaitHandle.OpenExisting(
                    ValidationEnvironment.NamedObject("VoltManager_ShowWindow_Event"));
                show.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(50);
            }
        }
        throw new TimeoutException("VoltManager show-window event did not become available.");
    }

    internal static void TrySignalShutdown()
    {
        try
        {
            using EventWaitHandle evt = EventWaitHandle.OpenExisting(ValidationEnvironment.NamedObject("VoltManager_Uninstall_Shutdown_Event"));
            evt.Set();
        }
        catch { }
    }

    internal static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32First(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32Next(IntPtr hSnapshot, ref ProcessEntry32 lppe);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsHungAppWindow(IntPtr hWnd);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.CompilerServices.InlineArray(260)]
    private struct FixedUtf16_260 { private ushort _e0; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry32
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        public FixedUtf16_260 szExeFile;
    }
}

// Group CPU/RAM counters and the 3D GPU proxy have deliberately separate coverage.
// GPU instances may first appear after startup or after a WebView2 child is replaced.
internal sealed class TargetGpuCounters(string categoryName, string counterName, bool rate) : IDisposable
{
    private readonly Dictionary<string, PerformanceCounter> _counters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stopwatch _lastDiscovery = new();
    private HashSet<int> _discoveredPids = [];
    private bool _complete;

    public static TargetGpuCounters ThreeD() => new("GPU Engine", "Utilization Percentage", true);
    public static TargetGpuCounters DedicatedBytes() => new("GPU Process Memory", "Dedicated Usage", false);
    public static string ObservedCoverage(int valid, int total) =>
        valid == 0 ? "not_verified" : valid == total ? "observed_instances" : "partial_observed_instances";
    public static string Coverage(int valid, int total) => valid == 0 ? "not_verified" : valid == total ? "measured" : "partial";

    public void Warm(IReadOnlySet<int> pids) => Discover(pids);

    private bool Discover(IReadOnlySet<int> pids)
    {
        bool changed = false;
        _complete = true;
        _discoveredPids = pids.ToHashSet();
        _lastDiscovery.Restart();
        var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string instance in new PerformanceCounterCategory(categoryName).GetInstanceNames())
            {
                if (!pids.Contains(GpuCounterProvider.TryParsePidFromInstanceName(instance))
                    || (rate && !GpuCounterProvider.IsGpu3DEngine(instance))) continue;
                current.Add(instance);
                if (_counters.ContainsKey(instance)) continue;
                var counter = new PerformanceCounter(categoryName, counterName, instance, true);
                try { _ = ReadCounter(counter); _counters.Add(instance, counter); changed = true; }
                catch { counter.Dispose(); _complete = false; }
            }
        }
        catch { current.Clear(); _complete = false; }
        foreach (string stale in _counters.Keys.Where(k => !current.Contains(k)).ToArray())
        {
            _counters[stale].Dispose();
            _counters.Remove(stale);
            changed = true;
        }
        return changed;
    }

    private double ReadCounter(PerformanceCounter counter) => rate ? (double)counter.NextValue() : counter.NextSample().RawValue;

    public double? Read(IReadOnlySet<int> pids)
    {
        // A replaced process or engine means the old set does not represent this interval.
        // Priming a new rate counter returns an artificial initial zero; don't count it.
        bool differentPids = !_discoveredPids.SetEquals(pids);
        if (differentPids || _lastDiscovery.Elapsed >= TimeSpan.FromSeconds(5))
        {
            bool differentInstances = Discover(pids);
            if (differentPids || differentInstances) return null;
        }
        double? value = _complete ? SumTargets(_counters, pids, ReadCounter) : null;
        return rate && value.HasValue ? Math.Min(100, value.Value) : value;
    }

    private static double? SumTargets<T>(IReadOnlyDictionary<string,T> counters, IReadOnlySet<int> pids, Func<T,double> read)
    {
        double? sum = null;
        foreach (var (name, counter) in counters)
        {
            if (!pids.Contains(GpuCounterProvider.TryParsePidFromInstanceName(name))) continue;
            try
            {
                double value = read(counter);
                if (!double.IsFinite(value) || value < 0) return null;
                sum = (sum ?? 0) + value;
            }
            catch { return null; }
        }
        return sum;
    }

    internal static bool CheckAccounting()
    {
        var counters = new Dictionary<string,double> { ["pid_12_eng_0"] = 0, ["pid_44_eng_0"] = 51 };
        return SumTargets(counters, new HashSet<int>{8}, x=>x) is null
            && SumTargets(counters, new HashSet<int>{12}, x=>x) == 0
            && SumTargets(counters, new HashSet<int>{12,44}, x=>x) == 51
            && SumTargets(counters, new HashSet<int>{44}, _=>double.NaN) is null
            && SumTargets(counters, new HashSet<int>{44}, _=>throw new InvalidOperationException()) is null
            && Coverage(0,4) == "not_verified" && Coverage(3,4) == "partial" && Coverage(4,4) == "measured";
    }

    public void Invalidate()
    {
        foreach (var counter in _counters.Values) counter.Dispose();
        _counters.Clear();
        _discoveredPids.Clear();
        _complete = false;
    }

    public void Dispose() => Invalidate();
}

internal sealed class BenchmarkRun
{
    public string Label { get; set; } = "";
    public string Scenario { get; set; } = "";
    public int Iteration { get; set; }
    public string Renderer { get; set; } = "";
    public string AppPath { get; set; } = "";
    public string Commit { get; set; } = "";
    public string SupervisorPath { get; set; } = "";
    public string SupervisorCommit { get; set; } = "";
    public string Machine { get; set; } = "";
    public string Os { get; set; } = "";
    public string Runtime { get; set; } = "";
    public string WebViewRuntime { get; set; } = "";
    public double? CpuAveragePercent { get; set; }
    public double? CpuP95Percent { get; set; }
    public double? GpuAveragePercent { get; set; }
    public double? GpuP95Percent { get; set; }
    public int GpuSampleCount { get; set; }
    public string GpuMeasurementStatus { get; set; } = "not_verified";
    public double? VramPressurePercent { get; set; }
    public string VramMeasurementStatus { get; set; } = "not_verified";
    public long? GroupVramBytesAverage { get; set; }
    public long? GroupVramBytesMax { get; set; }
    public int GroupVramSampleCount { get; set; }
    public string GroupVramMeasurementStatus { get; set; } = "not_verified";
    public long? PrivateBytesAverage { get; set; }
    public long? PrivateBytesMax { get; set; }
    public long? WorkingSetAverage { get; set; }
    public long? PrivateWorkingSetAverage { get; set; }
    public int PrivateWorkingSetSampleCount { get; set; }
    public DateTime MeasurementStartedUtc { get; set; }
    public DateTime MeasurementEndedUtc { get; set; }
    public int RootProcessId { get; set; }
    public int AppProcessId { get; set; }
    public int[] SampledProcessIds { get; set; } = [];
    public int MaxProcessCount { get; set; }
    public int SampleCount { get; set; }
    public int CpuSampleCount { get; set; }
    public int PrivateBytesSampleCount { get; set; }
    public int WorkingSetSampleCount { get; set; }
    public int LiveTargetSampleCount { get; set; }
    public double SettledSeconds { get; set; }
    public double MeasuredSeconds { get; set; }
    public double? RestoreLatencyMs { get; set; }
    // Retained for old report readers; no native RPC-to-DOM timestamp is available in this process sampler.
    public double? FreshDataLatencyMs => null;
    public double? RestoreVisibleMarkerLatencyMs { get; set; }
    public string[]? MemoryValuesBeforeMeasurement { get; set; }
    public string[]? MemoryValuesAfterRestore { get; set; }
    public int ReplayedTabChanges { get; set; }
    public double? SyntheticOperationsPerSecond { get; set; }
    public bool? ProtectedWorkloadObserved { get; set; }
    public Dictionary<string, long> ProviderActivity { get; set; } = new(StringComparer.Ordinal);
}

using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Xml.Linq;
using VoltManager.Host;
using VoltManager.Interop;
using VoltManager.Startup;

namespace VoltManager.Features.SystemTools;

/// <summary>
/// Autostart for an elevated app: HKCU Run is blocked by UAC for requireAdministrator
/// binaries, so use a scheduled task at logon. The task is registered via XML because
/// the plain schtasks CLI applies defaults that break autostart on laptops
/// (don't start on battery, stop on battery, 72h execution limit).
/// </summary>
public class StartupService
{
    private const string TaskName = StartupTaskDefinition.Name;
    private static readonly TimeSpan EnabledCacheLifetime = TimeSpan.FromSeconds(30);

    /// <summary>ISO-8601 logon trigger delay to avoid cold-boot startup contention.</summary>
    public const string LogonTriggerDelay = StartupTaskDefinition.AppLogonDelay;

    /// <summary>
    /// Bump when BuildTaskXml settings that must re-register on existing installs change.
    /// Schema 1: Priority 5 (NORMAL) instead of 7 (BELOW_NORMAL).
    /// Schema 2: 15-second LogonTrigger delay (PT15S) to reduce cold-boot RAM/CPU spikes.
    /// </summary>
    public const int CurrentTaskSchemaVersion = 2;

    internal sealed record TaskSnapshot(string? Xml, bool Enabled = false);
    internal sealed class LocationRefusedException : InvalidOperationException { }

    private readonly Func<string, int> _runSchtasks;
    private readonly Func<string?> _processPathProvider;
    private readonly Func<string> _accountProvider;
    private readonly Func<string, StartupLocation> _inspect;
    // null = unavailable, null XML = confirmed missing, otherwise a read-only snapshot of our named task.
    private readonly Func<TaskSnapshot?> _readTask;
    private readonly TimeProvider _clock;
    private readonly object _taskLock = new();
    private (bool Enabled, long Timestamp)? _cachedEnabled;

    public StartupService() : this(RunSchtasks) { }

    internal StartupService(Func<string, int> runSchtasks, Func<string?>? processPathProvider = null,
        TimeProvider? clock = null, Func<string>? accountProvider = null,
        Func<string, StartupLocation>? inspect = null, Func<TaskSnapshot?>? readTask = null)
    {
        _runSchtasks = runSchtasks ?? throw new ArgumentNullException(nameof(runSchtasks));
        _processPathProvider = processPathProvider ?? (static () => Environment.ProcessPath);
        _clock = clock ?? TimeProvider.System;
        _accountProvider = accountProvider ?? GetCurrentAccount;
        _inspect = inspect ?? StartupLocationPolicy.Inspect;
        _readTask = readTask ?? new NativeTaskReader().Read;
    }

    public bool SetStartWithWindows(bool enable)
    {
        lock (_taskLock)
        {
            _cachedEnabled = null;
            if (enable)
            {
                string? exe = _processPathProvider();
                if (string.IsNullOrEmpty(exe)) return false;
                if (_inspect(exe) != StartupLocation.Protected) throw new LocationRefusedException();
                var prior = _readTask();
                if (prior == null) return false;
                if (prior.Xml != null)
                {
                    var record = GetOwnedAction(prior.Xml);
                    if (record == null) return false;
                    if (!SameImage(record.Image, exe))
                        return prior.Enabled && _inspect(record.Image) == StartupLocation.Protected;
                }
                return Register(exe);
            }
            var current = _readTask();
            return current != null && (current.Xml == null || GetOwnedAction(current.Xml) != null && RemoveIfUnchanged(current));
        }
    }

    private bool Register(string exe) => StartupTaskDefinition.RegisterXml(StartupTaskDefinition.ForApp(exe, _accountProvider()),
        static () => Directory.CreateTempSubdirectory(), args =>
        {
            if (_inspect(exe) != StartupLocation.Protected) throw new LocationRefusedException();
            return _runSchtasks(args);
        }, Logger.Warn) == 0;

    private bool RemoveIfUnchanged(TaskSnapshot expected)
    {
        var latest = _readTask();
        if (latest == null) return false;
        if (latest.Xml == null) return true;
        if (latest != expected) return false;
        int result = _runSchtasks($"/delete /f /tn \"{TaskName}\"");
        return result >= 0 && _readTask() is { Xml: null };
    }

    public bool IsEnabled() => ReadEnabled() == true;

    public bool? ReadEnabled()
    {
        lock (_taskLock)
        {
            if (_cachedEnabled is { } cached && _clock.GetElapsedTime(cached.Timestamp) < EnabledCacheLifetime)
                return cached.Enabled;
            var task = _readTask();
            if (task == null) return null;
            if (task.Xml != null && task.Enabled)
            {
                var record = GetOwnedAction(task.Xml);
                if (record == null || _inspect(record.Image) != StartupLocation.Protected) return null;
            }
            bool enabled = task.Xml != null && task.Enabled;
            _cachedEnabled = (enabled, _clock.GetTimestamp());
            return enabled;
        }
    }

    private sealed record RegisteredAction(string Image, bool SetupTrigger);
    private static bool SameImage(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static RegisteredAction? GetOwnedAction(string xml)
    {
        try
        {
            XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            using var input = new StringReader(xml);
            using var reader = System.Xml.XmlReader.Create(input, new System.Xml.XmlReaderSettings {
                DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 256 * 1024 });
            XElement root = XElement.Load(reader);
            if (root.Name != ns + "Task") return null;
            var actions = root.Elements(ns + "Actions").Single();
            var exec = actions.Elements().Single();
            if (exec.Name != ns + "Exec" || exec.Elements().Count() != 2 ||
                exec.Elements(ns + "Arguments").Single().Value != "--minimized") return null;
            string image = exec.Elements(ns + "Command").Single().Value;
            if (!StartupLocationPolicy.IsImagePath(image)) return null;
            var trigger = root.Elements(ns + "Triggers").Single().Elements().Single();
            var principal = root.Elements(ns + "Principals").Single().Elements().Single();
            if (trigger.Name != ns + "LogonTrigger" || principal.Name != ns + "Principal" ||
                (string?)principal.Element(ns + "RunLevel") != "HighestAvailable" ||
                string.IsNullOrWhiteSpace((string?)principal.Element(ns + "UserId")) ||
                (string?)actions.Attribute("Context") != (string?)principal.Attribute("id")) return null;
            return new(image, trigger.Element(ns + "UserId") == null);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException) { return null; }
    }

    public static bool NeedsMigration(int registeredSchemaVersion)
        => registeredSchemaVersion < CurrentTaskSchemaVersion;

    /// <summary>
    /// Returns true when an exported Task Scheduler XML definition is missing the
    /// current LogonTrigger delay (or cannot be parsed).
    /// </summary>
    public static bool TaskXmlNeedsMigration(string? taskXml)
    {
        if (string.IsNullOrWhiteSpace(taskXml))
            return true;

        try
        {
            var document = XDocument.Parse(taskXml);
            XElement? logonTrigger = document.Descendants()
                .FirstOrDefault(element => element.Name.LocalName == "LogonTrigger");
            if (logonTrigger == null)
                return true;

            string? delay = logonTrigger.Elements()
                .FirstOrDefault(element => element.Name.LocalName == "Delay")?.Value?.Trim();
            return !string.Equals(delay, LogonTriggerDelay, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    public bool MigrateTaskIfNeeded(int registeredSchemaVersion)
    {
        lock (_taskLock)
        {
            // Check the registered image even when no XML schema migration is necessary.
            _cachedEnabled = null;
            var task = _readTask();
            if (task == null) return false;
            if (task.Xml == null) return true;
            var record = GetOwnedAction(task.Xml);
            if (record == null) return false;
            var location = _inspect(record.Image);
            if (location == StartupLocation.Unknown) return false;
            if (location == StartupLocation.Unsuitable) return RemoveIfUnchanged(task);
            // Keep the Setup trigger, the current schema, and another installation unchanged.
            if (!task.Enabled || !NeedsMigration(registeredSchemaVersion) || record.SetupTrigger || !SameImage(record.Image, _processPathProvider())) return true;
            if (_readTask() != task) return false;
            try { return Register(record.Image); }
            catch (LocationRefusedException) { return false; }
        }
    }

    // GetTask preserves the distinction between an absent task and a scheduler/service error,
    // without parsing localized CLI diagnostics. Limit waiting and never queue additional reads
    // behind a single stalled RPC. Do not reuse the result of a previously timed-out operation.
    private sealed class NativeTaskReader
    {
        private Task<TaskSnapshot?>? _pending;
        internal TaskSnapshot? Read()
        {
            if (_pending is { IsCompleted: false }) return null;
            _pending = Task.Run(ReadNamedTask);
            if (!_pending.Wait(TimeSpan.FromSeconds(10))) return null;
            return _pending.Result;
        }

        private static TaskSnapshot? ReadNamedTask()
        {
            object? service = null, folder = null, task = null;
            try
            {
                Type? type = Type.GetTypeFromProgID("Schedule.Service");
                if (type == null || (service = Activator.CreateInstance(type)) == null) return null;
                ((dynamic)service).Connect();
                folder = ((dynamic)service).GetFolder(@"\");
                try { task = ((dynamic)folder).GetTask(TaskName); }
                catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002)) { return new(null); }
                string xml = ((dynamic)task).Xml;
                bool enabled = ((dynamic)task).Enabled;
                return string.IsNullOrWhiteSpace(xml) ? null : new(xml, enabled);
            }
            catch (Exception) { return null; }
            finally { Release(task); Release(folder); Release(service); }
        }

        private static void Release(object? obj)
        {
            if (obj != null && System.Runtime.InteropServices.Marshal.IsComObject(obj))
                System.Runtime.InteropServices.Marshal.ReleaseComObject(obj);
        }
    }

    /// <summary>Task Scheduler XML for autostart (public for self-check / diagnostics).</summary>
    public static string BuildTaskXml(string exePath)
        => StartupTaskDefinition.ForApp(exePath, GetCurrentAccount());

    private static string GetCurrentAccount()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.Name;
    }

    private static int RunSchtasks(string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"),
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            ExternalProcessResult result = ExternalProcessRunner.Run(psi, TimeSpan.FromSeconds(10));
            if (!result.Started || result.TimedOut || result.Error != null)
            {
                if (result.TimedOut)
                    Logger.Warn("schtasks timed out after 10s and was terminated.");
                else if (result.Error != null)
                    Logger.Warn("schtasks failed: " + result.Error.Message);
                return -1;
            }
            return result.ExitCode ?? -1;
        }
        catch
        {
            return -1;
        }
    }
}

using System.Runtime.InteropServices;
using System.Threading;
using VoltManager.Models;
using VoltManager.Reliability;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Settings;
using VoltManager.Host;

namespace VoltManager.Features.Power;

/// <summary>
/// Holds a Windows power request while enabled, preventing automatic system sleep
/// without permanently changing the timeout values of any power plan.
/// Optional safety: auto-disable on battery and/or after a max duration so the
/// feature cannot silently drain a laptop overnight.
/// </summary>
public sealed partial class PowerAwakeService : IDisposable
{
    private const uint PowerRequestContextVersion = 0;
    private const uint PowerRequestContextSimpleString = 1;

    private readonly SettingsService _settings;
    private readonly Func<bool?> _onBatteryReader;
    private readonly Func<DateTime> _utcNow;
    private readonly object _lock = new();
    private readonly Timer _guardTimer;
    private static readonly TimeSpan GuardInterval = TimeSpan.FromSeconds(20);
    private readonly SingleFlightGate _guardGate = new("Keep-awake guard");
    private IntPtr _requestHandle = IntPtr.Zero;
    private bool _systemRequestApplied;
    private bool _executionRequestApplied;
    private bool _automationRequested;
    private volatile bool _disposed;
    private bool _guardRunning;
    private string? _lastAutoDisableReason;
    private bool _applyingSettings; // re-entrancy guard for SettingsChanged → Save

    public event Action<KeepAwakeState>? StateChanged;

    public PowerAwakeService(
        SettingsService settings,
        Func<bool?>? onBatteryReader = null,
        Func<DateTime>? utcNow = null)
    {
        _settings = settings;
        _onBatteryReader = onBatteryReader ?? ReadOnBattery;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _guardTimer = new Timer(_ => SingleFlightCallback.Run(_guardGate, SafeGuardTick), null,
            Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _settings.SnapshotChanged += OnSettingsChanged;
        ApplyFromSettings();
    }

    public KeepAwakeState GetState()
    {
        lock (_lock)
        {
            return BuildStateLocked();
        }
    }

    public KeepAwakeState SetEnabled(bool enabled)
    {
        DateTime now = _utcNow();
        _settings.Update(state =>
        {
            state.KeepAwake.Enabled = enabled;
            state.KeepAwake.LastChangedUtc = now;
        });
        if (enabled)
            _lastAutoDisableReason = null;
        // Immediate safety pass (e.g. user enables while already on battery).
        EvaluateSafetyAndApply(forceNotify: true);
        return GetState();
    }

    public KeepAwakeState SetSafetyOptions(bool autoDisableOnBattery, int maxMinutes)
    {
        _settings.Update(state =>
        {
            state.KeepAwake.AutoDisableOnBattery = autoDisableOnBattery;
            state.KeepAwake.MaxMinutes = maxMinutes;
        });
        EvaluateSafetyAndApply(forceNotify: true);
        return GetState();
    }

    /// <summary>
    /// Runtime-only request used by app profiles. It never rewrites the user's
    /// KeepAwake.Enabled preference and disappears as soon as the profile ends.
    /// </summary>
    public KeepAwakeState SetAutomationRequest(bool enabled)
    {
        lock (_lock)
        {
            if (_automationRequested == enabled)
                return BuildStateLocked();
            _automationRequested = enabled;
        }
        EvaluateSafetyAndApply(forceNotify: true);
        return GetState();
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        if (_applyingSettings) return;
        ApplyFromSettings();
    }

    private void SafeGuardTick()
    {
        try { EvaluateSafetyAndApply(forceNotify: false); }
        catch (Exception ex) { Logger.Warn("Keep-awake guard tick failed: " + ex.Message); }
    }

    private bool RefreshGuard()
    {
        lock (_lock)
        {
            bool needed = !_disposed && (_settings.ReadSnapshot.KeepAwake.Enabled || _automationRequested);
            if (!_disposed && needed != _guardRunning)
            {
                _guardRunning = needed;
                _guardTimer.Change(needed ? GuardInterval : Timeout.InfiniteTimeSpan,
                    needed ? GuardInterval : Timeout.InfiniteTimeSpan);
            }
            return _automationRequested;
        }
    }

    internal static string? SafetyBlockReason(
        KeepAwakeSettings cfg,
        bool automationRequested,
        bool? onBattery,
        DateTime nowUtc)
    {
        if (!cfg.Enabled && !automationRequested) return null;

        if (cfg.AutoDisableOnBattery && onBattery == true)
            return "battery";

        if (cfg.Enabled && cfg.MaxMinutes > 0 && cfg.LastChangedUtc is DateTime started)
        {
            var elapsed = nowUtc - started;
            if (elapsed.TotalMinutes >= cfg.MaxMinutes)
                return "timeout";
        }

        return null;
    }

    public static long? RemainingSeconds(KeepAwakeSettings cfg, DateTime nowUtc)
    {
        if (!cfg.Enabled || cfg.MaxMinutes <= 0 || cfg.LastChangedUtc is not DateTime started)
            return null;
        double left = cfg.MaxMinutes * 60.0 - (nowUtc - started).TotalSeconds;
        return left <= 0 ? 0 : (long)Math.Ceiling(left);
    }

    private void EvaluateSafetyAndApply(bool forceNotify)
    {
        if (_disposed) return;

        var cfg = _settings.ReadSnapshot.KeepAwake;
        bool automationRequested = RefreshGuard();
        if (!cfg.Enabled && !automationRequested)
        {
            bool cleared;
            lock (_lock) cleared = ClearRequestLocked();
            if (cleared || forceNotify)
                StateChanged?.Invoke(GetState());
            return;
        }

        var now = _utcNow();
        bool? onBattery = null;
        try { onBattery = _onBatteryReader(); }
        catch { /* unknown power source: skip battery guard this tick */ }
        string? reason = SafetyBlockReason(cfg, automationRequested, onBattery, now);
        bool changed = false;

        if (reason != null)
        {
            if (!cfg.Enabled)
            {
                lock (_lock)
                {
                    _lastAutoDisableReason = reason;
                    changed = ClearRequestLocked();
                }
                if (changed || forceNotify)
                    StateChanged?.Invoke(GetState());
                return;
            }

            _applyingSettings = true;
            try
            {
                lock (_lock)
                {
                    _lastAutoDisableReason = reason;
                    changed = ClearRequestLocked();
                }
                _settings.Update(state =>
                {
                    state.KeepAwake.Enabled = false;
                    state.KeepAwake.LastChangedUtc = now;
                });
            }
            finally
            {
                _applyingSettings = false;
                RefreshGuard();
            }

            Logger.Warn($"Keep-awake auto-disabled ({reason}).");
            StateChanged?.Invoke(GetState());
            return;
        }

        lock (_lock)
            changed = (cfg.Enabled || _automationRequested) ? EnsureRequestLocked() : ClearRequestLocked();

        if (changed || forceNotify)
            StateChanged?.Invoke(GetState());
    }

    private void ApplyFromSettings()
    {
        if (_disposed || _applyingSettings) return;

        var cfg = _settings.ReadSnapshot.KeepAwake;

        // If already past timeout or on battery, disable rather than re-applying.
        bool automationRequested = RefreshGuard();
        string? reason = cfg.Enabled || automationRequested
            ? SafetyBlockReason(cfg, automationRequested, SafeOnBattery(), _utcNow())
            : null;
        if (reason != null)
        {
            EvaluateSafetyAndApply(forceNotify: true);
            return;
        }

        bool changed;
        lock (_lock)
        {
            changed = (cfg.Enabled || _automationRequested) ? EnsureRequestLocked() : ClearRequestLocked();
        }

        if (changed)
            StateChanged?.Invoke(GetState());
    }

    private bool? SafeOnBattery()
    {
        try { return _onBatteryReader(); }
        catch { return null; }
    }

    private KeepAwakeState BuildStateLocked()
    {
        var cfg = _settings.ReadSnapshot.KeepAwake;
        var now = _utcNow();
        long? remaining = RemainingSeconds(cfg, now);

        string message;
        if (_systemRequestApplied)
            message = remaining is long s && s > 0
                ? "active_timed"
                : "active";
        else if (_lastAutoDisableReason == "battery")
            message = "auto_off_battery";
        else if (_lastAutoDisableReason == "timeout")
            message = "auto_off_timeout";
        else
            message = "inactive";

        return new KeepAwakeState
        {
            Enabled = cfg.Enabled,
            Applied = _systemRequestApplied,
            AutomationRequested = _automationRequested,
            LastChangedUtc = cfg.LastChangedUtc,
            Message = message,
            AutoDisableOnBattery = cfg.AutoDisableOnBattery,
            MaxMinutes = cfg.MaxMinutes,
            RemainingSeconds = remaining,
            LastAutoDisableReason = _lastAutoDisableReason,
        };
    }

    private bool EnsureRequestLocked()
    {
        ThrowIfDisposed();

        if (_requestHandle == IntPtr.Zero)
        {
            GCHandle reasonPin = GCHandle.Alloc("VoltManager keep-awake mode", GCHandleType.Pinned);
            try
            {
                var context = new PowerRequestContext
                {
                    Version = PowerRequestContextVersion,
                    Flags = PowerRequestContextSimpleString,
                    SimpleReasonString = reasonPin.AddrOfPinnedObject(),
                };
                _requestHandle = PowerCreateRequest(ref context);
            }
            finally
            {
                reasonPin.Free();
            }
            if (_requestHandle == IntPtr.Zero || _requestHandle == new IntPtr(-1))
            {
                _requestHandle = IntPtr.Zero;
                _systemRequestApplied = false;
                _executionRequestApplied = false;
                return true;
            }
        }

        bool before = _systemRequestApplied;
        _systemRequestApplied = PowerSetRequest(_requestHandle, PowerRequestType.PowerRequestSystemRequired);

        // Best-effort for modern standby/connected-standby systems. Older Windows
        // builds may reject this request type; the system-required request above is
        // the required one for normal desktop sleep prevention.
        _executionRequestApplied = PowerSetRequest(_requestHandle, PowerRequestType.PowerRequestExecutionRequired);
        return before != _systemRequestApplied;
    }

    private bool ClearRequestLocked()
    {
        bool wasApplied = _systemRequestApplied || _executionRequestApplied || _requestHandle != IntPtr.Zero;

        if (_requestHandle != IntPtr.Zero)
        {
            if (_systemRequestApplied)
                PowerClearRequest(_requestHandle, PowerRequestType.PowerRequestSystemRequired);
            if (_executionRequestApplied)
                PowerClearRequest(_requestHandle, PowerRequestType.PowerRequestExecutionRequired);
            CloseHandle(_requestHandle);
            _requestHandle = IntPtr.Zero;
        }

        _systemRequestApplied = false;
        _executionRequestApplied = false;
        return wasApplied;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        _settings.SnapshotChanged -= OnSettingsChanged;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _guardTimer.Dispose();
            ClearRequestLocked();
        }
    }

    /// <summary>true = running on battery (AC offline), false = plugged, null = unknown.</summary>
    private static bool? ReadOnBattery()
    {
        try
        {
            if (!GetSystemPowerStatus(out var status))
                return null;
            // ACLineStatus: 0 = offline (battery), 1 = online, 255 = unknown
            return status.ACLineStatus switch
            {
                0 => true,
                1 => false,
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus sps);

    private enum PowerRequestType
    {
        PowerRequestDisplayRequired = 0,
        PowerRequestSystemRequired = 1,
        PowerRequestAwayModeRequired = 2,
        PowerRequestExecutionRequired = 3,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerRequestContext
    {
        public uint Version;
        public uint Flags;
        public IntPtr SimpleReasonString;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr PowerCreateRequest(ref PowerRequestContext context);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PowerSetRequest(IntPtr powerRequestHandle, PowerRequestType requestType);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PowerClearRequest(IntPtr powerRequestHandle, PowerRequestType requestType);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}

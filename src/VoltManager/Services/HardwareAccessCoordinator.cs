using LibreHardwareMonitor.Hardware;
using VoltManager.Models;

namespace VoltManager.Services;

public readonly record struct HardwareSampleRequest(
    bool Temperatures,
    bool VisualDetails,
    TimeSpan MinimumInterval)
{
    public static readonly HardwareSampleRequest Full = new(true, true, TimeSpan.FromSeconds(2));
    public static readonly HardwareSampleRequest Empty = new(false, false, TimeSpan.Zero);

    public bool Any => Temperatures || VisualDetails;

    public bool Covers(HardwareSampleRequest requested)
        => (!requested.Temperatures || Temperatures) && (!requested.VisualDetails || VisualDetails);
}

/// <summary>
/// Owns the single LibreHardwareMonitor Computer instance used by VoltManager
/// and serializes sensor reads against the same hardware session.
/// </summary>
public interface IHardwareAccess : IDisposable
{
    bool Available { get; }
    SensorReport Read(bool force = false);
    SensorReport Read(HardwareSampleRequest request, bool force = false);
    void Invalidate();
}

/// <summary>
/// Keeps slow hardware discovery off the startup path by deferring initialization until
/// the first non-empty sensor request and shutting down the underlying session after
/// sustained inactivity so idle background sessions consume zero hardware-service RAM.
/// </summary>
internal sealed class DeferredHardwareAccess : IHardwareAccess
{
    internal static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(120);

    private readonly object _gate = new();
    private readonly Func<IHardwareAccess> _factory;
    private readonly TimeSpan _idleTimeout;
    private readonly Func<DateTime> _utcNow;
    private Task<IHardwareAccess>? _initTask;
    private IHardwareAccess? _active;
    private DateTime _lastActivityUtc;
    private System.Threading.Timer? _idleTimer;
    private int _generation;
    private int _disposed;

    public DeferredHardwareAccess(Func<IHardwareAccess> factory)
        : this(factory, DefaultIdleTimeout, static () => DateTime.UtcNow)
    {
    }

    internal DeferredHardwareAccess(
        Func<IHardwareAccess> factory,
        TimeSpan idleTimeout,
        Func<DateTime>? utcNow = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _idleTimeout = idleTimeout;
        _utcNow = utcNow ?? (static () => DateTime.UtcNow);
    }

    internal bool IsStarted
    {
        get
        {
            lock (_gate)
                return _active != null || _initTask != null;
        }
    }

    public bool Available
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0) return false;
            IHardwareAccess? active = GetReadyAccess();
            return active != null && active.Available;
        }
    }

    public SensorReport Read(bool force = false) =>
        Read(HardwareSampleRequest.Full, force);

    public SensorReport Read(HardwareSampleRequest request, bool force = false)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return SensorReport.Empty;

        if (!request.Any)
        {
            TryShutdownIfIdle();
            return SensorReport.Empty;
        }

        IHardwareAccess? active = EnsureStartedAndGetReady(_utcNow());
        return active != null ? active.Read(request, force) : SensorReport.Empty;
    }

    public void Invalidate()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        GetReadyAccess()?.Invalidate();
    }

    internal bool TryShutdownIfIdle()
    {
        IHardwareAccess? toDispose = null;
        System.Threading.Timer? timerToDispose = null;
        lock (_gate)
        {
            if (_disposed != 0 || _idleTimeout <= TimeSpan.Zero || _active == null || _initTask != null)
                return false;
            if (_utcNow() - _lastActivityUtc < _idleTimeout)
                return false;

            _generation++;
            toDispose = _active;
            _active = null;
            timerToDispose = _idleTimer;
            _idleTimer = null;
        }

        DisposeQuietly(timerToDispose);
        DisposeAccessQuietly(toDispose);
        Logger.Info("Hardware access shut down after idle period; will restart on demand.");
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        IHardwareAccess? active;
        Task<IHardwareAccess>? pending;
        System.Threading.Timer? timer;
        lock (_gate)
        {
            _generation++;
            active = _active;
            pending = _initTask;
            timer = _idleTimer;
            _active = null;
            _initTask = null;
            _idleTimer = null;
        }

        DisposeQuietly(timer);
        if (active != null)
            DisposeAccessQuietly(active);

        if (pending == null) return;

        if (pending.IsCompletedSuccessfully)
        {
            if (!ReferenceEquals(pending.Result, active))
                DisposeAccessQuietly(pending.Result);
            return;
        }

        _ = pending.ContinueWith(
            task =>
            {
                if (task.IsCompletedSuccessfully)
                    DisposeAccessQuietly(task.Result);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private IHardwareAccess? GetReadyAccess()
    {
        lock (_gate)
            return _disposed == 0 ? _active : null;
    }

    private IHardwareAccess? EnsureStartedAndGetReady(DateTime nowUtc)
    {
        lock (_gate)
        {
            if (_disposed != 0) return null;
            _lastActivityUtc = nowUtc;
            if (_active != null)
                return _active;

            if (_initTask == null)
                StartInitializationLocked();

            return null;
        }
    }

    private void StartInitializationLocked()
    {
        int generation = ++_generation;
        _initTask = Task.Run(() =>
        {
            IHardwareAccess instance;
            try { instance = _factory(); }
            catch (Exception ex)
            {
                Logger.Warn("Deferred hardware initialization failed; using in-process monitoring: " + ex.Message);
                instance = new HardwareAccessCoordinator();
            }

            bool shouldDispose = false;
            lock (_gate)
            {
                if (_disposed != 0 || generation != _generation)
                {
                    shouldDispose = true;
                }
                else
                {
                    _active = instance;
                    _initTask = null;
                    _lastActivityUtc = _utcNow();
                    EnsureIdleTimerLocked();
                }
            }

            if (shouldDispose)
                DisposeAccessQuietly(instance);

            return instance;
        });
    }

    private void EnsureIdleTimerLocked()
    {
        if (_idleTimeout <= TimeSpan.Zero || _idleTimer != null || _disposed != 0)
            return;
        TimeSpan checkPeriod = TimeSpan.FromMilliseconds(
            Math.Clamp(_idleTimeout.TotalMilliseconds / 2.0, 250, 30_000));
        _idleTimer = new System.Threading.Timer(_ => TryShutdownIfIdle(), null, checkPeriod, checkPeriod);
    }

    private static void DisposeQuietly(IDisposable? disposable)
    {
        if (disposable == null) return;
        try { disposable.Dispose(); }
        catch { /* best-effort: idle timer cleanup must stay non-fatal. */ }
    }

    private static void DisposeAccessQuietly(IHardwareAccess? access)
    {
        if (access == null) return;
        try { access.Dispose(); }
        catch (Exception ex) { Logger.Warn("Hardware access disposal failed: " + ex.Message); }
    }
}

public sealed class HardwareAccessCoordinator : IHardwareAccess
{
    private readonly object _gate = new();
    private Computer? _computer;
    private SensorReport _last = SensorReport.Empty;
    private DateTime _lastUpdateUtc = DateTime.MinValue;
    private HardwareSampleRequest _lastRequest;
    private volatile bool _ready;
    private bool _disposed;
    private bool _readFaulted;

    public bool Available { get; private set; }

    public HardwareAccessCoordinator() => Task.Run(InitComputer);

    public SensorReport Read(bool force = false) => Read(HardwareSampleRequest.Full, force);

    public SensorReport Read(HardwareSampleRequest request, bool force = false)
    {
        if (!_ready) return _last;

        lock (_gate)
        {
            if (_computer == null || _disposed) return _last;
            DateTime nowUtc = DateTime.UtcNow;
            if (!force && _lastRequest.Covers(request) && nowUtc - _lastUpdateUtc < request.MinimumInterval)
                return _last;

            _lastUpdateUtc = nowUtc;
            if (!ShouldUpdateAny(request))
            {
                _last = new SensorReport
                {
                    SampledAtUtc = nowUtc,
                    DetailsAvailable = false,
                };
                _lastRequest = request;
                _readFaulted = false;
                return _last;
            }
            try
            {
                var readings = new List<SensorReading>();
                foreach (IHardware hardware in _computer.Hardware)
                {
                    if (!ShouldUpdate(hardware.HardwareType, request)) continue;
                    hardware.Update();
                    Collect(hardware, readings, request);
                    foreach (IHardware sub in hardware.SubHardware)
                    {
                        sub.Update();
                        Collect(sub, readings, request);
                    }
                }

                _last = BuildSensorReport(request, readings, nowUtc);
                _lastRequest = request;
                _readFaulted = false;
            }
            catch (Exception ex)
            {
                _readFaulted = Logger.WarnOnce(_readFaulted, "Hardware sensor update failed", ex);
            }

            return _last;
        }
    }

    internal static SensorReport BuildSensorReport(HardwareSampleRequest request, List<SensorReading> readings, DateTime nowUtc) => new()
    {
        CpuTemp = request.Temperatures && readings.Count > 0 ? SensorAggregation.SelectCpuTemp(readings) : null,
        GpuTemp = request.Temperatures && readings.Count > 0 ? SensorAggregation.SelectGpuTemp(readings) : null,
        CpuClock = request.VisualDetails && readings.Count > 0 ? SensorAggregation.SelectCpuClock(readings) : null,
        RamClock = request.VisualDetails && readings.Count > 0 ? SensorAggregation.SelectRamClock(readings) : null,
        CpuCoreTemps = request.VisualDetails && readings.Count > 0 ? SensorAggregation.SelectCpuCoreTemps(readings) : new(),
        Readings = readings.Count > 0 ? SensorAggregation.CapForUi(readings) : readings,
        SampledAtUtc = nowUtc,
        DetailsAvailable = request.VisualDetails,
    };

    public void Invalidate()
    {
        lock (_gate) _lastUpdateUtc = DateTime.MinValue;
    }

    internal static Computer CreateComputer() => new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMotherboardEnabled = true,
        IsStorageEnabled = true,
        IsControllerEnabled = false,
        IsMemoryEnabled = true,
    };

    internal static bool ShouldUpdateAny(HardwareSampleRequest request)
        => request.Temperatures || request.VisualDetails;

    private void InitComputer()
    {
        try
        {
            var computer = CreateComputer();
            computer.Open();

            lock (_gate)
            {
                if (_disposed)
                {
                    TryClose(computer);
                    return;
                }
                _computer = computer;
                Available = true;
                _ready = true;
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Hardware sensors unavailable: " + ex.Message);
        }
    }

    private static bool ShouldUpdate(HardwareType type, HardwareSampleRequest request)
        => request.VisualDetails || (request.Temperatures && type is HardwareType.Cpu or HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel);

    private static void Collect(IHardware hardware, List<SensorReading> readings, HardwareSampleRequest request)
    {
        string category = SensorAggregation.MapCategory(hardware.HardwareType);
        foreach (ISensor sensor in hardware.Sensors)
        {
            if (sensor.Value is not { } value || float.IsNaN(value)) continue;

            string type = sensor.SensorType switch
            {
                SensorType.Temperature when request.Temperatures => "temp",
                SensorType.Clock when request.VisualDetails => "clock",
                _ => "",
            };
            if (type.Length == 0 || !SensorAggregation.IsLiveReading(type, sensor.Name, value)) continue;

            readings.Add(new SensorReading
            {
                Identifier = sensor.Identifier.ToString(),
                Hardware = hardware.Name,
                Category = category,
                Name = sensor.Name,
                Type = type,
                Value = Math.Round(value, type == "clock" ? 0 : 1),
            });
        }
    }

    private static void TryClose(Computer computer)
    {
        try { computer.Close(); } catch { /* best-effort: hardware cleanup must not block disposal. */ }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _ready = false;
            Available = false;
            if (_computer != null)
            {
                TryClose(_computer);
                _computer = null;
            }
        }
    }
}

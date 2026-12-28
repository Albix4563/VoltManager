using System;
using VoltManager.Models;
using VoltManager.Features.Monitoring;
using VoltManager.Interop;

namespace VoltManager.Features.Power;

/// <summary>
/// Calcola il flusso energetico istantaneo della batteria (potenza in carica/scarica
/// e tempo stimato rimanente) leggendo BatteryStatus + BatteryFullChargedCapacity da
/// WMI root\WMI. Il reader è iniettabile per i test sintetici.
/// </summary>
public sealed class PowerFlowService
{
    private static readonly TimeSpan FirstNullRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SecondNullRetryDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxNullRetryDelay = TimeSpan.FromSeconds(60);

    private readonly Func<BatteryPowerSnapshot?> _reader;
    private readonly Func<bool?>? _readBatteryPresence;
    private readonly Func<int?>? _readFullCapacity;
    private readonly TimeProvider _clock;
    private readonly object _capacityLock = new();
    private int _capacityGeneration;
    private int _cachedGeneration = -1;
    private int? _cachedFullCapacity;
    private long _capacityAttemptedAt;
    private TimeSpan _capacityRetryDelay;
    private int _capacityNullStreak;

    public PowerFlowService(Func<BatteryPowerSnapshot?>? reader = null)
    {
        _reader = reader ?? ReadFromWmi;
        _clock = TimeProvider.System;
        if (reader == null)
        {
            _readBatteryPresence = HardwareInfoService.ReadBatteryPresenceForHistory;
            _readFullCapacity = ReadFullChargedCapacity;
        }
    }

    internal PowerFlowService(Func<BatteryPowerSnapshot?> reader, Func<bool?> readBatteryPresence, Func<int?> readFullCapacity, TimeProvider? clock = null)
    {
        _reader = reader;
        _readBatteryPresence = readBatteryPresence;
        _readFullCapacity = readFullCapacity;
        _clock = clock ?? TimeProvider.System;
    }

    public BatteryPowerState GetState()
    {
        if (_readBatteryPresence?.Invoke() == false) return Compute(null);
        var snapshot = _reader();
        if (snapshot != null && _readFullCapacity != null)
            snapshot = snapshot with { FullChargedCapacityMwh = GetFullCapacity(_readFullCapacity) };
        return Compute(snapshot);
    }

    internal void InvalidateFullCapacity() => Interlocked.Increment(ref _capacityGeneration);

    private int? GetFullCapacity(Func<int?> read)
    {
        lock (_capacityLock)
        {
            int generation = Volatile.Read(ref _capacityGeneration);
            long now = _clock.GetTimestamp();
            bool invalidated = _cachedGeneration != generation;
            if (invalidated ||
                (_cachedFullCapacity == null && _clock.GetElapsedTime(_capacityAttemptedAt, now) >= _capacityRetryDelay))
            {
                if (invalidated) _capacityNullStreak = 0;
                _cachedFullCapacity = read();
                _cachedGeneration = generation;
                _capacityAttemptedAt = now;
                if (_cachedFullCapacity != null)
                {
                    _capacityNullStreak = 0;
                    _capacityRetryDelay = TimeSpan.Zero;
                }
                else
                {
                    _capacityNullStreak = Math.Min(_capacityNullStreak + 1, 3);
                    _capacityRetryDelay = _capacityNullStreak switch
                    {
                        1 => FirstNullRetryDelay,
                        2 => SecondNullRetryDelay,
                        _ => MaxNullRetryDelay,
                    };
                }
            }
            return _cachedFullCapacity;
        }
    }

    /// <summary>
    /// Logica pura: snapshot firmware → stato del flusso energetico. Nessun I/O.
    /// </summary>
    public static BatteryPowerState Compute(BatteryPowerSnapshot? s)
    {
        if (s == null)
            return new BatteryPowerState { Available = false, Status = "unknown", TimeKind = "none", Message = "no_battery" };

        int? remaining = s.RemainingCapacityMwh;
        int? full = s.FullChargedCapacityMwh;

        int? percent = (remaining is >= 0 && full is > 0)
            ? (int)Math.Clamp(Math.Round((double)remaining.Value / full.Value * 100.0), 0, 100)
            : null;

        double? voltage = s.VoltageMv is > 0
            ? Math.Round(s.VoltageMv.Value / 1000.0, 2)
            : null;

        // Le rate firmware possono arrivare con segno: la magnitudine è ciò che conta.
        int charge = Math.Abs(s.ChargeRateMw ?? 0);
        int discharge = Math.Abs(s.DischargeRateMw ?? 0);

        string status;
        double? powerWatts;
        int? minutes = null;
        string timeKind = "none";

        if (s.Discharging && discharge > 0)
        {
            status = "discharging";
            powerWatts = -Math.Round(discharge / 1000.0, 1);
            if (remaining is > 0)
            {
                minutes = (int)Math.Round((double)remaining.Value / discharge * 60.0);
                timeKind = "toEmpty";
            }
        }
        else if (s.Charging && charge > 0)
        {
            status = "charging";
            powerWatts = Math.Round(charge / 1000.0, 1);
            if (remaining is >= 0 && full is > 0 && full.Value > remaining.Value)
            {
                minutes = (int)Math.Round((double)(full.Value - remaining.Value) / charge * 60.0);
                timeKind = "toFull";
            }
        }
        else
        {
            // Nessuna corrente attiva: collegato a piena carica oppure semplicemente a riposo.
            powerWatts = 0.0;
            status = s.PowerOnline && percent is >= 99 ? "full" : "idle";
        }

        return new BatteryPowerState
        {
            Available = true,
            OnAc = s.PowerOnline,
            Status = status,
            PowerWatts = powerWatts,
            BatteryPercent = percent,
            RemainingCapacityMwh = remaining,
            FullChargedCapacityMwh = full,
            VoltageVolts = voltage,
            MinutesRemaining = minutes,
            TimeKind = timeKind,
            Message = "ok",
        };
    }

    private static BatteryPowerSnapshot? ReadFromWmi()
    {
        try
        {
            IReadOnlyList<BatteryPowerSnapshot> snapshots = WmiQuery.Read(
                @"root\WMI",
                "SELECT * FROM BatteryStatus",
                obj => new BatteryPowerSnapshot
                {
                    PowerOnline = ToBool(obj["PowerOnline"]),
                    Charging = ToBool(obj["Charging"]),
                    Discharging = ToBool(obj["Discharging"]),
                    ChargeRateMw = ToInt(obj["ChargeRate"]),
                    DischargeRateMw = ToInt(obj["DischargeRate"]),
                    RemainingCapacityMwh = ToInt(obj["RemainingCapacity"]),
                    VoltageMv = ToInt(obj["Voltage"]),
                });
            return snapshots.Count > 0 ? snapshots[0] : null;
        }
        catch
        {
            // Desktop senza batteria o WMI bloccato: nessun dato.
            return null;
        }
    }

    private static int? ReadFullChargedCapacity()
    {
        try
        {
            return WmiQuery.Read(
                @"root\WMI",
                "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity",
                obj =>
                {
                    int? value = ToInt(obj["FullChargedCapacity"]);
                    return value is > 0 ? value : null;
                }).FirstOrDefault(value => value.HasValue);
        }
        catch
        {
            // Lettura best-effort: l'assenza degrada solo la stima del tempo-a-pieno.
        }
        return null;
    }

    private static int? ToInt(object? v)
    {
        if (v == null) return null;
        try { return Convert.ToInt32(v); }
        catch { return null; }
    }

    private static bool ToBool(object? v)
    {
        try { return v != null && Convert.ToBoolean(v); }
        catch { return false; }
    }
}

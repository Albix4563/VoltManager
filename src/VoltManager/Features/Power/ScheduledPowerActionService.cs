using System.Globalization;
using System.IO;
using VoltManager.Models;
using VoltManager.Reliability;
using VoltManager.Features.Settings;
using VoltManager.Host;

namespace VoltManager.Features.Power;

public sealed class ScheduledPowerActionService : IDisposable
{
    public static readonly TimeSpan MinDelay = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxDelay = TimeSpan.FromDays(7);

    // A one-shot callback can arrive slightly late under load, but an old shutdown must
    // never catch up minutes or hours after its scheduled UTC time.
    internal static readonly TimeSpan RelativeDispatchGrace = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RelativeClockCheckInterval = TimeSpan.FromSeconds(10);

    private readonly SettingsService _settings;
    private readonly IPowerActionExecutor _executor;
    private readonly ISystemClock _clock;
    private readonly TimeProvider _relativeTimers;
    private readonly TimeProvider _dailyTimers;
    private readonly object _sync = new();

    private ITimer? _relativeTimer;
    private ITimer? _dailyTimer;
    private readonly SingleFlightGate _dailyTimerGate = new("Daily scheduled power-action check");
    private bool _started;
    private bool _relativeClearPending;
    private long _generation;
    private (long Generation, string? Date) _warnedDailySave;

    public event Action<ScheduledPowerActionState>? StateChanged;

    internal event Action? RelativeScheduleDiscarded;
    internal event Action? DailyScheduleSaveFailed;

    // GetState intentionally hides superseded relative actions in this process.
    // On exit, only a persisted timer that a fresh process could rearm needs clearing.
    internal bool HasRelativeScheduleToCancelOnExit =>
        RelativeDelayToRestore(_settings.ReadSnapshot.AutoShutdown, _clock.UtcNow).HasValue;

    public ScheduledPowerActionService(SettingsService settings, IPowerActionExecutor executor, ISystemClock clock)
        : this(settings, executor, clock, TimeProvider.System) { }

    internal ScheduledPowerActionService(SettingsService settings, IPowerActionExecutor executor, ISystemClock clock,
        TimeProvider relativeTimers, TimeProvider? dailyTimers = null)
    {
        _relativeTimers = relativeTimers;
        _dailyTimers = dailyTimers ?? TimeProvider.System;
        _settings = settings;
        _executor = executor;
        _clock = clock;
    }

    public ScheduledPowerActionState GetState()
    {
        lock (_sync)
        {
            return CreateStateUnsafe();
        }
    }

    public void ExecuteNow(ScheduledPowerActionType action) => _executor.Execute(action);

    public ScheduledPowerActionState ScheduleAfter(TimeSpan delay, ScheduledPowerActionType action)
    {
        ValidateDelay(delay);

        ScheduledPowerActionState state;

        lock (_sync)
        {
            DateTime now = _clock.UtcNow;
            DateTime executeAt = now.Add(delay);

            ReplaceScheduleUnsafe(state =>
            {
                var config = state.AutoShutdown;
                config.Enabled = true;
                config.Mode = ScheduledPowerMode.Relative;
                config.Action = action;
                config.CreatedAtUtc = now;
                config.ExecuteAtUtc = executeAt;
                config.DelayMinutes = (int)Math.Ceiling(delay.TotalMinutes);
                config.LastTriggeredLocalDate = null;
            });

            ArmRelativeTimerUnsafe(delay);

            state = CreateStateUnsafe();

            Logger.Info(
                $"Scheduled action created: action={action}, " +
                $"executeAtUtc={executeAt:O}, " +
                $"delayMinutes={delay.TotalMinutes:F0}");
        }

        PublishState(state);
        return state;
    }

    public ScheduledPowerActionState ScheduleDaily(TimeOnly time, ScheduledPowerActionType action)
    {
        ScheduledPowerActionState state;

        lock (_sync)
        {
            string dailyTime = time.ToString("HH:mm", CultureInfo.InvariantCulture);
            ReplaceScheduleUnsafe(state =>
            {
                var config = state.AutoShutdown;
                config.Enabled = true;
                config.Mode = ScheduledPowerMode.Daily;
                config.Action = action;
                config.Time = dailyTime;
                config.ExecuteAtUtc = null;
                config.DelayMinutes = null;
                config.CreatedAtUtc = null;
                config.LastTriggeredLocalDate = null;
            });

            StartDailyTimerUnsafe();

            state = CreateStateUnsafe();

            Logger.Info($"Daily schedule created: action={action}, time={dailyTime}");
        }

        PublishState(state);
        return state;
    }

    public ScheduledPowerActionState Cancel()
    {
        ScheduledPowerActionState state;

        lock (_sync)
        {
            var config = _settings.ReadSnapshot.AutoShutdown;
            var action = config.Action;
            ReplaceScheduleUnsafe(state =>
            {
                var persisted = state.AutoShutdown;
                persisted.Enabled = false;
                persisted.Mode = ScheduledPowerMode.Daily;
                persisted.ExecuteAtUtc = null;
                persisted.DelayMinutes = null;
                persisted.CreatedAtUtc = null;
            });

            state = CreateStateUnsafe();

            Logger.Info($"Scheduled action cancelled: action={action}");
        }

        PublishState(state);
        return state;
    }

    public void Start()
    {
        bool discarded = false;
        lock (_sync)
        {
            if (_started) return;
            _started = true;
            var config = _settings.ReadSnapshot.AutoShutdown;

            if (!config.Enabled)
                return;

            if (config.Mode == ScheduledPowerMode.Relative)
            {
                // Starting a new service never replays an action already due.
                if (!_relativeClearPending && RelativeDelayToRestore(config, _clock.UtcNow) is TimeSpan remaining)
                    ArmRelativeTimerUnsafe(remaining);
                else
                {
                    discarded = !_relativeClearPending;
                    TryClearRelativeScheduleUnsafe(out _);
                }
            }
            else
                StartDailyTimerUnsafe();
        }

        PublishState(GetState());
        if (discarded) NotifyRelativeScheduleDiscarded();
    }

    private static TimeSpan? RelativeDelayToRestore(AutoShutdownSettings config, DateTime nowUtc)
    {
        if (config is not { Enabled: true, Mode: ScheduledPowerMode.Relative, ExecuteAtUtc: DateTime deadline })
            return null;

        TimeSpan remaining = deadline - nowUtc;
        return remaining > TimeSpan.Zero && remaining <= MaxDelay ? remaining : null;
    }

    public void Dispose()
        => Stop();

    public void Stop()
    {
        lock (_sync)
        {
            _started = false;
            InvalidateTimersUnsafe();
        }
    }

    private void ReplaceScheduleUnsafe(Action<AppSettings> update)
    {
        var previous = _settings.ReadSnapshot.AutoShutdown;
        bool keepDailyUntilCommit = previous is { Enabled: true, Mode: ScheduledPowerMode.Daily };
        // Daily callbacks are serialized by _sync. If the save fails, the same
        // timer and generation must survive, including a callback that already
        // persisted today's claim and is about to dispatch outside the lock.
        if (!keepDailyUntilCommit)
            InvalidateTimersUnsafe();

        try
        {
            _settings.Update(update);
        }
        catch
        {
            // Relative cancellation must still fail closed: Resume or Start may
            // retry clearing persisted settings but must not run the old action.
            _relativeClearPending |= previous is { Enabled: true, Mode: ScheduledPowerMode.Relative };
            throw;
        }

        if (keepDailyUntilCommit)
            InvalidateTimersUnsafe();
        _relativeClearPending = false;
    }

    private void ArmRelativeTimerUnsafe(TimeSpan remaining)
    {
        long generation = ++_generation;
        _relativeTimer?.Dispose();
        // An unattended wake may not raise PowerModeChanged. Check UTC on each
        // short one-shot tick until due, without polling when no relative action exists.
        TimeSpan delay = remaining > RelativeClockCheckInterval ? RelativeClockCheckInterval : remaining;
        _relativeTimer = _relativeTimers.CreateTimer(_ => ExecuteRelativeCallback(generation), null,
            delay, Timeout.InfiniteTimeSpan);
    }

    private bool TryClearRelativeScheduleUnsafe(out long generation)
    {
        generation = ++_generation;
        _relativeTimer?.Dispose();
        _relativeTimer = null;
        try
        {
            _settings.Update(state =>
            {
                var config = state.AutoShutdown;
                config.Enabled = false;
                config.ExecuteAtUtc = null;
                config.DelayMinutes = null;
                config.CreatedAtUtc = null;
                config.Mode = ScheduledPowerMode.Daily;
            });
            _relativeClearPending = false;
            return true;
        }
        catch (Exception ex)
        {
            // Fail closed on a locked/full settings store. Even if UTC moves backwards,
            // the next resume/start retries the save, never this power action.
            _relativeClearPending = true;
            Logger.Error("Could not save disabled relative power timer", ex);
            return false;
        }
    }

    // Windows relative timers don't include sleep. Resume only resets the timer or
    // discards it; never run the blocking power executor on the SystemEvents thread.
    internal void RecheckAfterResume() => CheckRelativeDeadline(timerGeneration: null);

    private void ExecuteRelativeCallback(long generation) => CheckRelativeDeadline(generation);

    private void CheckRelativeDeadline(long? timerGeneration)
    {
        DateTime? deadline;
        ScheduledPowerActionType action;
        ScheduledPowerActionState state;
        long dispatchGeneration;
        bool discard;

        lock (_sync)
        {
            if (!_started || (timerGeneration.HasValue && timerGeneration.Value != _generation)) return;
            var config = _settings.ReadSnapshot.AutoShutdown;
            if (!config.Enabled || config.Mode != ScheduledPowerMode.Relative) return;

            if (_relativeClearPending)
            {
                TryClearRelativeScheduleUnsafe(out _);
                return;
            }

            deadline = config.ExecuteAtUtc;
            TimeSpan? remaining = deadline - _clock.UtcNow;
            discard = !remaining.HasValue || remaining > MaxDelay || remaining < -RelativeDispatchGrace;
            if (!discard && (remaining > TimeSpan.Zero || !timerGeneration.HasValue))
            {
                ArmRelativeTimerUnsafe(remaining > TimeSpan.Zero ? remaining.Value : TimeSpan.Zero);
                return;
            }

            action = config.Action;
            if (!TryClearRelativeScheduleUnsafe(out dispatchGeneration)) discard = true;
            state = CreateStateUnsafe();
        }

        PublishState(state);
        if (!discard)
        {
            // Subscribers, disk persistence or a sleep can delay dispatch. No callbacks
            // or logging between this last check and Execute, which must not hold _sync.
            lock (_sync)
            {
                if (!_started || dispatchGeneration != _generation) return;
                TimeSpan late = _clock.UtcNow - deadline!.Value;
                discard = late < TimeSpan.Zero || late > RelativeDispatchGrace;
            }
        }

        if (discard)
        {
            NotifyRelativeScheduleDiscarded();
            return;
        }

        try
        {
            _executor.Execute(action);
            Logger.Info($"Dispatched scheduled action: action={action}");
        }
        catch (Exception ex)
        {
            Logger.Error("Scheduled power action failed", ex);
        }
    }

    private void NotifyRelativeScheduleDiscarded()
    {
        Logger.Warn("Scheduled power action skipped: its UTC deadline could not be met.");
        try { RelativeScheduleDiscarded?.Invoke(); }
        catch (Exception ex) { Logger.Error("Scheduled power action warning failed", ex); }
    }

    private void StartDailyTimerUnsafe()
    {
        _dailyTimer?.Dispose();
        long generation = ++_generation;
        _dailyTimer = _dailyTimers.CreateTimer(
            _ => SingleFlightCallback.Run(_dailyTimerGate, () => DailyCheckCallback(generation)),
            null,
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(15));
    }

    private void DailyCheckCallback(long generation)
    {
        ScheduledPowerActionType action;
        ScheduledPowerActionState? state = null;
        Exception? saveError = null;
        lock (_sync)
        {
            if (!_started || generation != _generation) return;
            var scheduled = _settings.ReadSnapshot.AutoShutdown;
            if (scheduled is not { Enabled: true }) return;
            if (scheduled.Mode != ScheduledPowerMode.Daily) return;
            if (!TimeOnly.TryParseExact(scheduled.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var scheduledTime)) return;

            var now = _clock.UtcNow.ToLocalTime();
            if (now.Hour != scheduledTime.Hour || now.Minute != scheduledTime.Minute) return;

            string today = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (string.Equals(scheduled.LastTriggeredLocalDate, today, StringComparison.Ordinal)) return;

            // The marker must reach disk before the action can run. On an I/O
            // failure only ticks still inside the scheduled minute may retry.
            try { _settings.Update(s => s.AutoShutdown.LastTriggeredLocalDate = today); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (_warnedDailySave == (generation, today)) return;
                _warnedDailySave = (generation, today);
                saveError = ex;
            }

            action = scheduled.Action;
            if (saveError is null)
            {
                Logger.Info($"Executing daily action: action={action}, time={scheduled.Time}");
                state = CreateStateUnsafe();
            }
        }

        // A subscriber may marshal to the UI thread, which can itself be
        // waiting on a Cancel/Schedule. Never notify while holding _sync.
        if (saveError is not null)
        {
            Logger.Error("Could not save the daily power action marker", saveError);
            try { DailyScheduleSaveFailed?.Invoke(); }
            catch (Exception ex) { Logger.Error("Daily power action warning failed", ex); }
            return;
        }
        PublishState(state!);

        lock (_sync)
        {
            if (!_started || generation != _generation)
                return;
        }

        // Same as the relative path: never hold _sync while sleep blocks until resume.
        try
        {
            _executor.Execute(action);
        }
        catch (Exception ex)
        {
            Logger.Error("Daily scheduled power action failed", ex);
        }
    }

    private void InvalidateTimersUnsafe()
    {
        ++_generation; // Fence callbacks already queued, even after Dispose.
        _relativeTimer?.Dispose();
        _relativeTimer = null;

        _dailyTimer?.Dispose();
        _dailyTimer = null;
    }

    private ScheduledPowerActionState CreateStateUnsafe()
    {
        var config = _settings.ReadSnapshot.AutoShutdown;

        if (_relativeClearPending && config is { Enabled: true, Mode: ScheduledPowerMode.Relative })
            return new ScheduledPowerActionState { Action = config.Action, Mode = ScheduledPowerMode.Daily, DailyTime = config.Time };

        long remainingSeconds = 0;
        if (config.Enabled && config.Mode == ScheduledPowerMode.Relative && config.ExecuteAtUtc is DateTime executeAt)
        {
            remainingSeconds = (long)(executeAt - _clock.UtcNow).TotalSeconds;
            if (remainingSeconds < 0) remainingSeconds = 0;
        }

        bool expired = config.Enabled &&
                       config.Mode == ScheduledPowerMode.Relative &&
                       config.ExecuteAtUtc is DateTime execAt &&
                       execAt <= _clock.UtcNow;

        return new ScheduledPowerActionState
        {
            Enabled = config.Enabled,
            Mode = config.Mode,
            Action = config.Action,
            ExecuteAtUtc = config.ExecuteAtUtc,
            DelayMinutes = config.DelayMinutes,
            RemainingSeconds = remainingSeconds,
            DailyTime = config.Mode == ScheduledPowerMode.Daily ? config.Time : null,
            Expired = expired,
        };
    }

    private void PublishState(ScheduledPowerActionState state)
    {
        // Fire outside lock to avoid deadlock with subscribers.
        try { StateChanged?.Invoke(state); }
        catch (Exception ex) { Logger.Error("StateChanged subscriber failed", ex); }
    }

    private static void ValidateDelay(TimeSpan delay)
    {
        if (delay < MinDelay || delay > MaxDelay)
            throw new ArgumentOutOfRangeException(
                nameof(delay),
                "Delay must be between 1 minute and 7 days.");
    }
}

using System.Globalization;
using VoltManager.Models;
using VoltManager.Performance;
using VoltManager.Features.Gaming;
using VoltManager.Features.Settings;
using VoltManager.Host;

namespace VoltManager.Features.Power;

public sealed partial class PowerRequestCoordinator : IDisposable
{
    private readonly RestartableLifecycle _lifecycle = new();
    private readonly object _epochGate = new();
    private readonly PowerPolicyPipeline _pipeline;
    private readonly Func<bool> _callbackIsCurrent;
    private readonly SettingsService Settings;
    private readonly PowerPlanService Power;
    private readonly Action<bool> _setAwakeRequest;
    private readonly AutomationEngine Automation;
    private readonly AppPowerProfileService AppProfiles;
    private readonly HeavyAppDetectionService HeavyApps;
    private readonly PowerSourcePlanService PowerSourcePlans;
    private readonly Func<ResourcePressureState?>? _resourcePressureState;
    private readonly PowerPlanGuardService _planGuard = new();

    private CancellationToken? _epochToken;
    private CancellationToken? _automationTickOwner;
    private double _lastAverageCpu;
    private bool _samplingIntervalNeedsSync;
    private ActivePlanReasonState _lastPublishedPlanReason = new();
    private ActivePlanReasonState _fallbackPlanReason = new();

    public PowerRequestCoordinator(
        SettingsService settings,
        PowerPlanService power,
        PowerAwakeService awake,
        AutomationEngine automation,
        AppPowerProfileService appProfiles,
        HeavyAppDetectionService heavyApps,
        PowerSourcePlanService powerSourcePlans,
        Func<ResourcePressureState?> resourcePressureState)
        : this(settings, power, awake, automation, appProfiles, heavyApps, powerSourcePlans,
            resourcePressureState, queueMaintenance: null, setAwakeRequest: null)
    {
    }

    internal PowerRequestCoordinator(
        SettingsService settings,
        PowerPlanService power,
        PowerAwakeService awake,
        AutomationEngine automation,
        AppPowerProfileService appProfiles,
        HeavyAppDetectionService heavyApps,
        PowerSourcePlanService powerSourcePlans,
        Func<ResourcePressureState?> resourcePressureState,
        Action<Action>? queueMaintenance,
        Action<bool>? setAwakeRequest)
    {
        _queueMaintenance = queueMaintenance ?? (work => _ = Task.Run(work));
        _setAwakeRequest = setAwakeRequest ?? (enabled => awake.SetAutomationRequest(enabled));
        Settings = settings;
        Power = power;
        Automation = automation;
        AppProfiles = appProfiles;
        HeavyApps = heavyApps;
        PowerSourcePlans = powerSourcePlans;
        _resourcePressureState = resourcePressureState;
        _callbackIsCurrent = CallbackIsCurrent;
        _pipeline = new PowerPolicyPipeline(
            HandlePowerSourcePlans,
            HandleAppPowerProfiles,
            HandleHeavyAppDetection,
            HandleCpuAutomation);
    }

    public PowerPlan? ActivePlan { get; private set; }
    public CpuAutomationState CpuAutomationState { get; private set; } = new();
    public TimeSpan CurrentSamplingInterval { get; private set; } = TimeSpan.FromSeconds(1);

    public event Action<PowerPlan?>? ActivePlanChanged;
    public event Action<ManualOverride?>? ManualOverrideChanged;
    public event Action<CpuAutomationState>? CpuAutomationStateChanged;
    public event Action<ActivePlanReasonState>? ActivePlanReasonChanged;
    public event Action<PowerPlanConflictNotification>? PowerPlanConflictDetected;

    public void Start()
    {
        long revision;
        lock (_epochGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            revision = _stopRevision;
        }
        RunPlanDecision(() => StartCore(revision));
    }

    private void StartCore(long revision)
    {
        lock (_epochGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (revision != _stopRevision || _epochToken != null) return;
        }

        // Finish the old keep-awake cleanup before exposing a new epoch.
        ReleaseStoppedAwake();
        CancellationToken epoch;
        lock (_epochGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (revision != _stopRevision) return;
            epoch = _lifecycle.Start();
            _epochToken = epoch;
            _automationTickOwner = epoch;
        }

        bool deferred = false;
        try
        {
            DateTime now = DateTime.UtcNow;
            bool expired = ClearExpiredManualOverride(now, epoch);
            if (!_lifecycle.IsCurrent(epoch)) return;
            // Keep the interval usable by Monitor.Start even if expiry waits in the FIFO.
            CurrentSamplingInterval = CpuAutomationSampleInterval();
            _samplingIntervalNeedsSync = false;
            if (expired)
            {
                deferred = DeferForExpiryObservers(epoch, now, () =>
                {
                    RefreshStartupInterval();
                    CompleteStart(now, epoch);
                });
                if (deferred) return;
            }
            CompleteStart(now, epoch);
        }
        finally
        {
            if (!deferred) EndAutomationTick(epoch);
        }
    }

    private void RefreshStartupInterval()
    {
        TimeSpan interval = CpuAutomationSampleInterval();
        if (interval == CurrentSamplingInterval) return;
        CurrentSamplingInterval = interval;
        // Monitor.Start may already have consumed the bootstrap interval. Do not mask
        // the settings callback's worker by making its equality check see this new value.
        _samplingIntervalNeedsSync = true;
    }

    private void CompleteStart(DateTime now, CancellationToken epoch)
    {
        if (!_lifecycle.IsCurrent(epoch)) return;
        _planGuard.RefreshManualOverride(Settings.ReadPowerPolicy().Override, now);
        PublishCpuAutomationState(now);
    }

    public bool Stop() => RevokePlanEpoch(dispose: false);

    public void Dispose() => RevokePlanEpoch(dispose: true);

    public void ProcessMetrics(MetricsSnapshot metrics, DateTime nowUtc)
    {
        if (!TryBeginAutomationTick(out CancellationToken epoch)) return;

        bool deferred = false;
        try
        {
            RunPlanDecision(() =>
            {
                if (!_lifecycle.IsCurrent(epoch)) return;

                _lastAverageCpu = Automation.AddSample(metrics.Cpu, nowUtc);
                if (ClearExpiredManualOverride(nowUtc, epoch))
                {
                    deferred = DeferForExpiryObservers(epoch, nowUtc, () => CompleteSample(metrics, nowUtc, epoch));
                    if (deferred) return;
                    PublishCpuAutomationState(nowUtc);
                }
                CompleteSample(metrics, nowUtc, epoch);
            });
        }
        catch (Exception ex)
        {
            Logger.Error("Automation sample handling failed", ex);
        }
        finally
        {
            if (!deferred) EndAutomationTick(epoch);
        }
    }

    private void CompleteSample(MetricsSnapshot metrics, DateTime nowUtc, CancellationToken epoch)
    {
        if (!_lifecycle.IsCurrent(epoch)) return;

        // Policy observers can synchronously publish settings changes; refresh from
        // the latest committed override and let each stage read its own snapshot.
        _planGuard.RefreshManualOverride(Settings.ReadPowerPolicy().Override, nowUtc);
        SyncAppProfileKeepAwakeRequest(nowUtc);
        if (!_lifecycle.IsCurrent(epoch)) return;
        _pipeline.OnSample(metrics, nowUtc, _callbackIsCurrent);
        PublishCpuAutomationState(nowUtc);
        PublishActivePlanReason();
    }

    private void EndAutomationTick(CancellationToken epoch)
    {
        lock (_epochGate)
        {
            if (_automationTickOwner == epoch) _automationTickOwner = null;
        }
    }

    private void UpdateSamplingPeriodCore(Action<TimeSpan> setMonitorInterval)
    {
        TimeSpan interval = CpuAutomationSampleInterval();
        if (interval == CurrentSamplingInterval && !_samplingIntervalNeedsSync)
        {
            PublishCpuAutomationState(DateTime.UtcNow);
            return;
        }

        setMonitorInterval(interval);
        CurrentSamplingInterval = interval;
        _samplingIntervalNeedsSync = false;
        Automation.Reset();
        PublishCpuAutomationState(DateTime.UtcNow);
    }

    public PowerPlan? RefreshActivePlanFromSystem(DateTime nowUtc)
        => RunCurrentPlanDecision(epoch => RefreshActivePlanFromSystemCore(nowUtc, epoch), () => ActivePlan);

    private PowerPlan? RefreshActivePlanFromSystemCore(DateTime nowUtc, CancellationToken epoch)
    {
        var current = Power.GetActivePlan();
        if (!_lifecycle.IsCurrent(epoch)) return ActivePlan;
        current = ReassertExpectedPlanIfNeeded(current, nowUtc) ?? current;
        if (_lifecycle.IsCurrent(epoch) && current?.Guid != ActivePlan?.Guid)
            SetActivePlan(current);
        return ActivePlan;
    }

    public bool SetManualOverride(
        PlanId plan,
        TimeSpan? duration,
        string source = "manual",
        string reasonCode = "manual_override")
        => RunCurrentPlanDecision(epoch => SetManualOverrideCore(plan, duration, source, reasonCode, epoch), static () => false);

    private bool SetManualOverrideCore(PlanId plan, TimeSpan? duration, string source, string reasonCode, CancellationToken epoch)
    {
        if (!Power.SetActivePlan(
                plan,
                HistoryContext(
                    PlanHistoryCategory.Manual,
                    source,
                    reasonCode,
                    ("durationMinutes", duration?.TotalMinutes.ToString(CultureInfo.InvariantCulture)))) ||
            !_lifecycle.IsCurrent(epoch))
            return false;

        _appProfileSession.End();
        _appProfileHistoryName = "";
        SetAppProfileKeepAwakeRequest(false);
        if (!_lifecycle.IsCurrent(epoch)) return false;
        _heavyAppSession.End();
        _heavyAppHistoryName = "";
        _heavyAppHistoryKind = "";
        _heavyAppHistoryReason = "";

        var manualOverride = new ManualOverride
        {
            Plan = ToPlanKey(plan),
            ExpiresAtUtc = duration == null ? null : DateTime.UtcNow.Add(duration.Value),
        };
        if (!_lifecycle.IsCurrent(epoch)) return false;
        Settings.Update(state => state.Override = manualOverride);
        if (!_lifecycle.IsCurrent(epoch)) return false;
        _planGuard.SetExpected(plan, "manualOverride", ToPlanKey(plan));
        Automation.Reset();

        if (!_lifecycle.IsCurrent(epoch)) return false;
        var activePlan = Power.GetActivePlan();
        if (!_lifecycle.IsCurrent(epoch)) return false;
        SetActivePlan(activePlan);
        EnqueuePlanEvent(ManualOverrideChanged, manualOverride);
        PublishCpuAutomationState(DateTime.UtcNow);
        PublishActivePlanReason();
        return true;
    }

    public void SetAutomaticMode() => RunCurrentPlanDecision(epoch =>
    {
        Settings.Update(state =>
        {
            state.Override = null;
            state.MasterAutomationEnabled = true;
        });
        if (!_lifecycle.IsCurrent(epoch)) return;
        _planGuard.ClearExpected();
        _fallbackPlanReason = new ActivePlanReasonState { Plan = ActivePlan?.PlanId };
        Automation.Reset();
        EnqueuePlanEvent(ManualOverrideChanged, null);
        PublishCpuAutomationState(DateTime.UtcNow);
        PublishActivePlanReason();
    });

    public void ClearManualOverride() => RunCurrentPlanDecision(epoch =>
    {
        if (Settings.ReadPowerPolicy().Override == null || !_lifecycle.IsCurrent(epoch))
            return;

        Settings.Update(state => state.Override = null);
        if (!_lifecycle.IsCurrent(epoch)) return;
        _planGuard.ClearExpected("manualOverride");
        Automation.Reset();
        EnqueuePlanEvent(ManualOverrideChanged, null);
        PublishCpuAutomationState(DateTime.UtcNow);
        PublishActivePlanReason();
    });

    public HeavyAppDetectionState GetHeavyAppStatus() => HeavyApps.Current;
    public HeavyAppDetectionState RefreshHeavyAppDetection() => HeavyApps.Refresh();
    public AppPowerProfileState GetAppPowerProfileStatus() => AppProfiles.Current;
    public AppPowerProfileState RefreshAppPowerProfiles() => AppProfiles.Refresh();

    public bool IsProtectedWorkloadActive()
        => (_resourcePressureState?.Invoke()?.ProtectedWorkloadActive ?? false) || HeavyApps.Current.ProtectedWorkloadActive;

    /// <summary>Can be empty while the resource-pressure state still holds a session that has just ended.</summary>
    public IReadOnlyList<string> GetProtectedAppNames()
        => HeavyApps.Current.ActiveProcesses
            .Select(app => app.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public ActivePlanReasonState GetActivePlanReason()
    {
        var expected = _planGuard.Expectation;
        if (expected != null && expected.Plan == ActivePlan?.PlanId)
        {
            return new ActivePlanReasonState
            {
                Source = expected.Source,
                Detail = expected.Detail,
                Plan = expected.Plan,
            };
        }

        return _fallbackPlanReason.Plan == ActivePlan?.PlanId
            ? _fallbackPlanReason
            : new ActivePlanReasonState { Plan = ActivePlan?.PlanId };
    }

    public PowerSourcePlanState GetPowerSourcePlanState()
        => RunCurrentPlanDecision(
            _ => PowerSourcePlans.RefreshState(Settings.ReadPowerPolicy().Override?.IsActive(DateTime.UtcNow) == true),
            () => PowerSourcePlans.Current);

    public PowerSourcePlanState SetPowerSourcePlanSwitch(bool enabled) => RunCurrentPlanDecision(epoch =>
    {
        PowerSourcePlans.SetEnabled(enabled, Settings.ReadPowerPolicy().Override?.IsActive(DateTime.UtcNow) == true);
        if (_lifecycle.IsCurrent(epoch)) HandlePowerSourcePlans(DateTime.UtcNow);
        return PowerSourcePlans.Current;
    }, () => PowerSourcePlans.Current);

    private bool TryBeginAutomationTick(out CancellationToken epoch)
    {
        lock (_epochGate)
        {
            if (_epochToken is { } current && _automationTickOwner != current && _lifecycle.IsCurrent(current))
            {
                _automationTickOwner = current;
                epoch = current;
                return true;
            }
        }

        epoch = default;
        return false;
    }

    private bool TryGetEpoch(out CancellationToken token)
    {
        lock (_epochGate)
        {
            if (_epochToken is CancellationToken current && _lifecycle.IsCurrent(current))
            {
                token = current;
                return true;
            }
        }

        token = default;
        return false;
    }

    private bool CallbackIsCurrent() => _lifecycle.IsStarted;

    private bool CanPublish() => CallbackIsCurrent();


    private bool ClearExpiredManualOverride(DateTime now, CancellationToken epoch)
    {
        var currentOverride = Settings.ReadPowerPolicy().Override;
        if (currentOverride?.ExpiresAtUtc == null || currentOverride.ExpiresAtUtc > now || !_lifecycle.IsCurrent(epoch))
            return false;

        Settings.Update(state => state.Override = null);
        if (!_lifecycle.IsCurrent(epoch)) return false;
        _planGuard.ClearExpected("manualOverride");
        Automation.Reset();
        return true;
    }

    private void PublishActivePlanReason()
    {
        if (!CanPublish())
            return;
        var next = GetActivePlanReason();
        if (next == _lastPublishedPlanReason)
            return;
        _lastPublishedPlanReason = next;
        EnqueuePlanEvent(ActivePlanReasonChanged, next);
    }

    private void ReadActivePlanIfCurrent()
    {
        if (!CallbackIsCurrent()) return;
        var plan = Power.GetActivePlan();
        if (CallbackIsCurrent()) SetActivePlan(plan);
    }

    private void SetActivePlan(PowerPlan? current)
    {
        ActivePlan = current;
        EnqueuePlanEvent(ActivePlanChanged, current);
    }

    private static PlanChangeContext HistoryContext(
        PlanHistoryCategory category,
        string source,
        string reasonCode,
        params (string Key, string? Value)[] details)
        => new(
            category,
            source,
            reasonCode,
            details
                .Where(item => item.Value != null)
                .ToDictionary(item => item.Key, item => item.Value!, StringComparer.Ordinal));

    private static string Invariant(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string? Invariant(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture);

    private static string ToPlanKey(PlanId plan) => plan switch
    {
        PlanId.PowerSaver => "powerSaver",
        PlanId.Balanced => "balanced",
        PlanId.Performance => "performance",
        _ => "",
    };
}

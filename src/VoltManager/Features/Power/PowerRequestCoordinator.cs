using System.Globalization;
using VoltManager.Models;
using VoltManager.Performance;

namespace VoltManager.Services;

public sealed partial class PowerRequestCoordinator : IDisposable
{
    private readonly RestartableLifecycle _lifecycle = new();
    private readonly object _epochGate = new();
    private readonly AsyncLocal<CancellationToken?> _callbackEpoch = new();
    private readonly PowerPolicyPipeline _pipeline;
    private readonly Func<bool> _callbackIsCurrent;
    private readonly SettingsService Settings;
    private readonly PowerPlanService Power;
    private readonly PowerAwakeService Awake;
    private readonly AutomationEngine Automation;
    private readonly AppPowerProfileService AppProfiles;
    private readonly HeavyAppDetectionService HeavyApps;
    private readonly PowerSourcePlanService PowerSourcePlans;
    private readonly IdlePowerGuardService IdlePowerGuard;
    private readonly Func<ResourcePressureState?>? _resourcePressureState;
    private readonly PowerPlanGuardService _planGuard = new();

    private CancellationToken? _epochToken;
    private int _automationTickRunning;
    private double _lastAverageCpu;
    private volatile bool _hasMetrics;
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
        IdlePowerGuardService idlePowerGuard,
        Func<ResourcePressureState?> resourcePressureState)
    {
        Settings = settings;
        Power = power;
        Awake = awake;
        Automation = automation;
        AppProfiles = appProfiles;
        HeavyApps = heavyApps;
        PowerSourcePlans = powerSourcePlans;
        IdlePowerGuard = idlePowerGuard;
        _resourcePressureState = resourcePressureState;
        _callbackIsCurrent = CallbackIsCurrent;
        _pipeline = new PowerPolicyPipeline(
            HandlePowerSourcePlans,
            HandleIdlePowerGuard,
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
        CancellationToken token = _lifecycle.Start();
        lock (_epochGate)
            _epochToken = token;

        DateTime now = DateTime.UtcNow;
        ClearExpiredManualOverride(now);
        _planGuard.RefreshManualOverride(Settings.ReadPowerPolicy().Override, now);
        CurrentSamplingInterval = CpuAutomationSampleInterval();
        PublishCpuAutomationState(now);
    }

    public bool Stop()
    {
        lock (_epochGate)
            _epochToken = null;

        SetAppProfileKeepAwakeRequest(false);

        Interlocked.Exchange(ref _automationTickRunning, 0);
        return _lifecycle.Stop();
    }

    public void Dispose()
    {
        Stop();
        _lifecycle.Dispose();
    }

    public void ProcessMetrics(MetricsSnapshot metrics, DateTime nowUtc)
    {
        if (!TryGetEpoch(out CancellationToken epoch))
            return;

        _hasMetrics = true;

        if (Interlocked.Exchange(ref _automationTickRunning, 1) == 1)
            return;

        _callbackEpoch.Value = epoch;
        try
        {
            _lastAverageCpu = Automation.AddSample(metrics.Cpu, nowUtc);
            // Policy callbacks may synchronously change settings, so each stage reads its own snapshot.
            ClearExpiredManualOverride(nowUtc);
            _planGuard.RefreshManualOverride(Settings.ReadPowerPolicy().Override, nowUtc);
            SyncAppProfileKeepAwakeRequest(nowUtc);

            if (!CallbackIsCurrent())
                return;

            _pipeline.OnSample(metrics, nowUtc, _callbackIsCurrent);

            if (CallbackIsCurrent())
            {
                PublishCpuAutomationState(nowUtc);
                PublishActivePlanReason();
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Automation sample handling failed", ex);
        }
        finally
        {
            _callbackEpoch.Value = null;
            Interlocked.Exchange(ref _automationTickRunning, 0);
        }
    }

    public void UpdateSamplingPeriod(MonitorService monitor)
    {
        TimeSpan interval = CpuAutomationSampleInterval();
        if (interval == CurrentSamplingInterval)
        {
            PublishCpuAutomationState(DateTime.UtcNow);
            return;
        }

        CurrentSamplingInterval = interval;
        monitor.SetInterval(interval);
        Automation.Reset();
        PublishCpuAutomationState(DateTime.UtcNow);
    }

    public PowerPlan? RefreshActivePlanFromSystem(DateTime nowUtc)
    {
        if (!_lifecycle.IsStarted)
            return ActivePlan;

        var current = Power.GetActivePlan();
        current = ReassertExpectedPlanIfNeeded(current, nowUtc) ?? current;
        if (current?.Guid != ActivePlan?.Guid)
            SetActivePlan(current);
        return ActivePlan;
    }

    public bool SetManualOverride(
        PlanId plan,
        TimeSpan? duration,
        string source = "manual",
        string reasonCode = "manual_override")
    {
        if (!Power.SetActivePlan(
                plan,
                HistoryContext(
                    PlanHistoryCategory.Manual,
                    source,
                    reasonCode,
                    ("durationMinutes", duration?.TotalMinutes.ToString(CultureInfo.InvariantCulture)))))
            return false;

        _appProfileSession.End();
        _appProfileHistoryName = "";
        SetAppProfileKeepAwakeRequest(false);
        _heavyAppSession.End();
        _heavyAppHistoryName = "";
        _heavyAppHistoryKind = "";
        _heavyAppHistoryReason = "";

        var manualOverride = new ManualOverride
        {
            Plan = ToPlanKey(plan),
            ExpiresAtUtc = duration == null ? null : DateTime.UtcNow.Add(duration.Value),
        };
        Settings.Update(state => state.Override = manualOverride);
        _planGuard.SetExpected(plan, "manualOverride", ToPlanKey(plan));
        Automation.Reset();

        SetActivePlan(Power.GetActivePlan());
        if (CanPublish())
            ManualOverrideChanged?.Invoke(manualOverride);
        PublishCpuAutomationState(DateTime.UtcNow);
        PublishActivePlanReason();
        return true;
    }

    public void SetAutomaticMode()
    {
        Settings.Update(state =>
        {
            state.Override = null;
            state.MasterAutomationEnabled = true;
        });
        _planGuard.ClearExpected();
        _fallbackPlanReason = new ActivePlanReasonState { Plan = ActivePlan?.PlanId };
        Automation.Reset();
        if (CanPublish())
            ManualOverrideChanged?.Invoke(null);
        PublishCpuAutomationState(DateTime.UtcNow);
        PublishActivePlanReason();
    }

    public void ClearManualOverride()
    {
        if (Settings.ReadPowerPolicy().Override == null)
            return;

        Settings.Update(state => state.Override = null);
        _planGuard.ClearExpected("manualOverride");
        Automation.Reset();
        if (CanPublish())
            ManualOverrideChanged?.Invoke(null);
        PublishCpuAutomationState(DateTime.UtcNow);
        PublishActivePlanReason();
    }

    public HeavyAppDetectionState GetHeavyAppStatus() => HeavyApps.Current;
    public HeavyAppDetectionState RefreshHeavyAppDetection() => HeavyApps.Refresh();
    public AppPowerProfileState GetAppPowerProfileStatus() => AppProfiles.Current;
    public AppPowerProfileState RefreshAppPowerProfiles() => AppProfiles.Refresh();

    public bool IsProtectedWorkloadActive()
        => (_resourcePressureState?.Invoke()?.ProtectedWorkloadActive ?? false) || HeavyApps.Current.ProtectedWorkloadActive;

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
        => PowerSourcePlans.RefreshState(Settings.ReadPowerPolicy().Override?.IsActive(DateTime.UtcNow) == true);

    public PowerSourcePlanState SetPowerSourcePlanSwitch(bool enabled)
    {
        PowerSourcePlans.SetEnabled(enabled, Settings.ReadPowerPolicy().Override?.IsActive(DateTime.UtcNow) == true);
        HandlePowerSourcePlans(DateTime.UtcNow);
        return PowerSourcePlans.Current;
    }

    public IdlePowerGuardState SetIdlePowerGuardEnabled(bool enabled)
    {
        IdlePowerGuard.SetEnabled(enabled);
        ReevaluatePolicyPipeline(DateTime.UtcNow);
        return IdlePowerGuard.Current;
    }

    /// <summary>
    /// Runs the policy priority chain right away (e.g. so disabling a guard mid-session
    /// restores the plan without waiting for the next sample). Shares the tick gate with
    /// <see cref="ProcessMetrics"/>; if a tick is already running, the next one handles it.
    /// </summary>
    private void ReevaluatePolicyPipeline(DateTime nowUtc)
    {
        // Before the first sample there are no metrics to evaluate; the first tick handles it.
        if (!_hasMetrics)
            return;
        if (!TryGetEpoch(out CancellationToken epoch))
            return;
        if (Interlocked.Exchange(ref _automationTickRunning, 1) == 1)
            return;

        _callbackEpoch.Value = epoch;
        try
        {
            ClearExpiredManualOverride(nowUtc);
            _planGuard.RefreshManualOverride(Settings.ReadPowerPolicy().Override, nowUtc);

            _pipeline.TryApply(nowUtc);

            if (CallbackIsCurrent())
                PublishActivePlanReason();
        }
        catch (Exception ex)
        {
            Logger.Error("Policy re-evaluation failed", ex);
        }
        finally
        {
            _callbackEpoch.Value = null;
            Interlocked.Exchange(ref _automationTickRunning, 0);
        }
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

    private bool CallbackIsCurrent()
        => _callbackEpoch.Value is CancellationToken token
            ? _lifecycle.IsCurrent(token)
            : _lifecycle.IsStarted;

    private bool CanPublish() => CallbackIsCurrent();


    private void ClearExpiredManualOverride(DateTime now)
    {
        var currentOverride = Settings.ReadPowerPolicy().Override;
        if (currentOverride?.ExpiresAtUtc == null || currentOverride.ExpiresAtUtc > now)
            return;

        Settings.Update(state => state.Override = null);
        _planGuard.ClearExpected("manualOverride");
        Automation.Reset();
        if (CanPublish())
            ManualOverrideChanged?.Invoke(null);
        PublishCpuAutomationState(now);
    }

    private void PublishActivePlanReason()
    {
        if (!CanPublish())
            return;
        var next = GetActivePlanReason();
        if (next == _lastPublishedPlanReason)
            return;
        _lastPublishedPlanReason = next;
        ActivePlanReasonChanged?.Invoke(next);
    }

    private void SetActivePlan(PowerPlan? current)
    {
        ActivePlan = current;
        if (CanPublish())
            ActivePlanChanged?.Invoke(current);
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

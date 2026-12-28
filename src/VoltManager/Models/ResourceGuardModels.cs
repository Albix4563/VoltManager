using System.Text.Json.Serialization;

namespace VoltManager.Models;

/// <summary>
/// After the user is idle (no keyboard/mouse input) for a configurable time,
/// switch to a frugal power plan. Restore on activity resume.
/// </summary>
public class IdlePowerGuardSettings
{
    internal IdlePowerGuardSettings DeepClone() => (IdlePowerGuardSettings)MemberwiseClone();

    public const int MinIdleMinutes = 1;
    public const int MaxIdleMinutes = 120;

    // Opt-in: idle plan changes can surprise users who leave long renders running
    // without keep-awake (CPU automation still covers load-based cases).
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("idleMinutes")] public int IdleMinutes { get; set; } = 10;
    [JsonPropertyName("targetPlan")] public PlanId TargetPlan { get; set; } = PlanId.PowerSaver;
    /// <summary>When true, only engage while running on battery.</summary>
    [JsonPropertyName("onlyOnBattery")] public bool OnlyOnBattery { get; set; } = true;

    public void Normalize()
    {
        IdleMinutes = Math.Clamp(IdleMinutes, MinIdleMinutes, MaxIdleMinutes);
        if (!Enum.IsDefined(TargetPlan))
            TargetPlan = PlanId.PowerSaver;
    }
}

public record IdlePowerGuardState
{
    [JsonPropertyName("enabled")] public bool Enabled { get; init; }
    [JsonPropertyName("active")] public bool Active { get; init; }
    [JsonPropertyName("idleMinutes")] public int IdleMinutes { get; init; } = 10;
    [JsonPropertyName("targetPlan")] public PlanId TargetPlan { get; init; } = PlanId.PowerSaver;
    [JsonPropertyName("onlyOnBattery")] public bool OnlyOnBattery { get; init; } = true;
    [JsonPropertyName("idleSeconds")] public double IdleSeconds { get; init; }
    [JsonPropertyName("inputAvailable")] public bool InputAvailable { get; init; } = true;
    [JsonPropertyName("onBattery")] public bool? OnBattery { get; init; }
    [JsonPropertyName("savedPlan")] public PlanId? SavedPlan { get; init; }
    // idle | active | waiting | disabled | battery_skip | no_input | manual_override
    [JsonPropertyName("message")] public string Message { get; init; } = "";
}

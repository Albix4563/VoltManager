using System.Text.Json;
using VoltManager.Models;

namespace VoltManager.Tests;

public sealed class RemovedLanSettingsCompatibilityTests
{
    [Fact]
    public void Old_LAN_settings_are_ignored_and_local_preferences_round_trip()
    {
        const string legacy = """
            {
                "lanRemoteControl": { "enabled": true, "allowShutdown": true },
                "language": "es",
                "closeToTray": false,
                "welcomeCompleted": true
            }
            """;

        AppSettings settings = Assert.IsType<AppSettings>(JsonSerializer.Deserialize<AppSettings>(legacy));
        JsonElement persisted = JsonSerializer.SerializeToElement(settings);

        Assert.False(persisted.TryGetProperty("lanRemoteControl", out _));
        Assert.Equal("es", persisted.GetProperty("language").GetString());
        Assert.False(persisted.GetProperty("closeToTray").GetBoolean());
        Assert.True(persisted.GetProperty("welcomeCompleted").GetBoolean());
    }
}

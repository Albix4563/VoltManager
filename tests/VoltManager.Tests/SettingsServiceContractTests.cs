using System.IO;
using System.Reflection;
using System.Text.Json;
using VoltManager.Models;
using VoltManager.Features.Settings;

namespace VoltManager.Tests;

public sealed class SettingsServiceContractTests
{
    [Theory]
    [InlineData("{\"enabled\":true,\"thresholdGb\":2,\"intervalMinutes\":60}")]
    [InlineData("true")]
    public void Retired_cleanup_preference_is_inert_when_loading_and_saving_old_settings(string cleaner)
    {
        TestSettings.Create(out string path);
        try
        {
            string legacy = $$"""
                {
                  "themeColor": "Blue",
                  "language": "es",
                  "closeToTray": false,
                  "widgets": { "enabled": false },
                  "planGuidMap": { "Balanced": "machine-guid" },
                  "createdPlanGuids": null,
                  "standbyAutoCleaner": {{cleaner}}
                }
                """;
            File.WriteAllText(path, legacy);

            var settings = new SettingsService(path);
            Assert.Equal(legacy, File.ReadAllText(path));
            Assert.Equal("es", settings.Current.Language);
            Assert.False(settings.Current.CloseToTray);
            Assert.Equal("machine-guid", settings.Current.PlanGuidMap["Balanced"]);

            settings.Update(state => state.StartMaximized = true);
            using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(path));
            Assert.False(saved.RootElement.TryGetProperty("standbyAutoCleaner", out _));
            Assert.False(saved.RootElement.TryGetProperty("widgets", out _));
            var reloaded = new SettingsService(path).Current;
            Assert.True(reloaded.StartMaximized);
            Assert.Equal("es", reloaded.Language);
            Assert.False(reloaded.CloseToTray);
            Assert.Equal("machine-guid", reloaded.PlanGuidMap["Balanced"]);
            Assert.Empty(reloaded.CreatedPlanGuids);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Theory]
    [InlineData(" HIGH ", "high")]
    [InlineData("Medium", "medium")]
    [InlineData("low", "low")]
    [InlineData("auto", "auto")]
    [InlineData("turbo", "auto")]
    [InlineData("", "auto")]
    public void AnimationLevel_IsNormalized(string input, string expected)
    {
        var settings = TestSettings.Create(out string path);
        try
        {
            settings.Update(state => state.AnimationLevel = input);

            Assert.Equal(expected, settings.Current.AnimationLevel);
            Assert.Equal(expected, new SettingsService(path).Current.AnimationLevel);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Theory]
    [InlineData(10d, 20d)]
    [InlineData(10.0000000001d, 10.0000000001d)]
    public void Rules_migration_replaces_only_exact_legacy_defaults(double oldThreshold, double expectedThreshold)
    {
        var settings = TestSettings.Create(out string path);
        try
        {
            settings.Update(state =>
            {
                state.Rules = AppSettings.DefaultRules();
                state.Rules[0].ThresholdPct = oldThreshold;
                state.Rules[1].ThresholdPct = 10;
                state.Rules[2].ThresholdPct = 50;
                foreach (var rule in state.Rules) rule.DurationMinutes = 1;
                state.PowerSourcePlan.UnpluggedMode = "unsupported";
            });

            var saved = new SettingsService(path).Current;
            Assert.Equal(expectedThreshold, saved.Rules.Single(rule => rule.Id == "saver").ThresholdPct);
            Assert.Equal("previous", saved.PowerSourcePlan.UnpluggedMode);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void Internal_readers_share_the_published_snapshot_and_writes_own_their_graph()
    {
        var settings = TestSettings.Create();
        var before = settings.ReadSnapshot;
        var observed = new List<AppSettings>();
        settings.SnapshotChanged += observed.Add;
        settings.SnapshotChanged += observed.Add;
        AppSettings? retainedDraft = null;

        settings.Update(draft =>
        {
            retainedDraft = draft;
            draft.Language = "it";
            draft.HeavyAppDetection.AlwaysGamePaths.Add(@"D:\Games\Example");
            draft.Rules[0].ThresholdPct = 25;
        });

        var after = settings.ReadSnapshot;
        Assert.NotSame(before, after);
        Assert.Same(after, settings.ReadSnapshot);
        Assert.Collection(observed, first => Assert.Same(after, first), second => Assert.Same(after, second));
        retainedDraft!.HeavyAppDetection.AlwaysGamePaths.Clear();
        retainedDraft.Rules[0].ThresholdPct = 99;
        Assert.Single(after.HeavyAppDetection.AlwaysGamePaths);
        Assert.Equal(25, after.Rules[0].ThresholdPct);
        Assert.Empty(before.HeavyAppDetection.AlwaysGamePaths);
        Assert.Equal(20, before.Rules[0].ThresholdPct);
    }

    [Fact]
    public void Current_ReturnsDetachedSnapshot()
    {
        var settings = TestSettings.Create(out string path);
        try
        {
            var snapshot = settings.Current;
            snapshot.Language = "it";
            snapshot.PlanGuidMap["PowerSaver"] = "snapshot-only";
            snapshot.CreatedPlanGuids.Add("aaaaaaaa-1111-2222-3333-444444444444");

            Assert.Equal("", settings.Current.Language);
            Assert.False(settings.Current.PlanGuidMap.ContainsKey("PowerSaver"));
            Assert.Empty(settings.Current.CreatedPlanGuids);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void LegacyRemovedThemeColorsAndCustomThemeColor_MigrateToBlueDefault()
    {
        var settings = TestSettings.Create(out string path);
        try
        {
            settings.Update(state => state.ThemeColor = AppThemeColor.Black);
            Assert.Equal(AppThemeColor.Black, new SettingsService(path).Current.ThemeColor);

            settings.Update(state => state.ThemeColor = AppThemeColor.White);
            Assert.Equal(AppThemeColor.White, new SettingsService(path).Current.ThemeColor);

            File.WriteAllText(path, "{\"themeColor\":\"red\",\"customThemeColor\":\"#FF00AA\",\"language\":\"it\"}");
            var migrated = new SettingsService(path).Current;

            Assert.Equal(AppThemeColor.Blue, migrated.ThemeColor);
            Assert.Equal("it", migrated.Language);
            string persistedJson = File.ReadAllText(path);
            Assert.Contains("\"themeColor\": \"blue\"", persistedJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"customThemeColor\"", persistedJson, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void Update_DoesNotPublishReplacementWhenPersistenceFails()
    {
        string root = Path.Combine(Path.GetTempPath(), "VoltManager.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string blockingParent = Path.Combine(root, "not-a-directory");
        File.WriteAllText(blockingParent, "block");
        var settings = new SettingsService(Path.Combine(blockingParent, "settings.json"));

        try
        {
            var replacement = new AppSettings { Language = "it" };

            Assert.ThrowsAny<IOException>(() => settings.Update(replacement));
            Assert.Equal("", settings.Current.Language);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Save_IsolatesFailingSettingsChangedSubscribers()
    {
        var settings = TestSettings.Create(out string path);
        try
        {
            int healthySubscriberCalls = 0;
            settings.SettingsChanged += _ => throw new InvalidOperationException("subscriber failure");
            settings.SettingsChanged += _ => healthySubscriberCalls++;

            settings.Save();

            Assert.Equal(1, healthySubscriberCalls);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void SettingsChanged_GivesEachSubscriberAnIndependentSnapshot()
    {
        var settings = TestSettings.Create(out string path);
        try
        {
            string? observedLanguage = null;
            settings.SettingsChanged += state => state.Language = "mutated-by-subscriber";
            settings.SettingsChanged += state => observedLanguage = state.Language;

            settings.Save();

            Assert.Equal("", observedLanguage);
            Assert.Equal("", settings.Current.Language);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public async Task ControlledUpdates_PreserveConcurrentIndependentChanges()
    {
        MethodInfo? update = typeof(SettingsService)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .SingleOrDefault(method =>
            {
                if (method.Name != nameof(SettingsService.Update)) return false;
                ParameterInfo[] parameters = method.GetParameters();
                return parameters.Length == 1 && parameters[0].ParameterType == typeof(Action<AppSettings>);
            });

        Assert.NotNull(update);

        var settings = TestSettings.Create(out string path);
        try
        {
            const int updateCount = 24;
            using var start = new ManualResetEventSlim(false);
            Task[] tasks = Enumerable.Range(0, updateCount)
                .Select(index => Task.Run(() =>
                {
                    start.Wait();
                    Action<AppSettings> mutation = state =>
                        state.PlanGuidMap[$"plan-{index}"] = $"guid-{index}";
                    update!.Invoke(settings, [mutation]);
                }))
                .ToArray();

            start.Set();
            await Task.WhenAll(tasks);

            var snapshot = settings.Current;
            Assert.Equal(updateCount, snapshot.PlanGuidMap.Count);
            for (int index = 0; index < updateCount; index++)
                Assert.Equal($"guid-{index}", snapshot.PlanGuidMap[$"plan-{index}"]);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void LegacyFixture_MigratesWithoutLosingUserPreferences()
    {
        string path = CopyFixtureToIsolatedSettings("legacy-settings.json");
        string root = Path.GetDirectoryName(path)!;
        try
        {
            var loaded = new SettingsService(path).Current;

            Assert.False(loaded.CloseToTray);
            Assert.True(loaded.StartWithWindows);
            Assert.False(loaded.MasterAutomationEnabled);
            Assert.Equal("it", loaded.Language);
            Assert.Equal("inter", loaded.Font);
            Assert.Equal("Albix4563/VoltManager", loaded.UpdateRepo);
            Assert.Equal(50, loaded.PowerSourcePlan.LowBatteryThresholdPercent);
            Assert.Equal("stable", loaded.AutoUpdates.UpdateChannel);
            Assert.Equal(30, loaded.AutoUpdates.IntervalMinutes);
            Assert.Equal(20, loaded.Rules.Single(rule => rule.Id == "saver").ThresholdPct);

            string migratedJson = File.ReadAllText(path);
            Assert.DoesNotContain("\"theme\":", migratedJson, StringComparison.Ordinal);
            Assert.Contains("\"themeColor\"", migratedJson, StringComparison.Ordinal);
            Assert.Contains("\"closeToTray\": false", migratedJson, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Empty_automation_rules_remain_empty_after_load()
    {
        string root = Path.Combine(Path.GetTempPath(), "VoltManager.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "settings.json");
        try
        {
            File.WriteAllText(path, "{\"rules\":[]}");

            var loaded = new SettingsService(path).Current;

            Assert.Empty(loaded.Rules);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CorruptFixture_IsBackedUpAndDefaultsAreRecovered()
    {
        string path = CopyFixtureToIsolatedSettings("corrupt-settings.json");
        string root = Path.GetDirectoryName(path)!;
        try
        {
            string original = File.ReadAllText(path);

            var loaded = new SettingsService(path).Current;

            Assert.Equal(AppThemeColor.Blue, loaded.ThemeColor);
            Assert.True(loaded.CloseToTray);
            Assert.Equal("", loaded.Language);
            Assert.True(File.Exists(path + ".corrupt"));
            Assert.Equal(original, File.ReadAllText(path + ".corrupt"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Removed_font_falls_back_to_inter_without_losing_other_settings_and_kept_font_stays()
    {
        string root = Path.Combine(Path.GetTempPath(), "VoltManager.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string removedPath = Path.Combine(root, "removed.json");
            File.WriteAllText(removedPath, """{ "font": "georgia", "language": "es", "closeToTray": false }""");
            var removed = new SettingsService(removedPath).Current;
            Assert.Equal("inter", removed.Font);
            Assert.Equal("es", removed.Language);
            Assert.False(removed.CloseToTray);

            string keptPath = Path.Combine(root, "kept.json");
            File.WriteAllText(keptPath, """{ "font": "verdana", "language": "en", "closeToTray": false }""");
            var kept = new SettingsService(keptPath).Current;
            Assert.Equal("verdana", kept.Font);
            Assert.Equal("en", kept.Language);
            Assert.False(kept.CloseToTray);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CopyFixtureToIsolatedSettings(string fixtureName)
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Settings", fixtureName);
        Assert.True(File.Exists(source), $"Fixture missing: {source}");

        string root = Path.Combine(Path.GetTempPath(), "VoltManager.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string destination = Path.Combine(root, "settings.json");
        File.Copy(source, destination);
        return destination;
    }
}

using System.IO;
using System.Text.Json;
using VoltManager.Features.Settings;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.WebView;
using VoltManager.WebView.Rpc;

namespace VoltManager.Tests;

public sealed class SettingsImportTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"note\":true,\"colors\":[]}")]
    [InlineData("{\"language\":\"es\",\"theme\":\"dark\",\"font\":\"consolas\"}")]
    public async Task Unknown_backup_keeps_disk_and_runtime_unchanged(string json)
    {
        using var sample = new ImportFixture();
        string original = File.ReadAllText(sample.SettingsPath);
        await Assert.ThrowsAsync<ArgumentException>(() => sample.ImportAsync(json));
        Assert.Equal(original, File.ReadAllText(sample.SettingsPath));
        Assert.Equal("en", sample.Locale.CurrentLanguage);
        Assert.Equal(0, sample.Changes);
        Assert.Equal(0, sample.Refreshes);
    }

    [Fact]
    public async Task Imported_language_is_visible_to_getSettings_and_language_event_without_restarting()
    {
        using var sample = new ImportFixture();
        var languages = new List<string>();
        sample.Locale.LanguageChanged += (language, _) => languages.Add(language);

        await sample.ImportAsync(sample.ExportShape("es-MX"));

        using var response = JsonDocument.Parse(JsonSerializer.Serialize(
            await sample.Handler.HandleAsync("getSettings", default, CancellationToken.None), BridgeRpc.JsonOpts));
        Assert.Equal("es", sample.Settings.Current.Language);
        Assert.Equal("es", response.RootElement.GetProperty("resolvedLanguage").GetString());
        Assert.Equal("es-ES", response.RootElement.GetProperty("resolvedLocale").GetString());
        Assert.Equal("es", Assert.Single(languages));
    }

    private sealed class ImportFixture : IDisposable, IBridgeFileDialogService
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "VoltManager.SettingsImport.Tests", Guid.NewGuid().ToString("N"));
        public readonly SettingsService Settings;
        public readonly SettingsRpcHandler Handler;
        public readonly LocalizationService Locale = new();
        public string SettingsPath => Path.Combine(_root, "profile", "settings.json");
        private string ImportPath => Path.Combine(_root, "incoming.json");
        public int Changes;
        public int Refreshes;

        internal ImportFixture()
        {
            Settings = new SettingsService(SettingsPath);
            Settings.Update(state =>
            {
                state.Language = "en";
                state.ThemeColor = AppThemeColor.Black;
                state.StartMaximized = true;
                state.CloseToTray = false;
                state.PlanGuidMap["balanced"] = "machine-local-test-guide";
                state.AutoShutdown.Time = "16:30";
                state.AutoUpdates.SkippedVersion = "1.0.8";
            });
            Locale.Initialize(Settings.Current);
            Settings.SettingsChanged += _ => Changes++;
            Handler = new SettingsRpcHandler(Settings, Locale,
                new SettingsRpcActions(() => new { color = "black" }, () => Array.Empty<string>(),
                    () => Refreshes++, () => Refreshes++, () => { }, () => false, value => value,
                    () => DateTime.UnixEpoch), this);
        }

        public string ExportShape(string language) => JsonSerializer.Serialize(
            new AppSettings { Language = language, ThemeColor = AppThemeColor.White },
            SettingsStore.JsonOptions);

        public Task<object?> ImportAsync(string json, CancellationToken cancellationToken = default)
        {
            File.WriteAllText(ImportPath, json);
            return Handler.HandleAsync("importSettings", default, cancellationToken);
        }

        public Task<string?> OpenFileAsync(BridgeOpenFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult<string?>(ImportPath);
        public Task<string?> SaveFileAsync(BridgeSaveFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult<string?>(ImportPath);
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}

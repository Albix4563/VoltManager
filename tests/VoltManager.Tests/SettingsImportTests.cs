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
    [InlineData("{\"masterAutomationEnabled\":true,\"rules\":[null],\"updateRepo\":\"Albix4563/VoltManager\"}")]
    [InlineData("{\"masterAutomationEnabled\":true,\"rules\":[],\"updateRepo\":\"Albix4563/VoltManager\",\"language\":123}")]
    [InlineData("{\"masterAutomationEnabled\":false,\"rules\":{}}")]
    [InlineData("{\"rules\":[")]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task Unknown_backup_keeps_disk_and_runtime_unchanged(string json)
    {
        using var sample = new ImportFixture();
        var files = sample.ProfileFileSnapshot();
        var error = await Assert.ThrowsAsync<ArgumentException>(() => sample.ImportAsync(json));
        Assert.Equal(sample.Locale.T("Error_InvalidBackupFile"), error.Message);
        Assert.Equal(files, sample.ProfileFileSnapshot());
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

    [Fact]
    public async Task Export_roundtrip_keeps_a_reimportable_preimport_copy_after_later_writes()
    {
        using var sample = new ImportFixture();
        using var exportSource = new ImportFixture();
        exportSource.Settings.Update(state =>
        {
            state.Language = "es";
            state.ThemeColor = AppThemeColor.White;
            state.CloseToTray = true;
            state.PlanGuidMap["balanced"] = "foreign-test-plan";
            state.CreatedPlanGuids = new() { "bbbbbbbb-1111-2222-3333-444444444444" };
        });
        await exportSource.Handler.HandleAsync("exportSettings", default, CancellationToken.None);
        string previousJson = File.ReadAllText(sample.SettingsPath);
        bool observedBeforeLanguageEvent = false;
        sample.Locale.LanguageChanged += (_, _) =>
            observedBeforeLanguageEvent |= Directory.Exists(sample.BackupFolder) && Directory.GetFiles(sample.BackupFolder).Length == 1;

        var result = ToResult(await sample.ImportAsync(File.ReadAllText(exportSource.ImportPath)));

        Assert.True(result.GetProperty("success").GetBoolean());
        Assert.True(observedBeforeLanguageEvent);
        string safetyCopy = result.GetProperty("backupPath").GetString()!;
        Assert.Equal(sample.BackupFolder, Path.GetDirectoryName(safetyCopy));
        Assert.Equal(previousJson, File.ReadAllText(safetyCopy));
        Assert.Equal(AppThemeColor.White, sample.Settings.Current.ThemeColor);
        Assert.Equal("machine-local-test-guide", sample.Settings.Current.PlanGuidMap["balanced"]);
        Assert.Equal("aaaaaaaa-1111-2222-3333-444444444444", Assert.Single(sample.Settings.Current.CreatedPlanGuids));
        Assert.Equal("16:30", sample.Settings.Current.AutoShutdown.Time);
        Assert.Equal("1.0.8", sample.Settings.Current.AutoUpdates.SkippedVersion);
        Assert.Equal(1, sample.Changes);
        Assert.Equal(2, sample.Refreshes);
        Assert.Equal(1, sample.JumpListChanges);
        sample.Settings.Update(state => state.CloseToTray = false);
        sample.Settings.Update(state => state.StartMaximized = false);
        Assert.Equal(previousJson, File.ReadAllText(safetyCopy));

        await sample.ImportAsync(File.ReadAllText(safetyCopy));

        Assert.Equal("en", sample.Locale.CurrentLanguage);
        Assert.Equal(AppThemeColor.Black, sample.Settings.Current.ThemeColor);
        Assert.True(sample.Settings.Current.StartMaximized);
        Assert.Equal(2, Directory.GetFiles(sample.BackupFolder, "*.json").Length);
        Assert.Equal(previousJson, File.ReadAllText(safetyCopy));
    }

    [Fact]
    public async Task Backup_restores_the_detected_system_language_when_the_preference_was_empty()
    {
        using var sample = new ImportFixture();
        sample.Settings.Update(state => state.Language = "");
        var originalCulture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("zh-CN");
            sample.Locale.Initialize(sample.Settings.Current);
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = originalCulture; }

        Assert.Equal("", sample.Settings.Current.Language);
        Assert.Equal("zh", sample.Locale.CurrentLanguage);
        var result = ToResult(await sample.ImportAsync(sample.ExportShape("es")));
        Assert.Equal("es", sample.Locale.CurrentLanguage);
        string previous = File.ReadAllText(result.GetProperty("backupPath").GetString()!);
        await sample.ImportAsync(previous);

        Assert.Equal("zh", sample.Settings.Current.Language);
        Assert.Equal("zh", sample.Locale.CurrentLanguage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Normalizing_the_backup_language_does_not_modify_a_failed_imports_live_settings(bool cancelRequest)
    {
        using var sample = new ImportFixture();
        sample.Settings.Update(state => state.Language = "");
        sample.Locale.SetLanguage("zh");
        string previous = File.ReadAllText(sample.SettingsPath);

        if (cancelRequest)
        {
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                sample.ImportAsync(sample.ExportShape("es"), cancel.Token));
            Assert.False(Directory.Exists(sample.BackupFolder));
        }
        else
        {
            string blocked = sample.SettingsPath + ".tmp";
            Directory.CreateDirectory(blocked);
            try
            {
                var error = await Assert.ThrowsAnyAsync<Exception>(() => sample.ImportAsync(sample.ExportShape("es")));
                Assert.True(error is IOException or UnauthorizedAccessException);
                string safetyCopy = File.ReadAllText(Assert.Single(Directory.GetFiles(sample.BackupFolder, "*.json")));
                Assert.Equal("zh", JsonSerializer.Deserialize<AppSettings>(safetyCopy, SettingsStore.JsonOptions)!.Language);
            }
            finally { Directory.Delete(blocked); }
        }

        Assert.Equal(previous, File.ReadAllText(sample.SettingsPath));
        Assert.Equal("", sample.Settings.Current.Language);
        Assert.Equal("zh", sample.Locale.CurrentLanguage);
    }

    [Fact]
    public async Task Imports_legacy_fixture_and_normalizes_existing_locales()
    {
        using var sample = new ImportFixture();
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Settings", "legacy-settings.json");
        var result = ToResult(await sample.ImportAsync(File.ReadAllText(fixture)));
        Assert.True(result.GetProperty("success").GetBoolean());
        Assert.Equal("it", sample.Locale.CurrentLanguage);
        Assert.Equal("it", sample.Settings.Current.Language);
        Assert.Equal("Albix4563/VoltManager", sample.Settings.Current.UpdateRepo);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unsupported")]
    public async Task Import_without_recognized_language_leaves_runtime_language_unchanged(string? language)
    {
        using var sample = new ImportFixture();
        // Keep a deliberate runtime-only choice to confirm an unusable incoming locale
        // does not replay a different persisted locale.
        sample.Locale.SetLanguage("zh");
        var json = System.Text.Json.Nodes.JsonNode.Parse(sample.ExportShape(language ?? ""))!.AsObject();
        if (language == null) json.Remove("language");
        await sample.ImportAsync(json.ToJsonString());
        Assert.Equal("zh", sample.Locale.CurrentLanguage);
        Assert.Equal("en", sample.Settings.Current.Language);
        Assert.Equal(0, sample.JumpListChanges);
    }

    [Fact]
    public async Task A_new_profile_without_a_main_file_still_gets_a_usable_backup()
    {
        using var sample = new ImportFixture(withExistingSettings: false);
        Assert.False(File.Exists(sample.SettingsPath));
        var result = ToResult(await sample.ImportAsync(sample.ExportShape("es")));
        string backupPath = result.GetProperty("backupPath").GetString()!;
        var backup = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(backupPath), SettingsStore.JsonOptions)!;
        Assert.Equal(AppThemeColor.Blue, backup.ThemeColor);
        Assert.Equal("es", sample.Locale.CurrentLanguage);
        Assert.Equal(AppThemeColor.White, sample.Settings.Current.ThemeColor);
    }

    [Fact]
    public async Task Blocking_the_preimport_backup_stops_the_transaction_before_main_write_or_language_change()
    {
        using var sample = new ImportFixture();
        File.WriteAllText(sample.BackupFolder, "temporary blocker");
        var files = sample.ProfileFileSnapshot();

        var error = await Assert.ThrowsAsync<IOException>(() => sample.ImportAsync(sample.ExportShape("es")));

        Assert.Equal(sample.Locale.T("Error_ImportBackupNotSaved"), error.Message);
        Assert.Equal(files, sample.ProfileFileSnapshot());
        AssertUnchanged(sample);
        File.Delete(sample.BackupFolder);
        Assert.True(ToResult(await sample.ImportAsync(sample.ExportShape("es"))).GetProperty("success").GetBoolean());
        Assert.Equal("es", sample.Locale.CurrentLanguage);
    }

    [Fact]
    public async Task Blocking_the_main_write_leaves_runtime_and_disk_state_unchanged_and_saves_the_rollback_copy()
    {
        using var sample = new ImportFixture();
        string original = File.ReadAllText(sample.SettingsPath);
        string blocked = sample.SettingsPath + ".tmp";
        Directory.CreateDirectory(blocked);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => sample.ImportAsync(sample.ExportShape("es")));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Equal(original, File.ReadAllText(sample.SettingsPath));
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(sample.BackupFolder))));
        AssertUnchanged(sample);

        Directory.Delete(blocked);
        await sample.ImportAsync(sample.ExportShape("es"));
        Assert.Equal("es", sample.Locale.CurrentLanguage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Picker_or_request_cancellation_is_inert(bool cancelRequest)
    {
        using var sample = new ImportFixture();
        var files = sample.ProfileFileSnapshot();
        if (cancelRequest)
        {
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sample.ImportAsync(sample.ExportShape("es"), cancel.Token));
        }
        else
        {
            sample.SelectInput = false;
            var result = ToResult(await sample.ImportAsync(sample.ExportShape("es")));
            Assert.True(result.GetProperty("cancelled").GetBoolean());
        }

        Assert.Equal(files, sample.ProfileFileSnapshot());
        AssertUnchanged(sample);
    }

    [Fact]
    public async Task Import_serializes_backup_and_commit_against_a_concurrent_settings_update()
    {
        var beforeMainReplace = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrentEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var unblockReplace = new ManualResetEventSlim(false);
        bool watchReplace = false;
        using var sample = new ImportFixture(replaceFile: (source, destination, backup) =>
        {
            if (watchReplace)
            {
                beforeMainReplace.TrySetResult();
                if (!unblockReplace.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("Test did not release persistence.");
            }
            File.Replace(source, destination, backup);
        });
        watchReplace = true;
        string original = File.ReadAllText(sample.SettingsPath);
        Task<object?> importing = Task.Run(() => sample.ImportAsync(sample.ExportShape("es")));
        Task competing = Task.CompletedTask;
        try
        {
            await beforeMainReplace.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(sample.BackupFolder))));
            competing = Task.Run(() =>
            {
                concurrentEntered.TrySetResult();
                sample.Settings.Update(state => state.PlanGuidMap["new-machine-plan"] = "test-marker");
            });
            await concurrentEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(competing.IsCompleted);
        }
        finally
        {
            unblockReplace.Set();
            await Task.WhenAll(importing, competing).WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal("test-marker", sample.Settings.Current.PlanGuidMap["new-machine-plan"]);
        Assert.Equal("es", sample.Settings.Current.Language);
        Assert.Equal("es", sample.Locale.CurrentLanguage);
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(sample.BackupFolder))));
    }

    private static JsonElement ToResult(object? result) => JsonSerializer.SerializeToElement(result, BridgeRpc.JsonOpts);

    private static void AssertUnchanged(ImportFixture sample)
    {
        Assert.Equal("en", sample.Locale.CurrentLanguage);
        Assert.Equal("en", sample.Settings.Current.Language);
        Assert.Equal(AppThemeColor.Black, sample.Settings.Current.ThemeColor);
        Assert.Equal(0, sample.Changes);
        Assert.Equal(0, sample.Refreshes);
        Assert.Equal(0, sample.JumpListChanges);
    }

    private sealed class ImportFixture : IDisposable, IBridgeFileDialogService
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "VoltManager.SettingsImport.Tests", Guid.NewGuid().ToString("N"));
        public readonly SettingsService Settings;
        public readonly SettingsRpcHandler Handler;
        public readonly LocalizationService Locale = new();
        public string SettingsPath => Path.Combine(_root, "profile", "settings.json");
        public string ImportPath => Path.Combine(_root, "incoming.json");
        public string BackupFolder => Path.Combine(_root, "profile", SettingsStore.ImportBackupFolder);
        public bool SelectInput = true;
        public int Changes;
        public int Refreshes;
        public int JumpListChanges;

        internal ImportFixture(bool withExistingSettings = true, Action<string, string, string>? replaceFile = null)
        {
            Directory.CreateDirectory(_root);
            Settings = replaceFile == null ? new SettingsService(SettingsPath) : new SettingsService(SettingsPath, replaceFile);
            if (withExistingSettings) Settings.Update(state =>
            {
                state.Language = "en";
                state.ThemeColor = AppThemeColor.Black;
                state.StartMaximized = true;
                state.CloseToTray = false;
                state.PlanGuidMap["balanced"] = "machine-local-test-guide";
                state.CreatedPlanGuids.Add("aaaaaaaa-1111-2222-3333-444444444444");
                state.AutoShutdown.Time = "16:30";
                state.AutoUpdates.SkippedVersion = "1.0.8";
            });
            Locale.Initialize(Settings.Current);
            Settings.SettingsChanged += _ => Interlocked.Increment(ref Changes);
            Handler = new SettingsRpcHandler(Settings, Locale,
                new SettingsRpcActions(() => new { color = "black" }, () => Array.Empty<string>(),
                    () => Refreshes++, () => Refreshes++, () => JumpListChanges++, () => false, value => value,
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

        public string[] ProfileFileSnapshot()
            => Directory.EnumerateFiles(Path.GetDirectoryName(SettingsPath)!, "*", SearchOption.AllDirectories)
                .Order().Select(file => file + ":" + File.ReadAllText(file)).ToArray();

        public Task<string?> OpenFileAsync(BridgeOpenFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult(SelectInput ? ImportPath : null);
        public Task<string?> SaveFileAsync(BridgeSaveFileRequest request, CancellationToken cancellationToken)
            => Task.FromResult<string?>(ImportPath);
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}

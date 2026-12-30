using System.IO;
using VoltManager.Localization;
using VoltManager.Models;
using VoltManager.Host;

namespace VoltManager.Features.Settings;

internal readonly record struct PowerPolicySettings(
    bool MasterAutomationEnabled,
    bool AppProfilesEnabled,
    bool HeavyAppDetectionEnabled,
    ManualOverride? Override);

public class SettingsService
{
    private readonly SettingsStore _store;
    private readonly object _lock = new();
    private AppSettings _current;

    /// <summary>
    /// Returns a detached snapshot of the persisted settings state.
    /// Mutations must go through one of the Update overloads.
    /// </summary>
    public AppSettings Current => ReadSnapshot.DeepClone();

    // The published graph belongs to the service. Internal readers may retain it,
    // but must use Update or a detached copy for any changes.
    internal AppSettings ReadSnapshot => Volatile.Read(ref _current);

    internal PowerPolicySettings ReadPowerPolicy()
    {
        var snapshot = ReadSnapshot;
        return new PowerPolicySettings(
            snapshot.MasterAutomationEnabled,
            snapshot.AppPowerProfiles.Enabled,
            snapshot.HeavyAppDetection.Enabled,
            snapshot.Override?.DeepClone());
    }

    /// <summary>
    /// Raised after settings have been successfully persisted. Each subscriber receives
    /// its own detached snapshot; one subscriber failure does not block the others.
    /// </summary>
    public event Action<AppSettings>? SettingsChanged;

    internal event Action<AppSettings>? SnapshotChanged;

    public SettingsService(string? path = null)
        : this(path, static (source, destination, backup) => File.Replace(source, destination, backup))
    {
    }

    internal SettingsService(string? path, Action<string, string, string> replaceFile)
    {
        _store = new SettingsStore(path ?? Path.Combine(
            ValidationEnvironment.ApplicationDataRoot, "VoltManager", "settings.json"), replaceFile);
        _current = _store.Load(out bool needsThemeMigrationSave);
        if (needsThemeMigrationSave)
            Save();
    }

    public static void NormalizeHeavyAppDetectionSettings(HeavyAppDetectionSettings settings)
        => AppSettings.NormalizeHeavyAppDetectionSettings(settings);

    public void Save() => Commit(null, null);

    private void NotifySettingsChanged(AppSettings snapshot)
    {
        NotifySubscribers(SnapshotChanged, snapshot, clone: false);
        NotifySubscribers(SettingsChanged, snapshot, clone: true);
    }

    private static void NotifySubscribers(Action<AppSettings>? handlers, AppSettings snapshot, bool clone)
    {
        foreach (Action<AppSettings> subscriber in handlers?.GetInvocationList() ?? [])
        {
            try
            {
                subscriber(clone ? snapshot.DeepClone() : snapshot);
            }
            catch (Exception ex)
            {
                Logger.Error("SettingsChanged subscriber failed", ex);
            }
        }
    }

    public void Update(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Commit(settings, null);
    }

    public void Update(Action<AppSettings> mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        Commit(null, mutation);
    }

    internal string Import(AppSettings imported, string activeLanguage, CancellationToken cancellationToken)
    {
        AppSettings snapshot;
        string backupPath;
        lock (_lock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppSettings previous = _current;
            var draft = imported.DeepClone();
            SettingsImport.PreserveRuntimeOwnedSettings(draft, previous.DeepClone());
            snapshot = draft.Normalize();
            AppSettings rollback = previous;
            if (string.IsNullOrWhiteSpace(previous.Language) && LanguageResolver.IsSupported(activeLanguage))
            {
                // A portable backup must restore what the user actually saw, not defer
                // to the language selected by a later import.
                rollback = previous.DeepClone();
                rollback.Language = LanguageResolver.Normalize(activeLanguage);
            }
            backupPath = _store.BackUpBeforeImport(rollback, cancellationToken);
            // Once the backup is published, finish the synchronous commit. A caller
            // cancellation must not misreport an import that was already written.
            PersistAndPublishUnsafe(snapshot);
        }

        NotifySettingsChanged(snapshot);
        return backupPath;
    }

    private void Commit(AppSettings? replacement, Action<AppSettings>? mutation)
    {
        AppSettings snapshot;
        lock (_lock)
        {
            var draft = (replacement ?? _current).DeepClone();
            mutation?.Invoke(draft);
            // A mutation callback can retain the draft or insert objects it owns.
            snapshot = (mutation == null ? draft : draft.DeepClone()).Normalize();
            PersistAndPublishUnsafe(snapshot);
        }

        NotifySettingsChanged(snapshot);
    }

    private void PersistAndPublishUnsafe(AppSettings snapshot)
    {
        _store.Persist(snapshot);
        Volatile.Write(ref _current, snapshot);
    }
}

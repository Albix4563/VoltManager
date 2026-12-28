using Microsoft.Win32;

namespace VoltManager.Services;

internal interface IStartupRegistryAccessor
{
    IReadOnlyList<(string Name, object? Value)> ReadValues(RegistryHive hive, RegistryView view, string keyPath);
    object? ReadValue(RegistryHive hive, RegistryView view, string keyPath, string valueName);
    void WriteValue(RegistryHive hive, RegistryView view, string keyPath, string valueName, byte[] state, RegistryValueKind kind);
    StartupRegistryValue? ReadStoredValue(RegistryHive hive, RegistryView view, string keyPath, string valueName);
    bool TryWriteStringValueIfAbsent(RegistryHive hive, RegistryView view, string keyPath, string valueName, string command);
    bool TryRestoreApprovalIfMatches(RegistryHive hive, RegistryView view, string keyPath,
        string valueName, byte[] expectedState, StartupRegistryValue? original);
    bool TryDeleteStringValueIfMatches(RegistryHive hive, RegistryView view, string keyPath, string valueName, string expectedCommand);
}

internal readonly record struct StartupRegistryValue(object? Value, RegistryValueKind Kind);

internal sealed class WindowsStartupRegistryAccessor : IStartupRegistryAccessor
{
    public IReadOnlyList<(string Name, object? Value)> ReadValues(RegistryHive hive, RegistryView view, string keyPath)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(keyPath);
        return key == null
            ? Array.Empty<(string Name, object? Value)>()
            : key.GetValueNames().Select(name => (name, key.GetValue(name))).ToList();
    }

    public object? ReadValue(RegistryHive hive, RegistryView view, string keyPath, string valueName)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(keyPath);
        return key?.GetValue(valueName);
    }

    public void WriteValue(RegistryHive hive, RegistryView view, string keyPath, string valueName, byte[] state, RegistryValueKind kind)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.CreateSubKey(keyPath, writable: true)
            ?? throw new InvalidOperationException("Impossibile aprire la chiave di approvazione dell'avvio.");
        key.SetValue(valueName, state, kind);
    }

    public StartupRegistryValue? ReadStoredValue(RegistryHive hive, RegistryView view, string keyPath, string valueName)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(keyPath);
        if (key == null || !key.GetValueNames().Any(name =>
            string.Equals(name, valueName, StringComparison.OrdinalIgnoreCase)))
            return null;

        return new StartupRegistryValue(
            key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames),
            key.GetValueKind(valueName));
    }

    public bool TryWriteStringValueIfAbsent(RegistryHive hive, RegistryView view, string keyPath, string valueName, string command)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.CreateSubKey(keyPath, writable: true)
            ?? throw new InvalidOperationException("Impossibile aprire la chiave di avvio utente.");
        // Best-effort non-atomic precheck: a concurrent writer can still win
        // between GetValueNames and SetValue; verified Windows CAS is unavailable.
        if (key.GetValueNames().Any(name => string.Equals(name, valueName, StringComparison.OrdinalIgnoreCase)))
            return false;
        key.SetValue(valueName, command, RegistryValueKind.String);
        return true;
    }

    public bool TryRestoreApprovalIfMatches(RegistryHive hive, RegistryView view, string keyPath,
        string valueName, byte[] expectedState, StartupRegistryValue? original)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(keyPath, writable: true);
        if (key == null)
            return original == null;

        bool exists = key.GetValueNames().Any(name => string.Equals(name, valueName, StringComparison.OrdinalIgnoreCase));
        StartupRegistryValue? current = exists
            ? new StartupRegistryValue(key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames),
                key.GetValueKind(valueName)) : null;

        if (SameValue(current, original)) return true;
        if (current is not { Kind: RegistryValueKind.Binary, Value: byte[] bytes } ||
            !bytes.SequenceEqual(expectedState))
            return false;

        if (original == null)
            key.DeleteValue(valueName, throwOnMissingValue: false);
        else if (original.Value.Value != null)
            key.SetValue(valueName, original.Value.Value, original.Value.Kind);
        else
            return false;
        return true;
    }

    private static bool SameValue(StartupRegistryValue? actual, StartupRegistryValue? expected)
    {
        if (actual == null || expected == null) return actual == null && expected == null;
        if (actual.Value.Kind != expected.Value.Kind) return false;
        return (actual.Value.Value, expected.Value.Value) switch
        {
            (byte[] x, byte[] y) => x.SequenceEqual(y),
            (string[] x, string[] y) => x.SequenceEqual(y),
            (object x, object y) => x.Equals(y),
            (null, null) => true,
            _ => false,
        };
    }

    public bool TryDeleteStringValueIfMatches(RegistryHive hive, RegistryView view, string keyPath, string valueName, string expectedCommand)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(keyPath, writable: true);
        if (key == null)
            return true;

        if (!key.GetValueNames().Any(name => string.Equals(name, valueName, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (key.GetValueKind(valueName) != RegistryValueKind.String ||
            !string.Equals(key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                expectedCommand, StringComparison.Ordinal))
            return false;

        key.DeleteValue(valueName, throwOnMissingValue: false);
        return true;
    }
}

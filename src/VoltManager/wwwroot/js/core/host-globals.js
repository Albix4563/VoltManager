/**
 * Explicit allowlist for globals published on window.
 * Only names read from outside the ES module graph (C# host, WindowsHarness, classic theme.js).
 */
const PERMANENT = new Set([
    // src/VoltManager/Features/Updates/MainWindow.UpdateReady.cs, Shell/Validation/DashboardValidationAdapter.cs,
    // tests/VoltManager.WindowsHarness/Program.cs, SettingsIndexSmoke.cs, TrayLifecycleSmoke.cs, TrayReadiness.js
    'Host',
    // tests/VoltManager.WindowsHarness/Program.cs (window.I18n?.ready, I18n.setLang)
    'I18n',
    // tests/VoltManager.WindowsHarness/SettingsIndexSmoke.cs (window.VoltUiReorg?.ready)
    'VoltUiReorg',
    // tests/VoltManager.WindowsHarness/TrayLifecycleSmoke.cs (window.VoltSetup?.ready), TrayReadiness.js
    'VoltSetup',
    // src/VoltManager/Features/Updates/MainWindow.UpdateReady.cs, Shell/Validation/DashboardValidationAdapter.cs
    'VoltSystemInfo',
    // src/VoltManager/Features/Updates/MainWindow.UpdateReady.cs, Shell/Validation/DashboardValidationAdapter.cs,
    // tests/VoltManager.WindowsHarness/SettingsIndexSmoke.cs, TrayLifecycleSmoke.cs, TrayReadiness.js
    '__voltSettings',
    // src/VoltManager/wwwroot/js/theme.js (fallback palette lookup)
    '__voltThemeCatalog',
    // src/VoltManager/wwwroot/js/theme.js, Shell/MainWindow.ThemeBootstrap.cs (writes bootstrap state)
    '__voltThemeState',
    // tests/VoltManager.WindowsHarness/TrayLifecycleSmoke.cs
    '__voltUiReorganizationLoaded',
]);

export function publish(name, value) {
    if (!PERMANENT.has(name)) {
        throw new Error(`Global "${name}" is not listed in core/host-globals.js`);
    }
    window[name] = value;
    return value;
}

export { PERMANENT };

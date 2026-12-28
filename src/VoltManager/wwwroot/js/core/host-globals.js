/**
 * Explicit allowlist for globals published on window.
 *
 * PERMANENT: read outside JS modules (C# host scripts, WindowsHarness, theme.js).
 * TRANSITIONAL: read by unconverted IIFE scripts; remove each entry when its last reader moves to ESM.
 */
const PERMANENT = new Set([
    // src/VoltManager/Features/Updates/MainWindow.UpdateReady.cs, Shell/Validation/DashboardValidationAdapter.cs,
    // tests/VoltManager.WindowsHarness/Program.cs, SettingsIndexSmoke.cs, TrayLifecycleSmoke.cs, TrayReadiness.js
    'Host',
    // tests/VoltManager.WindowsHarness/Program.cs (window.I18n?.ready, I18n.setLang)
    'I18n',
    // tests/VoltManager.WindowsHarness/SettingsIndexSmoke.cs (window.VoltUiReorg?.ready)
    'VoltUiReorg',
    // src/VoltManager/wwwroot/js/theme.js (fallback palette lookup and live state)
    '__voltThemeCatalog',
    '__voltThemeState',
]);

const TRANSITIONAL = new Set([
    // sections/automations/rules.js, sections/overview/settings-store.js, sections/settings/appearance-settings.js
    'VoltFont',
    // sections/monitoring/battery.js, sections/monitoring/metrics.js
    'VoltFx',
    // sections/settings/appearance-settings.js (includes hardwareTier/recommended/effective from perf-guard)
    'VoltAnimationLevel',
    // sections/power-plans/timeouts.js
    'VoltDom',
    // core/router.js, sections/automations/*, monitoring/*, overview/shell.js, power-plans/*, settings/*, widgets/catalog.js
    'VoltViewLifecycle',
    // core/router-feedback.js, sections/automations/scheduled.js, monitoring/*, overview/status.js, widgets/catalog.js
    'VoltResourceProfile',
    // core/reveal.js (reads prepareReveal)
    'VoltSettingsCore',
]);

export function publish(name, value) {
    if (!PERMANENT.has(name) && !TRANSITIONAL.has(name)) {
        throw new Error(`Global "${name}" is not listed in core/host-globals.js`);
    }
    window[name] = value;
    return value;
}

export { PERMANENT, TRANSITIONAL };

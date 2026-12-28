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
    // src/VoltManager/wwwroot/js/theme.js, Shell/MainWindow.ThemeBootstrap.cs
    '__voltThemeState',
    // src/VoltManager/Features/Updates/MainWindow.UpdateReady.cs, Shell/Validation/DashboardValidationAdapter.cs,
    // tests/VoltManager.WindowsHarness/TrayLifecycleSmoke.cs, TrayReadiness.js
    '__voltSettings',
    // src/VoltManager/Features/Updates/MainWindow.UpdateReady.cs, Shell/Validation/DashboardValidationAdapter.cs
    'VoltSystemInfo',
    // tests/VoltManager.WindowsHarness/TrayLifecycleSmoke.cs, TrayReadiness.js
    'VoltSetup',
]);

const TRANSITIONAL = new Set([
    // sections/automations/rules.js, sections/settings/appearance-settings.js
    'VoltFont',
    // sections/monitoring/battery.js, sections/monitoring/metrics.js (no readers left in OVERVIEW; retained for core/effects.js)
    'VoltFx',
    // sections/settings/appearance-settings.js (includes hardwareTier/recommended/effective from perf-guard)
    'VoltAnimationLevel',
    // core/router.js, sections/automations/*, monitoring/*, overview/shell.js, power-plans/*, settings/*, widgets/catalog.js
    'VoltViewLifecycle',
    // core/router-feedback.js, widgets/catalog.js
    'VoltResourceProfile',
    // core/reveal.js (reads prepareReveal)
    'VoltSettingsCore',
    // main.js
    'VoltSettingsStore',
    // core/router-actions.js, sections/power-plans/active-plan.js
    '__voltGamingMode',
    // sections/power-plans/active-plan.js
    '__voltBatteryChannel',
    // core/reveal.js, sections/settings/updates-modal.js
    '__welcome',
    // core/reveal.js, sections/power-plans/advanced-params.js
    'ExtraPlansCleanup',
    // tests/power-plan-setup-ui.test.mjs
    'VoltSetupReady',
    // core/router.js
    '__voltPowerScriptsLoaded',
    '__voltEnsurePowerScripts',
    // sections/overview/shell.js (published by sections/automations/scheduled.js)
    'VoltScheduledTab',
    // sections/overview/shell.js (published by sections/power-plans/active-plan.js)
    'openOverrideModal',
    // core/overlays/setup-extra-plans.js (published by sections/power-plans/plan-catalog.js)
    'VoltAdvanced',
]);

export function publish(name, value) {
    if (!PERMANENT.has(name) && !TRANSITIONAL.has(name)) {
        throw new Error(`Global "${name}" is not listed in core/host-globals.js`);
    }
    window[name] = value;
    return value;
}

export { PERMANENT, TRANSITIONAL };

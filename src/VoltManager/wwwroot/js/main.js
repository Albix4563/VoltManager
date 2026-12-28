import './core/bridge.js';
import { createI18n } from './i18n/index.js';
import { installLifecycle } from './core/lifecycle.js';
import './core/dom.js';
import './core/state.js';
import './core/router-lazy.js';

window.I18n = createI18n({ surface: 'dashboard' });
await window.I18n.ready;
installLifecycle(window);

const modules = [
    'js/core/font.js',
    'js/core/effects.js',
    'js/core/animation-level.js',
    'js/core/perf-guard.js',
    'js/sections/overview/settings-store.js',
    'js/sections/overview/shell.js',
    'js/sections/overview/brightness.js',
    'js/sections/monitoring/battery-history-request.js',
    'js/sections/monitoring/battery-chart.js',
    'js/sections/monitoring/battery.js',
    'js/sections/monitoring/metrics.js',
    'js/sections/monitoring/processes.js',
    'js/sections/power-plans/active-plan.js',
    'js/sections/power-plans/keep-awake.js',
    'js/sections/power-plans/history.js',
    'js/sections/automations/scheduled.js',
    'js/sections/system-tools/startup.js',
    'js/sections/settings/core.js',
    'js/sections/widgets/appearance-helpers.js',
    'js/sections/widgets/appearance.js',
    'js/sections/widgets/catalog.js',
    'js/sections/widgets/launcher.js',
    'js/sections/settings/updates-modal.js',
    'js/sections/settings/updates-section.js',
    'js/sections/settings/theme-chooser.js',
    'js/sections/settings/hotkeys.js',
    'js/sections/settings/appearance-settings.js',
    'js/sections/settings/preferences-tools.js',
    'js/core/overlays/welcome.js',
    'js/core/overlays/tour.js',
    'js/core/overlays/tips.js',
    'js/core/overlays/changelog.js',
    'js/core/overlays/setup.js',
    'js/core/overlays/setup-extra-plans.js',
    'js/sections/automations/app-profiles.js',
    'js/sections/automations/detection.js',
    'js/sections/automations/protections.js',
    'js/sections/automations/rules.js',
    'js/sections/overview/suggestions-rules.js',
    'js/sections/overview/energy-suggestions.js',
];

for (const path of modules) {
    await import(new URL(window.VM_ASSET_URL(path), document.baseURI).href);
}

const { bootRouter } = await import('./core/router.js');
bootRouter();
await import(new URL(window.VM_ASSET_URL('js/sections/system-tools/storage.js'), document.baseURI).href);
const { initOverviewStatus } = await import('./sections/overview/status.js');
initOverviewStatus();
void window.VoltSettingsStore?.loadSettings?.();
await import(new URL(window.VM_ASSET_URL('js/core/global-search-catalog.js'), document.baseURI).href);
await import(new URL(window.VM_ASSET_URL('js/core/global-search.js'), document.baseURI).href);

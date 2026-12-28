import { installBridge } from './core/bridge.js';
import { createI18n } from './i18n/index.js';
import { installLifecycle } from './core/lifecycle.js';
import { initDom } from './core/dom.js';
import './core/state.js';
import './core/router-lazy.js';
import { initFont } from './core/font.js';
import { initEffects } from './core/effects.js';
import { initAnimationLevel } from './core/animation-level.js';
import { initPerfGuard } from './core/perf-guard.js';

installBridge();
const i18n = createI18n({ surface: 'dashboard' });
await i18n.ready;
installLifecycle();
initDom();
initFont();
initEffects();
initAnimationLevel();
initPerfGuard();

// Startup order. Strings are scripts not converted to modules yet; functions are init…() of converted ones.
const startup = [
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
    'js/sections/settings/core.js',
    'js/sections/widgets/appearance-helpers.js',
    'js/sections/widgets/appearance.js',
    'js/sections/widgets/catalog.js',
    'js/sections/settings/updates-modal.js',
    'js/sections/settings/updates-section.js',
    'js/sections/settings/theme-chooser.js',
    'js/sections/settings/hotkeys.js',
    'js/sections/settings/appearance-settings.js',
    'js/sections/settings/preferences-tools.js',
    'js/core/overlays/welcome.js',
    'js/core/overlays/changelog.js',
    'js/core/overlays/setup.js',
    'js/core/overlays/setup-extra-plans.js',
    'js/sections/automations/app-profiles.js',
    'js/sections/automations/detection.js',
    'js/sections/automations/rules.js',
    'js/sections/overview/suggestions-rules.js',
    'js/sections/overview/energy-suggestions.js',
];

for (const step of startup) {
    if (typeof step === 'function') step();
    else await import(new URL(step, document.baseURI).href);
}

const { bootRouter } = await import('./core/router.js');
bootRouter();
const { initOverviewStatus } = await import('./sections/overview/status.js');
initOverviewStatus();
void window.VoltSettingsStore?.loadSettings?.();

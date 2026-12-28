import { installBridge } from './core/bridge.js';
import { createI18n } from './i18n/index.js';
import { installLifecycle } from './core/lifecycle.js';
import './core/state.js';
import './core/router-lazy.js';
import { initFont } from './core/font.js';
import { initEffects } from './core/effects.js';
import { initAnimationLevel } from './core/animation-level.js';
import { initPerfGuard } from './core/perf-guard.js';
import { initSettingsCore } from './sections/settings/core.js';
import { initWidgetsCatalog } from './sections/widgets/catalog.js';
import { initUpdatesModal } from './sections/settings/updates-modal.js';
import { initUpdatesSection } from './sections/settings/updates-section.js';
import { initThemeChooser } from './sections/settings/theme-chooser.js';
import { initHotkeys } from './sections/settings/hotkeys.js';
import { initAppearanceSettings } from './sections/settings/appearance-settings.js';
import { initPreferencesTools } from './sections/settings/preferences-tools.js';
import { initSettingsStore } from './sections/overview/settings-store.js';
import { initShell } from './sections/overview/shell.js';
import { initBrightness } from './sections/overview/brightness.js';
import { initBattery } from './sections/monitoring/battery.js';
import { initMetrics } from './sections/monitoring/metrics.js';
import { initProcesses } from './sections/monitoring/processes.js';
import { initWelcome } from './core/overlays/welcome.js';
import { initChangelog } from './core/overlays/changelog.js';
import { initSetup } from './core/overlays/setup.js';
import { initSetupExtraPlans } from './core/overlays/setup-extra-plans.js';
import { initEnergySuggestions } from './sections/overview/energy-suggestions.js';
import { initActivePlan } from './sections/power-plans/active-plan.js';
import { initPlanHistory } from './sections/power-plans/history.js';
import { initScheduled } from './sections/automations/scheduled.js';
import { initRules } from './sections/automations/rules.js';

installBridge();
const i18n = createI18n({ surface: 'dashboard' });
await i18n.ready;
installLifecycle();
initFont();
initEffects();
initAnimationLevel();
initPerfGuard();

// Startup order matters: it fixes the order of host subscriptions, settings hooks and lifecycle modules.
const startup = [
    initSettingsStore,
    initShell,
    initBrightness,
    initBattery,
    initMetrics,
    initProcesses,
    initActivePlan,
    initPlanHistory,
    initScheduled,
    initSettingsCore,
    initWidgetsCatalog,
    initUpdatesModal,
    initUpdatesSection,
    initThemeChooser,
    initHotkeys,
    initAppearanceSettings,
    initPreferencesTools,
    initWelcome,
    initChangelog,
    initSetup,
    initSetupExtraPlans,
    initRules,
    initEnergySuggestions,
];

for (const init of startup) init();

const { bootRouter } = await import('./core/router.js');
bootRouter();
const { initOverviewStatus } = await import('./sections/overview/status.js');
initOverviewStatus();
void window.VoltSettingsStore?.loadSettings?.();

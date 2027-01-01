import { installBridge } from './core/bridge.js';
import { initBridgeStatus } from './core/bridge-feedback.js';
import { publish } from './core/host-globals.js';
import { ui } from './core/ui.js';
import { createI18n } from './i18n/index.js';
import { installLifecycle } from './core/lifecycle.js';
import { initPerfGuard } from './core/perf-guard.js';
import { initUpdatesModal } from './sections/settings/updates-modal.js';
import { initUpdatesSection } from './sections/settings/updates-section.js';
import { initThemeChooser } from './sections/settings/theme-chooser.js';
import { initHotkeys } from './sections/settings/hotkeys.js';
import { initAppearanceSettings } from './sections/settings/appearance-settings.js';
import { initPreferencesTools } from './sections/settings/preferences-tools.js';
import { initSettingsStore } from './sections/settings/settings-recovery.js';
import { loadSettings } from './shared/settings-store.js';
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
import { bootRouter } from './core/router.js';
import { initOverviewStatus } from './sections/overview/status.js';
import { initUpdateSuspension } from './update-suspension.js';

installBridge();
const i18n = createI18n({ surface: 'dashboard' });
publish('I18n', i18n);
await i18n.ready;
initBridgeStatus();
installLifecycle();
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

publish('VoltUiReorg', ui);
bootRouter({ onBoot: () => publish('__voltUiReorganizationLoaded', true) });
initOverviewStatus();
initUpdateSuspension();
void loadSettings();

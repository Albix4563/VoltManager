/**
 * Automations orchestrator: CPU rules editor, shared power-feature core,
 * and registration on settings-store.
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId, setToggle } from '../../core/dom.js';
import { installLifecycle } from '../../core/lifecycle.js';
import { ui } from '../../core/ui.js';
import {
    saveSettings,
    saveSettingsNow as persistSettingsNow,
    registerLoadHook,
    registerSaveHook,
} from '../overview/settings-store.js';
import { createKeepAwake } from '../power-plans/keep-awake.js';
import { createAppProfiles } from './app-profiles.js';
import { createDetection } from './detection.js';

const RULE_IDS = ['saver', 'balanced', 'performance'];
const PLAN_IDS = ['powerSaver', 'balanced', 'performance'];

const LABEL_MAP = {
    'app-profile-sub': 'appProfileSub',
    'app-profile-main-title': 'appProfileToggle',
    'app-profile-main-sub': 'appProfileToggleSub',
    'app-profile-add-label': 'appProfileAdd',
    'app-profile-detected-label': 'appProfileDetected',
    'heavy-main-title': 'heavyToggle',
    'heavy-main-sub': 'heavyToggleSub',
    'heavy-app-target-title': 'heavyTarget',
    'heavy-app-target-sub': 'heavyTargetSub',
    'heavy-windows-title': 'heavyWindows',
    'heavy-windows-sub': 'heavyWindowsSub',
    'heavy-gamepaths-title': 'heavyGamePaths',
    'heavy-gamepaths-sub': 'heavyGamePathsSub',
    'heavy-resources-title': 'heavyResources',
    'heavy-resources-sub': 'heavyResourcesSub',
    'heavy-app-refresh-label': 'refresh',
    'heavy-app-detected-label': 'detected',
    'heavy-plan-powerSaver': 'plan_powerSaver',
    'heavy-plan-balanced': 'plan_balanced',
    'heavy-plan-performance': 'plan_performance',
    'keep-awake-toggle-title': 'keepToggle',
    'keep-awake-toggle-sub': 'keepToggleSub',
    'keep-awake-battery-title': 'keepBatteryGuard',
    'keep-awake-max-title': 'keepMaxDuration',
    'keep-awake-max-sub': 'keepMaxDurationSub',
    'keep-awake-max-unit': 'keepMaxMinutesUnit',
    'heavy-rules-always-title': 'heavyAlwaysTitle',
    'heavy-rules-always-sub': 'heavyAlwaysSub',
    'heavy-rules-always-add': 'heavyRulesAdd',
    'heavy-rules-never-title': 'heavyNeverTitle',
    'heavy-rules-never-sub': 'heavyNeverSub',
    'heavy-rules-never-add': 'heavyRulesAdd',
    'heavy-rules-priority-title': 'heavyPriorityTitle',
    'heavy-rules-priority-sub': 'heavyPrioritySub',
    'heavy-rules-priority-add': 'heavyRulesAdd',
};

function lang() {
    return I18n.getLang();
}

function tt(key) {
    return I18n.feature('power', key, lang());
}

function appNameFromPath(path) {
    const file = String(path || '').split(/[\\/]/).pop() || 'App';
    return file.replace(/\.[^.]+$/, '') || 'App';
}

export function optionHtml(id, titleKey, subKey, icon, on, accessible = false) {
    const tag = accessible ? 'button' : 'div';
    const attributes = accessible
        ? ` type="button" role="switch" aria-checked="${!!on}" aria-labelledby="${id}-title" aria-describedby="${id}-sub"`
        : '';
    return '<div class="heavy-app-option" id="pref-' + id + '"' + (id.endsWith('-battery') ? ' data-vm-laptop-only' : '') + '>' +
        '<div class="flex items-center gap-md">' +
        '<div class="w-11 h-11 rounded-xl bg-surface-container-lowest border border-white/5 flex items-center justify-center">' +
        '<span class="material-symbols-outlined text-secondary-container"' + (accessible ? ' aria-hidden="true"' : '') + '>' + icon + '</span>' +
        '</div><div><p class="text-body-md text-on-surface" id="' + id + '-title"></p>' +
        '<p class="text-label-sm text-on-surface-variant" id="' + id + '-sub"></p></div></div>' +
        '<' + tag + attributes + ' class="mini-toggle cursor-pointer" data-on="' + (on ? 'true' : 'false') + '" id="toggle-' + id + '">' +
        (accessible ? '<span class="mini-toggle-knob"></span>' : '<div class="mini-toggle-knob"></div>') +
        '</' + tag + '></div>';
}

function checkBatteryPresence() {
    ui.syncLaptopOnly?.();
}

function refreshPowerLabels() {
    Object.entries(LABEL_MAP).forEach(([id, key]) => {
        const el = byId(id);
        if (el) el.textContent = tt(key);
    });
}

function clamp(value, min, max, fallback) {
    const n = Number(value);
    if (!isFinite(n) || n < min || n > max) return fallback;
    return n;
}

let gamingWrites = Promise.resolve();

export function runGamingEdit(work) {
    const next = gamingWrites.then(work);
    gamingWrites = next.catch(() => {});
    return next;
}

export function initRules() {
    if (!Host.available) return;

    let settings = null;
    let rulesWired = false;
    gamingWrites = Promise.resolve();

    function ruleById(id) {
        return settings.rules.find(r => r.id === id);
    }

    function normalizeCpuAutomation() {
        if (!settings.cpuAutomation) settings.cpuAutomation = { sampleIntervalSeconds: 1 };
        const n = Number(settings.cpuAutomation.sampleIntervalSeconds);
        settings.cpuAutomation.sampleIntervalSeconds = Number.isFinite(n)
            ? Math.max(1, Math.min(60, Math.round(n)))
            : 1;
        return settings.cpuAutomation;
    }

    function loadIntoUi() {
        RULE_IDS.forEach(id => {
            const rule = ruleById(id);
            if (!rule) return;
            byId('rule-' + id + '-threshold').value = rule.thresholdPct;
            byId('rule-' + id + '-minutes').value = rule.durationMinutes;
            byId('rule-' + id + '-toggle').checked = rule.enabled;
        });
        byId('master-toggle').checked = settings.masterAutomationEnabled;
        const sampleInput = byId('cpu-sample-interval');
        if (sampleInput) sampleInput.value = normalizeCpuAutomation().sampleIntervalSeconds;
        powerFeatureModules.forEach(module => module.load?.(settings));
    }

    function saveSettingsNow() {
        return persistSettingsNow();
    }

    function scheduleSave() {
        saveSettings();
    }

    function wireUi() {
        RULE_IDS.forEach(id => {
            byId('rule-' + id + '-threshold').addEventListener('change', (e) => {
                const rule = ruleById(id);
                rule.thresholdPct = clamp(e.target.value, 1, 99, rule.thresholdPct);
                e.target.value = rule.thresholdPct;
                scheduleSave();
            });
            byId('rule-' + id + '-minutes').addEventListener('change', (e) => {
                const rule = ruleById(id);
                rule.durationMinutes = clamp(e.target.value, 1, 60, rule.durationMinutes);
                e.target.value = rule.durationMinutes;
                scheduleSave();
            });
            byId('rule-' + id + '-toggle').addEventListener('change', (e) => {
                ruleById(id).enabled = e.target.checked;
                scheduleSave();
            });
        });
        byId('master-toggle').addEventListener('change', (e) => {
            settings.masterAutomationEnabled = e.target.checked;
            scheduleSave();
        });
        const sampleInput = byId('cpu-sample-interval');
        if (sampleInput) {
            sampleInput.addEventListener('change', (e) => {
                const cfg = normalizeCpuAutomation();
                cfg.sampleIntervalSeconds = Math.round(clamp(e.target.value, 1, 60, cfg.sampleIntervalSeconds));
                e.target.value = cfg.sampleIntervalSeconds;
                scheduleSave();
            });
        }
    }

    const powerFeatureCore = {
        runGamingEdit,
        planIds: PLAN_IDS,
        lifecycle: installLifecycle(),
        tt,
        setToggle,
        optionHtml,
        refreshPowerLabels,
        checkBatteryPresence,
        scheduleSave,
        saveNow: saveSettingsNow,
        clamp,
        appNameFromPath,
    };
    const powerFeatureModules = [
        createKeepAwake(powerFeatureCore),
        createAppProfiles(powerFeatureCore),
        createDetection(powerFeatureCore),
    ];

    function activateLoadedSettings(loaded) {
        settings = loaded;
        loadIntoUi();
        if (!rulesWired) {
            rulesWired = true;
            wireUi();
        }
    }

    registerLoadHook(activateLoadedSettings);
    registerSaveHook(() => Promise.all(
        powerFeatureModules.map(module => module.refreshAfterSave?.()).filter(Boolean)
    ));

    document.addEventListener('langchanged', () => {
        refreshPowerLabels();
        powerFeatureModules.forEach(module => module.languageChanged?.());
    });

    document.addEventListener('click', (e) => {
        const header = e.target.closest('#view-power .vm-acc-header');
        if (!header) return;
        const item = header.closest('.vm-acc-item');
        if (item) item.dataset.open = item.dataset.open === 'true' ? 'false' : 'true';
    });
}

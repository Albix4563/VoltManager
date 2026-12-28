/**
 * Appearance settings orchestration: language, font, animation level,
 * powerSourcePlan host sync, settingsloaded/langchanged coordination, and prepareReveal.
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { getSettingsStore, currentSettings } from '../../core/state.js';
import { apply as applyFont, stackFor as fontStackFor } from '../../core/font.js';
import { exceedsHardwareLimit, resolveLevel } from '../../core/animation-level.js';
import { hardwareTier as perfHardwareTier, recommended as perfRecommended } from '../../core/perf-guard.js';
import { tr, showRiskConfirm, publishSettingsCore } from './core.js';
import { mountGlobalHotkeysUi, refreshLabels as refreshHotkeyLabels } from './hotkeys.js';
import { refreshLabels as refreshUpdatesModalLabels } from './updates-modal.js';
import {
    syncFromSettings as syncUpdatesFromSettings,
    refreshLabels as refreshUpdatesLabels,
    normalizeAutoUpdates,
    setChannelUi,
} from './updates-section.js';
import {
    mountWidgetsUi,
    ensureBootstrapped as ensureWidgetsBootstrapped,
    refreshForLang as refreshWidgetsForLang,
    prepareReveal as prepareWidgetsReveal,
} from '../widgets/catalog.js';
import { mountWidgetAppearanceUi } from '../widgets/appearance.js';
import {
    normalizeThemeColor,
    wireThemeChooser,
    refreshForLang as refreshThemeForLang,
} from './theme-chooser.js';

function animText(key) {
    return tr(key, key);
}

function animationLevelText(level) {
    if (level === 'low') return animText('set_animation_low');
    if (level === 'high') return animText('set_animation_high');
    return animText('set_animation_medium');
}

function animationHardwareTier() {
    return perfHardwareTier()
        || document.documentElement.dataset.hwTier
        || null;
}

function refreshAnimationLevelUi() {
    const select = document.getElementById('animation-level-select');
    const note = document.getElementById('animation-level-note');
    if (!select) return;
    const settings = currentSettings();
    const setting = settings && ['auto', 'low', 'medium', 'high'].includes(settings.animationLevel)
        ? settings.animationLevel
        : 'auto';
    const recommended = perfRecommended();
    const autoOption = select.querySelector('option[value="auto"]');
    if (autoOption) {
        autoOption.textContent = animText('set_animation_auto')
            .replace('{level}', animationLevelText(recommended));
    }
    select.value = setting;
    if (!note) return;
    const hwTier = animationHardwareTier();
    const exceeds = !!hwTier && exceedsHardwareLimit(setting, hwTier);
    note.style.color = exceeds ? '#ffc857' : '';
    note.textContent = exceeds ? animText('set_animation_over')
        : animText('nav_widgets') + ' · ' + animationLevelText(resolveLevel(setting, hwTier));
}

function wireAnimationLevelUi() {
    const select = document.getElementById('animation-level-select');
    if (!select || select.dataset.wired === 'true') return;
    select.dataset.wired = 'true';
    select.addEventListener('change', async () => {
        const store = getSettingsStore();
        const settings = currentSettings();
        if (!store || !settings) return;
        const previous = ['auto', 'low', 'medium', 'high'].includes(settings.animationLevel)
            ? settings.animationLevel
            : 'auto';
        const next = select.value;
        const hwTier = animationHardwareTier();

        if (hwTier && exceedsHardwareLimit(next, hwTier)) {
            select.value = previous;
            const accepted = await showRiskConfirm({
                title: animText('set_animation_warn_title'),
                body: animText('set_animation_warn_body'),
                confirm: animText('set_animation_warn_confirm'),
                cancel: animText('set_animation_warn_cancel'),
            });
            if (!accepted) {
                refreshAnimationLevelUi();
                return;
            }
        }

        settings.animationLevel = next;
        try {
            if (store.saveNow) await store.saveNow();
            else if (store.save) store.save();
        } catch {
            settings.animationLevel = previous;
            refreshAnimationLevelUi();
            return;
        }
        refreshAnimationLevelUi();
        document.dispatchEvent(new CustomEvent('animationlevelchange', {
            detail: { level: next },
        }));
    });
}

function normalizePowerSourcePlan(settings) {
    if (!settings.powerSourcePlan) {
        settings.powerSourcePlan = { enabled: true, pluggedPlan: 'performance', unpluggedMode: 'previous' };
    }
    settings.powerSourcePlan.enabled = settings.powerSourcePlan.enabled !== false;
    if (!['performance', 'balanced', 'powerSaver'].includes(settings.powerSourcePlan.pluggedPlan)) {
        settings.powerSourcePlan.pluggedPlan = 'performance';
    }
    settings.powerSourcePlan.unpluggedMode = 'previous';
    return settings.powerSourcePlan;
}

function setFontUi(font) {
    let normalized = applyFont(font);
    const stack = fontStackFor(normalized);

    const select = document.getElementById('font-select');
    if (select) {
        let hasOption = false;
        for (let i = 0; i < select.options.length; i++) {
            if (select.options[i].value === normalized) { hasOption = true; break; }
        }
        select.value = hasOption ? normalized : 'inter';
        if (!hasOption) normalized = 'inter';
    }

    const preview = document.getElementById('font-specimen-preview');
    if (preview) {
        preview.style.fontFamily = stack;
    }
    return normalized;
}

export function prepareReveal() {
    return prepareWidgetsReveal() === true;
}

export function initAppearanceSettings() {
    if (!Host.available) return;

    document.addEventListener('settingsloaded', () => {
        const settings = currentSettings();
        if (!settings) return;

        mountGlobalHotkeysUi(settings);
        wireAnimationLevelUi();
        refreshAnimationLevelUi();

        syncUpdatesFromSettings(settings);

        mountWidgetsUi();
        mountWidgetAppearanceUi();
        ensureWidgetsBootstrapped(settings);

        const langSelect = document.getElementById('lang-select');
        if (langSelect) {
            langSelect.value = I18n.getLang();
            if (langSelect.dataset.wired !== 'true') {
                langSelect.dataset.wired = 'true';
                langSelect.addEventListener('change', (e) => I18n.setLang(e.target.value));
            }
        }

        normalizeThemeColor(settings);
        wireThemeChooser(settings);

        const fontSelect = document.getElementById('font-select');
        if (fontSelect) {
            settings.font = setFontUi(settings.font || 'inter');
            if (fontSelect.dataset.wired !== 'true') {
                fontSelect.dataset.wired = 'true';
                fontSelect.addEventListener('change', (e) => {
                    settings.font = setFontUi(e.target.value);
                    getSettingsStore()?.save?.();
                });
            }
        }
    });

    // Host may push font changes (import, multi-window); keep select + UI in sync.
    if (Host.on) {
        Host.on('fontChanged', (data) => {
            if (!data || !data.font) return;
            const current = currentSettings();
            const applied = setFontUi(data.font);
            if (current) current.font = applied;
        });
    }

    document.addEventListener('langchanged', () => {
        refreshUpdatesModalLabels();
        refreshUpdatesLabels();
        refreshHotkeyLabels();
        const settings = currentSettings();
        if (settings) {
            refreshWidgetsForLang();
            const channel = normalizeAutoUpdates(settings).updateChannel;
            if (channel) setChannelUi(channel);
            refreshThemeForLang(settings);
        }
        refreshAnimationLevelUi();
    });

    document.addEventListener('perftierchange', refreshAnimationLevelUi);
    document.addEventListener('systeminfoloaded', refreshAnimationLevelUi);

    Host.on('powerSourcePlanChanged', (state) => {
        const settings = currentSettings();
        if (!state || !settings) return;
        normalizePowerSourcePlan(settings).enabled = !!state.enabled;
    });

    publishSettingsCore({ prepareReveal });
}

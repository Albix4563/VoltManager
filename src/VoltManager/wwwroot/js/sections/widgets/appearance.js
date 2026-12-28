/**
 * Global widget appearance controls, preview CSSOM sync, and shared widget constants/helpers.
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { esc } from '../../core/dom.js';
import { tr } from '../settings/core.js';
import {
    choicePayload,
    rovingIndex,
    counts as appearanceCounts,
    statusText as appearanceStatusText,
    resetAll as resetAppearanceOverrides,
} from './appearance-helpers.js';

export const WIDGET_TYPES = ['usage', 'power', 'plans', 'actions', 'brightness'];
export const WIDGET_PRESETS = ['mini', 'medium', 'large'];
export const WIDGET_MATERIALS = ['solid', 'acrylic', 'transparent'];
export const WIDGET_TINTS = ['theme', 'midnight', 'graphite', 'aurora', 'ember', 'neutral'];
export const WIDGET_GRADIENTS = ['vertical', 'diagonal', 'radial', 'flat'];
export const WIDGET_ANCHORS = [
    'topLeft', 'topCenter', 'topRight',
    'middleLeft', 'center', 'middleRight',
    'bottomLeft', 'bottomCenter', 'bottomRight',
];
export const WIDGET_ICONS = {
    usage: 'monitor_heart', power: 'bolt',
    plans: 'tune', actions: 'bolt',
    brightness: 'brightness_6',
};
export const WIDGET_TITLE_KEYS = {
    usage: 'widget_usage', power: 'widget_power',
    plans: 'widget_plans', actions: 'widget_actions',
    brightness: 'widget_brightness',
};
const WIDGET_ANCHOR_KEYS = {
    topLeft: 'widget_position_top_left', topCenter: 'widget_position_top_center', topRight: 'widget_position_top_right',
    middleLeft: 'widget_position_middle_left', center: 'widget_position_center', middleRight: 'widget_position_middle_right',
    bottomLeft: 'widget_position_bottom_left', bottomCenter: 'widget_position_bottom_center', bottomRight: 'widget_position_bottom_right',
};

let currentWidgetAppearance = normalizeWidgetAppearance(null);
let desiredWidgetAppearance = currentWidgetAppearance;
let widgetAppearanceSliderTimer = 0;
let widgetAppearanceRequestSequence = 0;
let widgetAppearanceRequestsPending = 0;
let widgetAppearanceResetAllPending = false;
let catalogHooks = {};

export function connectWidgetCatalog(hooks) {
    catalogHooks = hooks || {};
}

export function getDesiredAppearance() {
    return desiredWidgetAppearance;
}

export function isAppearanceRequestPending() {
    return widgetAppearanceSliderTimer !== 0 || widgetAppearanceRequestsPending > 0;
}

export function getAppearanceRequestSequence() {
    return widgetAppearanceRequestSequence;
}

export function widgetSizeLabel(size) {
    return tr('widget_size_' + size, size);
}

export function widgetAnchorLabel(anchor) {
    return tr(WIDGET_ANCHOR_KEYS[anchor] || 'widget_position_top_right', anchor || 'topRight');
}

export function widgetMonitorLabel(monitor) {
    if (!monitor) return tr('widget_monitor_selector', 'Monitor');
    return String(monitor.number) + ' — ' + (monitor.name || monitor.id) +
        (monitor.isPrimary ? ' (' + tr('widget_monitor_primary', 'primary') + ')' : '');
}

export function widgetPositionSummary(item) {
    const parts = [widgetAnchorLabel(item.anchor)];
    if (item.monitorNumber != null || item.monitorName) {
        parts.push((item.monitorNumber != null ? item.monitorNumber + ' — ' : '') + (item.monitorName || item.monitorId || ''));
    }
    if (item.usesFallbackDisplay) parts.push(tr('widget_monitor_fallback', 'temporary primary'));
    const ox = Math.round(item.offsetX || 0);
    const oy = Math.round(item.offsetY || 0);
    if (ox !== 0 || oy !== 0) parts.push(tr('widget_offset', 'Offset') + ' ' + ox + ', ' + oy);
    return parts.join(' · ');
}

export function buildMonitorOptions(item, monitors) {
    monitors = monitors || [];
    let html = '';
    let selectedVal = '';
    if (item.monitorId && !monitors.some(m => m.id === item.monitorId)) {
        const label = (item.monitorNumber != null ? item.monitorNumber + ' — ' : '') +
            (item.monitorName || item.monitorId) + ' (' + tr('widget_monitor_disconnected', 'disconnected') + ')';
        html += '<option value="' + esc(item.monitorId) + '" selected disabled>' + esc(label) + '</option>';
        selectedVal = item.monitorId;
    }
    monitors.forEach(m => {
        const selected = m.id === item.monitorId || (!item.monitorId && m.isPrimary);
        if (selected) selectedVal = m.id;
        html += '<option value="' + esc(m.id) + '"' + (selected ? ' selected' : '') + '>' + esc(widgetMonitorLabel(m)) + '</option>';
    });
    return { html, selectedVal };
}

export function appearanceMeta(item, globalMaterial, pending) {
    const material = item.appearance ? item.appearance.material : 'global';
    const globalLabel = widgetMaterialLabel(globalMaterial);
    const options = [
        ['global', 'widget_material_global', tr('widget_material_global', 'Globale')],
        ['solid', 'widget_material_solid', widgetMaterialLabel('solid')],
        ['acrylic', 'widget_material_acrylic', widgetMaterialLabel('acrylic')],
        ['transparent', 'widget_material_transparent', widgetMaterialLabel('transparent')],
    ].map(([id, key, label]) => ({
        id, key, label, selected: material === id,
        title: id === 'global'
            ? formatWidgetText(tr('widget_appearance_follow_global', 'Segui lo stile globale ({material})'), { material: globalLabel })
            : formatWidgetText(tr('widget_appearance_use_material', 'Usa {material} solo per questo widget'), { material: label }),
    }));
    const statusHtml = material === 'global'
        ? '<span>' + esc(formatWidgetText(tr('widget_appearance_status_global', 'Segue lo stile globale: {material}.'), { material: globalLabel })) +
          '</span> <button class="widget-appearance-link-button" type="button" data-widget-appearance-jump>' +
          esc(tr('widget_appearance_edit_global', 'Modifica stile globale')) + '</button>'
        : '<span>' + esc(formatWidgetText(tr('widget_appearance_status_custom', 'Solo questo widget usa {material}. Tinta, sfumatura e intensità restano quelle globali.'), { material: widgetMaterialLabel(material) })) + '</span>';
    return { options, statusHtml, globalMaterial, pending: !!pending };
}

export function sizeReadoutHtml(item) {
    return Math.round(item.width || 0) + '\u00d7' + Math.round(item.height || 0);
}

export function renderAnchorGrid(item) {
    return '<div class="widget-anchor-grid" role="radiogroup" aria-label="' + esc(tr('widget_position_selector', 'Widget position')) + '">' +
        WIDGET_ANCHORS.map(anchor => '<button class="widget-anchor-option" type="button" role="radio" aria-checked="' +
            (anchor === (item.anchor || 'topRight') ? 'true' : 'false') + '" data-widget-anchor data-widget-type="' +
            esc(item.type) + '" data-anchor="' + anchor + '" title="' + esc(widgetAnchorLabel(anchor)) + '"' +
            (item.enabled ? '' : ' disabled') + '></button>').join('') + '</div>';
}

export function pinBadgeHtml() {
    return '<span class="startup-managed-badge"><span class="material-symbols-outlined text-[13px]">push_pin</span>' +
        '<span data-i18n="widget_pinned_badge">' + esc(tr('widget_pinned_badge', 'In primo piano')) + '</span></span>';
}

export function normalizeWidgetAppearance(value) {
    value = value || {};
    const intensity = Number(value.intensity);
    return {
        material: WIDGET_MATERIALS.includes(value.material) ? value.material : 'solid',
        tint: WIDGET_TINTS.includes(value.tint) ? value.tint : 'theme',
        gradient: WIDGET_GRADIENTS.includes(value.gradient) ? value.gradient : 'vertical',
        intensity: Number.isFinite(intensity) ? Math.max(0, Math.min(100, Math.round(intensity))) : 60,
    };
}

export function formatWidgetText(template, values) {
    return I18n.format(template, values);
}

export function widgetMaterialLabel(material) {
    const key = 'widget_material_' + material;
    const fallbacks = {
        solid: 'Monocromatico',
        acrylic: 'Acrilico',
        transparent: 'Trasparente',
    };
    return tr(key, fallbacks[material] || material);
}

export function widgetPresets() {
    return WIDGET_PRESETS;
}

export function normalizeWidgetSize(type, size) {
    return widgetPresets(type).includes(size) ? size : 'medium';
}

export function widgetEmptyState(icon, key, fallback) {
    return '<div class="widgets-empty-state"><span class="material-symbols-outlined text-[18px]">' +
        icon + '</span><span data-i18n="' + key + '">' + esc(tr(key, fallback)) + '</span></div>';
}

export function renderWidgetAppearanceGlobalStatus(items) {
    const status = document.getElementById('widget-appearance-global-status');
    const reset = document.querySelector('[data-widget-appearance-reset-all]');
    const counts = appearanceCounts(items);
    if (status) status.textContent = appearanceStatusText(items, tr, formatWidgetText);
    if (reset) {
        reset.classList.toggle('hidden', counts.overrideCount === 0);
        reset.disabled = widgetAppearanceResetAllPending;
    }
}

export function applyWidgetAppearancePreview(el, appearance) {
    if (!el) return;
    const normalized = normalizeWidgetAppearance(appearance);
    const level = normalized.intensity / 100;
    el.dataset.material = normalized.material;
    el.dataset.tint = normalized.tint;
    el.dataset.gradient = normalized.gradient;
    el.style.setProperty('--vm-widget-intensity', String(level));
    el.style.setProperty('--vm-widget-solid-alpha', String(0.70 + level * 0.25));
    el.style.setProperty('--vm-widget-acrylic-alpha', String(0.06 + level * 0.40));
    el.style.setProperty('--vm-widget-transparent-alpha', String(level * 0.20));
}

function syncRadioButtons(selector, dataKey, activeValue) {
    document.querySelectorAll(selector).forEach(button => {
        const selected = button.dataset[dataKey] === activeValue;
        button.setAttribute('aria-checked', selected ? 'true' : 'false');
        button.setAttribute('aria-pressed', selected ? 'true' : 'false');
        button.tabIndex = selected ? 0 : -1;
    });
}

export function renderWidgetAppearanceState(value, updateDesired = true) {
    currentWidgetAppearance = normalizeWidgetAppearance(value);
    if (updateDesired) desiredWidgetAppearance = currentWidgetAppearance;
    syncRadioButtons('[data-widget-material]', 'widgetMaterial', currentWidgetAppearance.material);
    syncRadioButtons('[data-widget-tint]', 'widgetTint', currentWidgetAppearance.tint);
    syncRadioButtons('[data-widget-gradient]', 'widgetGradient', currentWidgetAppearance.gradient);

    const slider = document.getElementById('widget-appearance-intensity');
    const readout = document.getElementById('widget-appearance-intensity-value');
    if (slider && document.activeElement !== slider) slider.value = String(currentWidgetAppearance.intensity);
    if (readout) readout.textContent = currentWidgetAppearance.intensity + '%';
    const hint = document.getElementById('widget-material-hint');
    if (hint) {
        const key = 'widget_material_' + currentWidgetAppearance.material + '_hint';
        hint.textContent = tr(key, currentWidgetAppearance.material);
    }
    applyWidgetAppearancePreview(document.getElementById('widget-appearance-preview'), currentWidgetAppearance);
}

function persistWidgetAppearance(next, debounce) {
    if (!Host.available) return;
    const payload = normalizeWidgetAppearance(next);
    desiredWidgetAppearance = payload;
    renderWidgetAppearanceState(payload, false);
    const requestSequence = ++widgetAppearanceRequestSequence;
    if (widgetAppearanceSliderTimer) {
        clearTimeout(widgetAppearanceSliderTimer);
        widgetAppearanceSliderTimer = 0;
    }

    const commit = async () => {
        widgetAppearanceSliderTimer = 0;
        widgetAppearanceRequestsPending++;
        try {
            await catalogHooks.requestWidgetState(() => Host.call('setWidgetAppearance', payload), requestSequence);
        } catch {
            try {
                await catalogHooks.refreshWidgetsState(requestSequence);
            } catch {
                const current = catalogHooks.getCurrentWidgetsState?.();
                if (requestSequence === widgetAppearanceRequestSequence && current) {
                    catalogHooks.projectWidgetsState(requestSequence);
                }
            }
        } finally {
            widgetAppearanceRequestsPending = Math.max(0, widgetAppearanceRequestsPending - 1);
        }
    };
    if (debounce) widgetAppearanceSliderTimer = setTimeout(commit, 150);
    else commit();
}

export function mountWidgetAppearanceUi() {
    const card = document.getElementById('widget-appearance-card');
    if (!card || card.dataset.wired === 'true') return;
    card.dataset.wired = 'true';

    function wireRadioGroup(selector, field, dataKey) {
        const buttons = Array.from(card.querySelectorAll(selector));
        buttons.forEach(button => {
            const activate = () => persistWidgetAppearance(Object.assign({}, desiredWidgetAppearance, {
                [field]: button.dataset[dataKey],
            }), false);
            button.addEventListener('click', activate);
            button.addEventListener('keydown', event => {
                if (!['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(event.key)) return;
                event.preventDefault();
                const index = buttons.indexOf(button);
                const nextIndex = rovingIndex(index, event.key, buttons.length);
                buttons[nextIndex].focus();
                buttons[nextIndex].click();
            });
        });
    }

    wireRadioGroup('[data-widget-material]', 'material', 'widgetMaterial');
    wireRadioGroup('[data-widget-tint]', 'tint', 'widgetTint');
    wireRadioGroup('[data-widget-gradient]', 'gradient', 'widgetGradient');

    document.getElementById('widget-appearance-intensity')?.addEventListener('input', event => {
        persistWidgetAppearance(Object.assign({}, desiredWidgetAppearance, {
            intensity: Number(event.target.value),
        }), true);
    });
    card.querySelector('[data-widget-appearance-reset-all]')?.addEventListener('click', async event => {
        const current = catalogHooks.getCurrentWidgetsState?.();
        if (widgetAppearanceResetAllPending || !current || !Host.available) return;
        widgetAppearanceResetAllPending = true;
        event.currentTarget.disabled = true;
        try {
            await resetAppearanceOverrides(
                current.items,
                type => catalogHooks.requestWidgetState(() => Host.call('setWidgetAppearanceOverride', { type, appearance: null })),
                () => catalogHooks.refreshWidgetsState());
        } finally {
            widgetAppearanceResetAllPending = false;
            const latest = catalogHooks.getCurrentWidgetsState?.();
            renderWidgetAppearanceGlobalStatus(latest ? latest.items : []);
        }
    });
    renderWidgetAppearanceState(currentWidgetAppearance);
}

export { choicePayload, rovingIndex, appearanceCounts, appearanceStatusText, resetAppearanceOverrides };

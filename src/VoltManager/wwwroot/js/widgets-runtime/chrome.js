export const WIDGET_TYPES = [
    'clock', 'calendar', 'usage', 'power', 'plans',
    'launcher', 'apps', 'actions', 'brightness', 'processes', 'memory',
];
export const SIZES = ['mini', 'medium', 'large'];
export const APPEARANCE_MATERIALS = ['solid', 'acrylic', 'transparent'];
export const APPEARANCE_TINTS = ['theme', 'midnight', 'graphite', 'aurora', 'ember', 'neutral'];
export const APPEARANCE_GRADIENTS = ['vertical', 'diagonal', 'radial', 'flat'];

export const WIDGET_LABELS = {
    clock: ['schedule', 'widget_clock'],
    calendar: ['calendar_month', 'widget_calendar'],
    usage: ['monitor_heart', 'widget_usage'],
    power: ['bolt', 'widget_power'],
    plans: ['tune', 'widget_plans'],
    launcher: ['apps', 'widget_launcher'],
    apps: ['grid_view', 'widget_apps'],
    actions: ['bolt', 'widget_actions'],
    brightness: ['brightness_6', 'widget_brightness'],
    processes: ['list_alt', 'widget_processes'],
    memory: ['memory', 'widget_memory'],
};

export function translate(win, key, fallback) {
    if (!win?.I18n?.t) return fallback || key;
    const value = win.I18n.t(key);
    return value === key ? (fallback || key) : value;
}

export function esc(value) {
    return String(value == null ? '' : value).replace(/[&<>"']/g, (c) => ({
        '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;',
    }[c]));
}

export function pct(value) {
    const num = Number(value);
    return Number.isFinite(num) ? Math.max(0, Math.min(100, num)) : 0;
}

export function gb(value) {
    const num = Number(value);
    return Number.isFinite(num) ? num.toFixed(num >= 10 ? 0 : 1) + ' GB' : '--';
}

export function mb(value) {
    const num = Number(value);
    if (!Number.isFinite(num)) return '--';
    return num >= 1024 ? (num / 1024).toFixed(1) + ' GB' : Math.round(num) + ' MB';
}

export function setText(doc, id, text) {
    const el = doc.getElementById(id);
    if (el) el.textContent = text;
}

export function formatPlanName(win, plan) {
    const key = {
        powerSaver: 'dash_plan_saver',
        balanced: 'dash_plan_balanced',
        performance: 'dash_plan_performance',
    }[plan];
    return key ? translate(win, key, plan) : (plan || '--');
}

export function normalizeAppearance(value) {
    const v = value || {};
    const intensity = Number(v.intensity);
    return {
        material: APPEARANCE_MATERIALS.includes(v.material) ? v.material : 'solid',
        tint: APPEARANCE_TINTS.includes(v.tint) ? v.tint : 'theme',
        gradient: APPEARANCE_GRADIENTS.includes(v.gradient) ? v.gradient : 'vertical',
        intensity: Number.isFinite(intensity) ? Math.max(0, Math.min(100, Math.round(intensity))) : 60,
    };
}

export function applyWidgetAppearance(doc, root, value) {
    const normalized = normalizeAppearance(value);
    const level = normalized.intensity / 100;
    const card = root?.querySelector ? root.querySelector('.desktop-widget') : null;
    [doc.documentElement, root, card].filter(Boolean).forEach((el) => {
        el.dataset.material = normalized.material;
        el.dataset.tint = normalized.tint;
        el.dataset.gradient = normalized.gradient;
        if (el.style && typeof el.style.setProperty === 'function') {
            el.style.setProperty('--vm-widget-intensity', String(level));
            el.style.setProperty('--vm-widget-solid-alpha', String(0.70 + level * 0.25));
            el.style.setProperty('--vm-widget-acrylic-alpha', String(0.06 + level * 0.40));
            el.style.setProperty('--vm-widget-transparent-alpha', String(level * 0.20));
        }
    });
    return normalized;
}

export function reflectPin(doc, pinned) {
    const btn = doc.getElementById('widget-pin');
    if (!btn) return;
    btn.dataset.on = pinned ? 'true' : 'false';
    btn.setAttribute('aria-pressed', pinned ? 'true' : 'false');
}

export function reflectKeepAwake(doc, enabled) {
    for (const id of ['widget-keep-awake', 'action-awake']) {
        const btn = doc.getElementById(id);
        if (!btn) continue;
        btn.dataset.on = enabled ? 'true' : 'false';
        btn.setAttribute('aria-pressed', enabled ? 'true' : 'false');
    }
}

export function mountShell({
    doc,
    win,
    Host,
    root,
    type,
    size,
    orientation,
    bodyHtml,
    state,
    onDropFiles,
    onDragOverlayChange,
}) {
    const isLauncherWidget = type === 'launcher' || type === 'apps';
    const meta = WIDGET_LABELS[type] || WIDGET_LABELS.clock;
    const t = (key, fallback) => translate(win, key, fallback);

    const keepAwakeBtn = type === 'plans'
        ? '    <button class="widget-action" id="widget-keep-awake" type="button" title="' + t('power_group_keepawake', 'Keep PC awake') + '" aria-label="' + t('power_group_keepawake', 'Keep PC awake') + '" aria-pressed="false"><span class="material-symbols-outlined">bedtime_off</span></button>'
        : '';
    const launcherChrome = isLauncherWidget
        ? '  <div class="launcher-drop-overlay" id="launcher-drop-overlay" aria-hidden="true"><span id="launcher-drop-text"></span></div>' +
          '  <div class="launcher-toast hidden" id="launcher-toast" role="status"></div>' +
          '  <button class="widget-resize-cap" id="widget-resize" type="button" title="' + esc(t('widget_resize', 'Resize')) + '" aria-label="' + esc(t('widget_resize', 'Resize')) + '"></button>'
        : '';

    root.innerHTML =
        '<article class="desktop-widget" data-size="' + size + '" data-widget-type="' + type + '"' +
        (isLauncherWidget ? ' data-layout="' + orientation + '"' : '') + '>' +
        '  <header class="widget-header" id="widget-drag">' +
        '    <div class="widget-title"><span class="material-symbols-outlined">' + meta[0] + '</span><span data-i18n="' + meta[1] + '">' + t(meta[1], type) + '</span></div>' +
        '    <button class="widget-action" id="widget-pin" type="button" title="' + t('widget_pin', 'Pin') + '" aria-label="' + t('widget_pin', 'Pin') + '"><span class="material-symbols-outlined">push_pin</span></button>' +
        keepAwakeBtn +
        '    <button class="widget-action" id="widget-close" type="button" title="' + t('widget_close', 'Close') + '" aria-label="' + t('widget_close', 'Close') + '"><span class="material-symbols-outlined">close</span></button>' +
        '  </header>' +
        '  <section class="widget-body">' + bodyHtml + '</section>' +
        launcherChrome +
        '</article>';

    if (win?.I18n?.apply) win.I18n.apply();

    doc.getElementById('widget-drag')?.addEventListener('pointerdown', (e) => {
        if (e.target.closest('button')) return;
        Host.call('beginWidgetDrag').catch(() => {});
    });
    doc.getElementById('widget-resize')?.addEventListener('pointerdown', (e) => {
        e.preventDefault();
        e.stopPropagation();
        Host.call('beginWidgetResize').catch(() => {});
    });
    doc.getElementById('widget-pin')?.addEventListener('click', () => {
        state.pinned = !state.pinned;
        reflectPin(doc, state.pinned);
        Host.call('setWidgetTopmost', { topmost: state.pinned }).catch(() => {
            state.pinned = !state.pinned;
            reflectPin(doc, state.pinned);
        });
    });

    const kwBtn = doc.getElementById('widget-keep-awake');
    if (kwBtn) {
        kwBtn.addEventListener('click', () => {
            if (state.settingKeepAwake) return;
            state.settingKeepAwake = true;
            const targetState = !state.keepAwake;
            state.keepAwake = targetState;
            reflectKeepAwake(doc, state.keepAwake);
            Host.call('setKeepAwake', { enabled: targetState }).then((reply) => {
                state.keepAwake = !!(reply && reply.enabled);
                reflectKeepAwake(doc, state.keepAwake);
            }).catch(() => {
                state.keepAwake = !targetState;
                reflectKeepAwake(doc, state.keepAwake);
            }).finally(() => {
                state.settingKeepAwake = false;
            });
        });
        if (Host.available) {
            Host.call('getKeepAwakeState').then((reply) => {
                state.keepAwake = !!(reply && reply.enabled);
                reflectKeepAwake(doc, state.keepAwake);
            }).catch(() => {});
        }
    }

    doc.getElementById('widget-close')?.addEventListener('click', () => {
        Host.call('closeWidget').catch(() => {});
    });

    wireDropSafety({ root, isLauncherWidget, onDropFiles, onDragOverlayChange });
    state.widgetAppearance = applyWidgetAppearance(doc, root, state.widgetAppearance);
}

function wireDropSafety({ root, isLauncherWidget, onDropFiles, onDragOverlayChange }) {
    const widget = root?.querySelector ? root.querySelector('.desktop-widget') : null;
    if (!widget) return;
    let dragDepth = 0;
    const hasFiles = (dataTransfer) => {
        if (!dataTransfer) return false;
        if (dataTransfer.files && dataTransfer.files.length) return true;
        return Array.from(dataTransfer.types || []).includes('Files');
    };
    widget.addEventListener('dragenter', (e) => {
        if (!hasFiles(e.dataTransfer) || !isLauncherWidget) return;
        e.preventDefault();
        dragDepth++;
        onDragOverlayChange?.(true);
    });
    widget.addEventListener('dragover', (e) => {
        e.preventDefault();
        if (isLauncherWidget && hasFiles(e.dataTransfer)) onDragOverlayChange?.(true);
    });
    widget.addEventListener('dragleave', (e) => {
        if (!isLauncherWidget || !hasFiles(e.dataTransfer)) return;
        dragDepth = Math.max(0, dragDepth - 1);
        if (dragDepth === 0) onDragOverlayChange?.(false);
    });
    widget.addEventListener('drop', (e) => {
        e.preventDefault();
        dragDepth = 0;
        onDragOverlayChange?.(false);
        if (!isLauncherWidget) return;
        const files = e.dataTransfer?.files;
        if (!files || !files.length) return;
        onDropFiles?.(files);
    });
}

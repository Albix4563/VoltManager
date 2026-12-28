/**
 * Shared Settings helpers and modal confirmation primitive.
 * Publishes transitional window.VoltSettingsCore for core/reveal.js
 * (updates-section and appearance-settings attach syncAutoUpdateToggles and prepareReveal).
 */
import { I18n } from '../../i18n/index.js';
import { esc, setToggle } from '../../core/dom.js';
import { publish } from '../../core/host-globals.js';

export { esc, setToggle };

export function lang() {
    return I18n.getLang();
}

export function lt(key) {
    return I18n.feature('settings', key, lang());
}

export function tr(key, fallback) {
    const value = I18n.t(key);
    return value === key ? fallback : value;
}

export function setStatus(text, isError) {
    const statusEl = document.getElementById('update-status');
    if (!statusEl) return;
    statusEl.textContent = text || '';
    statusEl.classList.remove('hidden', 'ok', 'err');
    statusEl.classList.add(isError ? 'err' : 'ok');
}

export function normalizeUpdateInfo(info) {
    const normalized = Object.assign({}, info || {});
    normalized.currentVersion = normalized.currentVersion || normalized.version || '';
    normalized.latestVersion = normalized.latestVersion || normalized.newVersion || normalized.targetVersion || '';
    return normalized;
}

export function formatVersion(ver) {
    const value = ver == null ? '' : String(ver).trim();
    if (!value || value === '?') return 'N/D';
    return value.toLowerCase().startsWith('v') ? value : 'v' + value;
}

export function normalizeVersion(ver) {
    return ver == null ? '' : String(ver).trim().replace(/^[vV]/, '');
}

export function showRiskConfirm(copy) {
    return new Promise((resolve) => {
        const overlay = document.getElementById('channel-warn-overlay');
        const titleEl = document.getElementById('channel-warn-title');
        const bodyEl = document.getElementById('channel-warn-body');
        const btnConfirm = document.getElementById('channel-warn-confirm');
        const btnCancel = document.getElementById('channel-warn-cancel');
        if (!overlay || !btnConfirm || !btnCancel) {
            resolve(window.confirm(copy.body));
            return;
        }

        if (titleEl) titleEl.textContent = copy.title;
        if (bodyEl) bodyEl.textContent = copy.body;
        btnConfirm.textContent = copy.confirm;
        btnCancel.textContent = copy.cancel;

        const close = (accepted) => {
            overlay.classList.add('hidden');
            overlay.classList.remove('flex');
            btnConfirm.removeEventListener('click', onConfirm);
            btnCancel.removeEventListener('click', onCancel);
            overlay.removeEventListener('click', onOverlay);
            document.removeEventListener('keydown', onKey);
            resolve(accepted);
        };
        const onConfirm = () => close(true);
        const onCancel = () => close(false);
        const onOverlay = (e) => { if (e.target === overlay) close(false); };
        const onKey = (e) => { if (e.key === 'Escape') close(false); };

        btnConfirm.addEventListener('click', onConfirm);
        btnCancel.addEventListener('click', onCancel);
        overlay.addEventListener('click', onOverlay);
        document.addEventListener('keydown', onKey);
        overlay.classList.remove('hidden');
        overlay.classList.add('flex');
        btnConfirm.focus();
    });
}

export function publishSettingsCore(extra = {}) {
    const current = window.VoltSettingsCore || {};
    return publish('VoltSettingsCore', Object.assign(current, extra));
}

export function initSettingsCore() {
    return publishSettingsCore({
        lang,
        lt,
        tr,
        esc,
        setStatus,
        setToggle,
        normalizeUpdateInfo,
        formatVersion,
        normalizeVersion,
        showRiskConfirm,
    });
}

/** Settings access feedback belongs to the views whose editors it protects. */
import { Host } from '../../core/bridge.js';
import { byId } from '../../core/dom.js';
import { I18n } from '../../i18n/index.js';
import { initializeSettingsStore, getSettingsStatus, isSettingsLoaded, loadSettings } from '../../shared/settings-store.js';

const monitoringLocks = new WeakSet();
const EDITOR_SELECTORS = [
    '#view-overview .vm-quick-grid',
    '#plan-control', '#btn-clear-manual-override', '#vm-power-source', '#vm-keep-awake',
    '#vm-panel-automations-rules .vm-row-panel', '#vm-rules-sampling', '#vm-automation-profiles',
    '#vm-automation-gaming', '#vm-detail-panel-gaming-detection', '#vm-detail-panel-gaming-rules',
    '#view-settings .vm-detail-pane[data-vm-detail-panel="window"]',
    '#view-settings .vm-detail-pane[data-vm-detail-panel="shortcuts"]', '#vm-detail-panel-general-interface',
    '#vm-panel-settings-appearance', '#vm-detail-panel-maintenance-backup', '#vm-detail-panel-maintenance-auto',
    '#view-settings .update-channel-field',
].join(',');

function renderRecovery() {
    if (typeof document === 'undefined') return;
    const settingsStatus = getSettingsStatus();
    const locked = !!Host?.available && !isSettingsLoaded();
    const monitoring = byId('btn-monitoring-toggle');
    if (monitoring) {
        // Keep the standalone control discoverable, but never activate it without
        // settings. Only release a disabled state acquired by this settings gate.
        if (locked && !monitoring.disabled) {
            monitoringLocks.add(monitoring);
            monitoring.disabled = true;
        } else if (!locked && monitoringLocks.delete(monitoring)) {
            monitoring.disabled = false;
        }
        monitoring.toggleAttribute('data-vm-settings-locked', locked);
    }
    for (const editor of document.querySelectorAll(EDITOR_SELECTORS)) {
        editor.inert = locked;
        editor.toggleAttribute('data-vm-settings-locked', locked);
    }
    const panel = byId('vm-settings-recovery');
    const message = byId('vm-settings-recovery-message');
    const retry = byId('vm-settings-retry');
    if (!panel || !message || !retry) return;
    const loading = settingsStatus === 'loading' || settingsStatus === 'idle';
    message.textContent = locked ? I18n.t(loading ? 'settings_recovery_loading'
        : settingsStatus === 'save-error' ? 'settings_recovery_save' : 'settings_recovery_read') : '';
    retry.disabled = loading;
    retry.hidden = settingsStatus === 'idle';
    panel.hidden = !locked;
}

function installRecoveryUi() {
    const retry = byId('vm-settings-retry');
    retry?.addEventListener('click', () => {
        const settingsStatus = getSettingsStatus();
        if (settingsStatus !== 'read-error' && settingsStatus !== 'save-error') return;
        const hadFocus = document.activeElement === retry;
        void loadSettings().then(result => {
            if (!hadFocus || (document.activeElement !== retry && document.activeElement !== document.body)) return;
            if (result) {
                const activeLink = document.querySelector('#nav-list [aria-current="page"]')
                    ?? document.querySelector('#nav-list a[data-view]');
                activeLink?.focus();
            } else retry.focus();
        });
    });
    renderRecovery();
}

export function initSettingsStore() {
    initializeSettingsStore({ installRecoveryUi, renderRecovery });
}

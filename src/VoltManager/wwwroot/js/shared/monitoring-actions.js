/** Monitoring state and commands shared by dashboard views and quick actions. */
import { Host } from '../core/bridge.js';
import { I18n } from '../i18n/index.js';
import { byId } from '../core/dom.js';
import { getSettingsStore } from '../core/state.js';
import { reportActionFailure } from '../core/action-feedback.js';
import { isSettingsLoaded } from './settings-store.js';

let btnMonitoring = null;
let monitoringDot = null;
let monitoringLabel = null;
let gamingModeActive = false;
let resumingAutomation = false;

function coerceGamingModeState(data) {
    if (data && data.state) return data.state;
    return data || { active: false };
}

export function isGamingModeActive() {
    return gamingModeActive;
}

export function applyGamingModeState(data) {
    const state = coerceGamingModeState(data);
    gamingModeActive = !!state.active;
    document.dispatchEvent(new CustomEvent('gamingmodechanged', { detail: state }));
    renderMonitoringState();
}

export async function setGamingMode(enabled) {
    if (!Host.available) return { success: false, state: { active: gamingModeActive } };
    const res = await Host.call('setGamingMode', { enabled: !!enabled });
    if (res?.success === false || typeof coerceGamingModeState(res).active !== 'boolean' || !res)
        throw new Error('setGamingMode was not acknowledged.');
    applyGamingModeState(res);
    return res;
}

export function renderMonitoringState() {
    const store = getSettingsStore();
    if (!store || !btnMonitoring || !monitoringDot || !monitoringLabel) return;
    const settings = store.get();
    if (!settings) return;
    if (gamingModeActive) {
        monitoringDot.className = 'w-2 h-2 rounded-full bg-secondary-container monitoring-live shadow-[0_0_8px_var(--vm-accent)]';
        monitoringLabel.dataset.i18n = 'nav_gaming_mode';
        monitoringLabel.textContent = I18n.t('nav_gaming_mode');
        btnMonitoring.title = monitoringLabel.textContent;
        btnMonitoring.setAttribute('aria-label', monitoringLabel.textContent);
        return;
    }
    const isPaused = !settings.masterAutomationEnabled || !!settings.override;
    if (!isPaused) {
        monitoringDot.className = 'w-2 h-2 rounded-full bg-secondary-container monitoring-live shadow-[0_0_8px_var(--vm-accent)]';
        monitoringLabel.dataset.i18n = 'nav_monitoring';
        monitoringLabel.textContent = I18n.t('nav_monitoring');
    } else {
        monitoringDot.className = 'w-2 h-2 rounded-full bg-on-surface-variant';
        monitoringLabel.dataset.i18n = 'nav_monitoring_paused';
        monitoringLabel.textContent = I18n.t('nav_monitoring_paused');
    }
    btnMonitoring.title = monitoringLabel.textContent;
    btnMonitoring.setAttribute('aria-label', monitoringLabel.textContent);
}

export async function resumeAutomation() {
    const store = getSettingsStore();
    if (!Host.available || !store || !isSettingsLoaded() || resumingAutomation) return;
    resumingAutomation = true;
    try {
        const result = await Host.call('clearManualOverride');
        if (result?.success !== true) throw new Error('clearManualOverride was not acknowledged.');
        if (!isSettingsLoaded() || getSettingsStore() !== store) return;
        const settings = store.get();
        if (!settings.masterAutomationEnabled) {
            settings.masterAutomationEnabled = true;
            const masterToggle = byId('master-toggle');
            if (masterToggle) masterToggle.checked = true;
            store.save();
        }
        renderMonitoringState();
    } catch (error) {
        reportActionFailure(error, 'action_override_failed');
    } finally {
        resumingAutomation = false;
    }
}

export function initMonitoringActions() {
    btnMonitoring = byId('btn-monitoring-toggle');
    monitoringDot = byId('monitoring-dot');
    monitoringLabel = byId('monitoring-label');
    gamingModeActive = false;
    resumingAutomation = false;
}

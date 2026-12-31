/**
 * Dashboard shell controls: gaming mode bridge, topbar label collapse,
 * tray minimize, monitoring toggle, and lazy power module loading via dynamic import().
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId } from '../../core/dom.js';
import { ui } from '../../core/ui.js';
import { getSettingsStore } from '../../core/state.js';
import { initActionFeedback, reportActionFailure } from '../../core/action-feedback.js';
import { isSettingsLoaded } from './settings-store.js';
import { mount as mountScheduledTab } from '../automations/scheduled.js';
import { openOverrideModal } from '../power-plans/active-plan.js';

const deferredPowerModules = [
    ['plan-catalog', () => import('../power-plans/plan-catalog.js')],
    ['timeouts', () => import('../power-plans/timeouts.js'), 'initTimeouts'],
    ['advanced-params', () => import('../power-plans/advanced-params.js'), 'initAdvancedParams'],
];

let powerScriptsLoaded = false;
let planCatalogModule = null;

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

export function isPowerScriptsLoaded() {
    return powerScriptsLoaded;
}

export function reloadPowerPlans() {
    return planCatalogModule?.refresh?.();
}

export function createPowerScriptLoader(steps = deferredPowerModules) {
    let pending = null;
    const done = new Set();

    return function ensure() {
        const isDefault = steps === deferredPowerModules;
        if (isDefault && powerScriptsLoaded) return Promise.resolve();
        if (pending) return pending;

        pending = steps.reduce((chain, [key, load, initName]) => chain.then(async () => {
            if (done.has(key)) return;
            const mod = await load();
            if (isDefault && key === 'plan-catalog') planCatalogModule = mod;
            done.add(key); // init runs once even if it throws: a retry must not wire listeners twice
            if (typeof mod?.[initName] === 'function') mod[initName]();
        }), Promise.resolve()).then(() => {
            if (isDefault) powerScriptsLoaded = true;
        }).finally(() => {
            pending = null;
        });
        return pending;
    };
}

let defaultPowerScriptLoader = createPowerScriptLoader();

export function ensurePowerScripts() {
    return defaultPowerScriptLoader();
}

export function needsPowerScripts(name) {
    return name === 'power' || name === 'power-plans';
}

export function mountSystemTab() {
    mountScheduledTab();
    document.dispatchEvent(new CustomEvent('navmounted'));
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

export function wireSidebarCollapse() {
    const KEY = 'volt.sidebarCollapsed';
    const nav = byId('side-nav');
    const toggleBtn = byId('btn-sidebar-toggle');
    const trayBtn = byId('btn-minimize-tray');
    if (!nav || !toggleBtn) return;

    let collapsed = false;
    const collapseLabel = toggleBtn.getAttribute('aria-label');

    function refreshLabels() {
        const key = collapsed ? 'nav_expand_labels' : 'nav_collapse_labels';
        const translated = I18n.t(key);
        const label = translated === key
            ? (collapsed ? toggleBtn.dataset.expandLabel : collapseLabel)
            : translated;
        if (label) {
            toggleBtn.title = label;
            toggleBtn.setAttribute('aria-label', label);
        }
        // I18n applies data-i18n-aria-label before dispatching langchanged.
        const trayLabel = trayBtn?.getAttribute('aria-label');
        if (trayLabel) trayBtn.title = trayLabel;
    }

    function apply(nextCollapsed, shouldPersist) {
        collapsed = !!nextCollapsed;
        document.body.classList.toggle('sidebar-collapsed', collapsed);
        nav.dataset.collapsed = collapsed ? 'true' : 'false';
        toggleBtn.setAttribute('aria-expanded', collapsed ? 'false' : 'true');
        refreshLabels();
        if (shouldPersist) {
            try { localStorage.setItem(KEY, collapsed ? '1' : '0'); } catch (_) {}
        }
    }

    try { collapsed = localStorage.getItem(KEY) === '1'; } catch (_) {}
    apply(collapsed, false);
    document.addEventListener('langchanged', refreshLabels);

    toggleBtn.addEventListener('click', event => {
        if (window.matchMedia?.('(max-width: 560px)')?.matches) return;
        apply(!collapsed, true);
        ui.feedbackSidebarToggle?.(toggleBtn, collapsed, event);
    });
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

function wireShellControls() {
    byId('btn-minimize-tray')?.addEventListener('click', () => {
        if (Host.available) Host.call('minimizeToTray').then(result => {
            if (result?.success !== true) throw new Error('minimizeToTray was not acknowledged.');
        }).catch(error => reportActionFailure(error, 'action_tray_failed'));
    });

    if (btnMonitoring) {
        btnMonitoring.addEventListener('click', async () => {
            const store = getSettingsStore();
            if (!store || !Host.available || !isSettingsLoaded() || btnMonitoring.disabled) return;
            if (gamingModeActive) {
                try { await setGamingMode(false); }
                catch (err) { reportActionFailure(err, 'action_gaming_failed'); }
                return;
            }
            const settings = store.get();
            const isPaused = !settings.masterAutomationEnabled || !!settings.override;
            if (!isPaused) {
                openOverrideModal('balanced');
                return;
            }
            await resumeAutomation();
        });
    }

    wireSidebarCollapse();
}

function onLazyViewEvent(e) {
    if (needsPowerScripts(e.detail && e.detail.view)) {
        ensurePowerScripts().catch(() => {});
    }
}

export function initShell() {
    btnMonitoring = byId('btn-monitoring-toggle');
    monitoringDot = byId('monitoring-dot');
    monitoringLabel = byId('monitoring-label');
    gamingModeActive = false;
    resumingAutomation = false;
    initActionFeedback();
    powerScriptsLoaded = false;
    planCatalogModule = null;
    defaultPowerScriptLoader = createPowerScriptLoader();

    document.addEventListener('viewchange', e => {
        onLazyViewEvent(e);
        if (e.detail && e.detail.view === 'system') mountSystemTab();
    });
    document.addEventListener('voltuiviewchanged', onLazyViewEvent);
    document.addEventListener('settingsloaded', () => {
        mountSystemTab();
        renderMonitoringState();
    });
    document.addEventListener('voltmonitoringchanged', renderMonitoringState);
    document.addEventListener('langchanged', renderMonitoringState);

    if (Host.available) {
        Host.on('gamingModeChanged', applyGamingModeState);
        Host.call('getGamingMode').then(applyGamingModeState).catch(() => {});
    }

    wireShellControls();
    // initScheduled runs later and mounts its own tab: here only the navigation is ready.
    document.dispatchEvent(new CustomEvent('navmounted'));
}

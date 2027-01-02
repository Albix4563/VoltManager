/**
 * Dashboard shell controls: gaming mode bridge, topbar label collapse,
 * tray minimize, monitoring toggle, and demand loading on navigation.
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId } from '../../core/dom.js';
import { ui } from '../../core/ui.js';
import { getSettingsStore } from '../../core/state.js';
import { initActionFeedback, reportActionFailure } from '../../core/action-feedback.js';
import { isSettingsLoaded } from '../../shared/settings-store.js';
import { ensurePowerScripts, needsPowerScripts, resetPowerScriptLoader } from '../../shared/power-editor-loader.js';
import {
    applyGamingModeState, initMonitoringActions, isGamingModeActive, renderMonitoringState, resumeAutomation, setGamingMode,
} from '../../shared/monitoring-actions.js';
import { mount as mountScheduledTab } from '../automations/scheduled.js';
import { openOverrideModal } from '../power-plans/active-plan.js';

export function mountSystemTab() {
    mountScheduledTab();
    document.dispatchEvent(new CustomEvent('navmounted'));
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
        const before = ui.snapshotNav?.(event);
        apply(!collapsed, true);
        ui.feedbackSidebarToggle?.(toggleBtn, collapsed, event, before);
    });
}

function wireShellControls() {
    byId('btn-minimize-tray')?.addEventListener('click', () => {
        if (Host.available) Host.call('minimizeToTray').then(result => {
            if (result?.success !== true) throw new Error('minimizeToTray was not acknowledged.');
        }).catch(error => reportActionFailure(error, 'action_tray_failed'));
    });

    const btnMonitoring = byId('btn-monitoring-toggle');
    if (btnMonitoring) {
        btnMonitoring.addEventListener('click', async () => {
            const store = getSettingsStore();
            if (!store || !Host.available || !isSettingsLoaded() || btnMonitoring.disabled) return;
            if (isGamingModeActive()) {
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
    initMonitoringActions();
    initActionFeedback();
    resetPowerScriptLoader();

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

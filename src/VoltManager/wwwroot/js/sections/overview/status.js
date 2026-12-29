import { ui } from '../../core/ui.js';
import { Host as bridgeHost } from '../../core/bridge.js';
import { currentSettings, getResourceProfile } from '../../core/state.js';
import { dashboardMetrics } from '../monitoring/metrics.js';
import { isGamingModeActive } from './shell.js';

/**
 * Overview and top-bar status projection.
 * Projects the latest dashboard sample separately from DOM and bridge state.
 */
export function initOverviewStatus({
    win = typeof window !== 'undefined' ? window : globalThis,
    doc = typeof document !== 'undefined' ? document : null,
    api = ui,
    Host = bridgeHost,
    dashboard = dashboardMetrics,
    raf = (cb) => (win.requestAnimationFrame || requestAnimationFrame)(cb),
    cancelRaf = (id) => (win.cancelAnimationFrame || cancelAnimationFrame)?.(id),
    timers = {
        setInterval: (...args) => (win.setInterval || setInterval)(...args),
        clearInterval: (...args) => (win.clearInterval || clearInterval)(...args),
    },
} = {}) {
    const $ = (id) => doc.getElementById(id);

    let frameId = null;
    let statusDirty = true;
    let refreshHardware = true;
    const overviewMeters = ['cpu', 'gpu', 'ram', 'disk'].map((name) => ({
        name,
        key: name === 'ram' ? 'ramPct' : name,
        value: undefined,
        fill: undefined,
    }));
    let keepAwakeState = null;
    let appProfileStatus = null;
    let keepAwakeEventRevision = 0;
    let appProfileEventRevision = 0;
    let bridgeStateWired = false;
    let observer = null;
    let watchdog = null;

    function hidden(node) {
        return !node || node.classList.contains('hidden') ||
            node.getAttribute('aria-hidden') === 'true' ||
            node.style?.display === 'none';
    }

    function set(id, value) {
        const node = $(id);
        if (node && node.textContent !== value) node.textContent = value;
    }

    function activePlan() {
        const buttons = Array.from(doc.querySelectorAll('#plan-control [data-plan]'));
        const active = buttons.find((button) =>
            button.classList.contains('text-secondary-container') ||
            button.getAttribute('aria-pressed') === 'true' ||
            button.dataset.active === 'true');
        if (active) return { id: active.dataset.plan, label: active.textContent.trim() };
        const id = currentSettings()?.override?.plan;
        return { id, label: id ? String(id) : '--' };
    }

    function powerSource() {
        const source = $('power-flow-status')?.dataset?.source;
        return api.t(source === 'ac' ? 'state_ac' : source === 'battery' ? 'state_battery' : 'state_unknown');
    }

    function monitoring() {
        const label = $('monitoring-label')?.textContent.trim();
        if (label) return label;
        return $('master-toggle')?.checked ? api.t('state_active') : api.t('state_inactive');
    }

    function overviewValue(m, key) {
        if (!m) return '--%';
        if (key === 'gpu' && !m.gpuAvailable) return 'N/D';
        return Number.isFinite(m[key]) ? Math.round(m[key]) : '--%';
    }

    function onOverview() {
        return !api.state?.view || api.state.view === 'overview';
    }

    function onHardware() {
        return api.state?.view === 'monitoring' && api.state.subviews?.monitoring === 'hardware';
    }

    function metricsChanged() {
        if (onOverview()) return overviewMeters.some((meter) => meter.value !== overviewValue(dashboard?.latest, meter.key));
        return onHardware() && dashboard?.latest && (refreshHardware || dashboard.needsHardware());
    }

    function syncMetrics() {
        if (!onOverview()) {
            if (onHardware() && dashboard?.latest && (refreshHardware || dashboard.needsHardware())) {
                dashboard.renderHardware(refreshHardware);
                refreshHardware = false;
            }
            return;
        }
        for (const meter of overviewMeters) {
            const value = overviewValue(dashboard?.latest, meter.key);
            if (meter.value === value) continue;
            const numeric = typeof value === 'number';
            set('ov-metric-' + meter.name, numeric ? value + '%' : value);
            const fill = numeric ? Math.max(0, Math.min(100, value)) / 100 : 0;
            if (meter.fill !== fill) {
                const node = $('ov-meter-' + meter.name);
                if (node) node.style.transform = 'scaleX(' + fill + ')';
                meter.fill = fill;
            }
            meter.value = value;
        }
    }

    function activeRules() {
        return ['rule-saver-toggle', 'rule-balanced-toggle', 'rule-performance-toggle']
            .map($).filter((toggle) => toggle?.checked).length;
    }

    function refreshBridgeState() {
        if (!Host || !Host.available) return;
        const keepRevision = keepAwakeEventRevision;
        const profileRevision = appProfileEventRevision;
        Host.call('getKeepAwakeState').then((state) => {
            if (keepRevision !== keepAwakeEventRevision) return;
            keepAwakeState = state;
            if (onOverview()) queueStatus();
        }).catch((error) => console.error('getKeepAwakeState failed', error));
        Host.call('getAppPowerProfileStatus').then((status) => {
            if (profileRevision !== appProfileEventRevision) return;
            appProfileStatus = status;
            if (onOverview()) queueStatus();
        }).catch((error) => console.error('getAppPowerProfileStatus failed', error));
    }

    function wireBridgeState() {
        if (bridgeStateWired || !Host || !Host.available) return;
        bridgeStateWired = true;
        Host.on('keepAwakeChanged', (state) => {
            keepAwakeEventRevision += 1;
            keepAwakeState = state;
            if (onOverview()) queueStatus();
        });
        Host.on('appPowerProfileActivityChanged', (status) => {
            appProfileEventRevision += 1;
            appProfileStatus = status;
            if (onOverview()) queueStatus();
        });
        refreshBridgeState();
    }

    function syncQuickButtons(planId) {
        const planAction = planId === 'powerSaver' ? 'saver' : planId;
        const gaming = isGamingModeActive();
        const keepAwake = !!keepAwakeState?.enabled;

        doc.querySelectorAll('#view-overview [data-vm-action]').forEach((button) => {
            const kind = button.dataset.vmAction;
            const active = kind === 'gaming' ? gaming
                : kind === 'keep-awake' ? keepAwake
                : kind === planAction;
            if (button.classList.contains('active') !== active) {
                button.classList.toggle('active', active);
            }
        });
    }

    function syncStatus() {
        const plan = activePlan();
        const overrideChip = $('manual-override-chip');
        const overrideHidden = hidden(overrideChip);
        const automation = $('master-toggle')?.checked && overrideHidden
            ? api.t('state_active') : api.t('state_inactive');

        set('vm-top-plan', plan.label);
        const topPlan = $('vm-top-plan');
        if (topPlan && topPlan.title !== plan.label) topPlan.title = plan.label;
        set('vm-top-automation', automation);

        const battery = $('power-flow-percent')?.textContent.trim() || '';
        const batteryChip = $('vm-top-battery-chip');
        if (battery && battery !== '--' && battery !== '--%') {
            set('vm-top-battery', battery);
            if (batteryChip && batteryChip.classList.contains('hidden')) batteryChip.classList.remove('hidden');
        } else if (batteryChip && !batteryChip.classList.contains('hidden')) {
            batteryChip.classList.add('hidden');
        }

        const overview = onOverview();
        const rulePanel = api.state?.view === 'automations' && api.state.subviews?.automations === 'rules';
        if (overview || rulePanel) {
            const rules = activeRules();
            const rulesLabel = rules === 1
                ? api.t('rules_count_one')
                : api.t('rules_count', { count: rules });
            set(overview ? 'ov-auto-rules' : 'vm-rules-count', rulesLabel);
        }
        if (!overview) return;

        const override = overrideChip && !overrideHidden
            ? ($('manual-override-label')?.textContent.trim() || api.t('state_active'))
            : api.t('state_none');
        set('ov-status-plan', plan.label);
        set('ov-status-power', powerSource());
        set('ov-status-monitoring', monitoring());
        set('ov-status-override', override);
        set('ov-status-automation', automation);
        set('ov-plan-reason', $('active-plan-reason-text')?.textContent.trim() || '');
        set('ov-auto-profile', appProfileStatus?.active ? api.t('profile_detected') : api.t('no_profile'));
        set('ov-auto-gaming', isGamingModeActive() ? api.t('state_active') : api.t('state_inactive'));
        set('ov-auto-scheduled', $('schedule-active') && !hidden($('schedule-active'))
            ? api.t('scheduled_yes') : api.t('scheduled_no'));

        syncQuickButtons(plan.id);
    }

    function visible() {
        return !doc.hidden && getResourceProfile()?.uiVisible !== false;
    }

    function queue() {
        if (frameId !== null || !visible() || (!statusDirty && !metricsChanged())) return;
        frameId = raf(() => {
            frameId = null;
            if (!visible()) return;
            if (statusDirty) {
                statusDirty = false;
                syncStatus();
            }
            syncMetrics();
        });
    }

    function queueStatus() {
        statusDirty = true;
        queue();
    }

    function refreshPresentation() {
        refreshHardware = true;
        queueStatus();
    }

    function syncVisibility() {
        if (!visible()) {
            if (watchdog !== null) timers.clearInterval(watchdog);
            watchdog = null;
            if (frameId !== null) {
                cancelRaf(frameId);
                frameId = null;
            }
        } else if (watchdog === null) {
            watchdog = timers.setInterval(queueStatus, 5000);
            refreshPresentation();
        }
    }

    function observe() {
        wireBridgeState();
        const ids = [
            'plan-control', 'manual-override-chip', 'monitoring-label', 'active-plan-reason',
            'power-flow-percent', 'power-flow-status', 'power-flow-status-icon', 'master-toggle',
        ];
        const ObserverCtor = win.MutationObserver || (typeof MutationObserver !== 'undefined' ? MutationObserver : null);
        if (ObserverCtor) {
            observer = new ObserverCtor(queueStatus);
            ids.map($).filter(Boolean).forEach((node) => observer.observe(node, {
                attributes: true,
                childList: true,
                subtree: true,
                characterData: true,
            }));
            const schedule = $('schedule-active');
            if (schedule) observer.observe(schedule, { attributes: true, attributeFilter: ['class', 'style', 'aria-hidden'] });
        }

        if (dashboard) dashboard.schedule = queue;
        doc.addEventListener('change', queueStatus);
        doc.addEventListener('gamingmodechanged', queueStatus);
        doc.addEventListener('settingsloaded', refreshPresentation);
        doc.addEventListener('voltuiviewchanged', queueStatus);
        doc.addEventListener('voltuisubviewchanged', queueStatus);
        doc.addEventListener('voltuistranslated', refreshPresentation);
        doc.addEventListener('themeChanged', refreshPresentation);
        doc.addEventListener('systeminfoloaded', refreshPresentation);
        doc.addEventListener('visibilitychange', syncVisibility);
        doc.addEventListener('resourceprofilechange', syncVisibility);
        syncVisibility();
    }

    if (api.ready) observe();
    else doc.addEventListener('voltuiready', observe, { once: true });

    return {
        queueStatus,
        syncStatus,
        dispose() {
            observer?.disconnect();
            observer = null;
            if (watchdog !== null) timers.clearInterval(watchdog);
            watchdog = null;
            if (frameId !== null) {
                cancelRaf(frameId);
                frameId = null;
            }
        },
    };
}

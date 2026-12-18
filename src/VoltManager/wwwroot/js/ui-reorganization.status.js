/**
 * Overview and top-bar status projection.
 * Projects the latest dashboard sample separately from DOM and bridge state.
 */
(function () {
    'use strict';

    const api = window.VoltUiReorg = window.VoltUiReorg || {};
    const $ = id => document.getElementById(id);
    let frameId = null;
    let statusDirty = true;
    let refreshHardware = true;
    const dashboard = window.VoltDashboardMetrics;
    const overviewMeters = ['cpu', 'gpu', 'ram', 'disk'].map(name => ({
        name, key: name === 'ram' ? 'ramPct' : name, value: undefined, fill: undefined
    }));
    let keepAwakeState = null;
    let appProfileStatus = null;
    let keepAwakeEventRevision = 0;
    let appProfileEventRevision = 0;
    let bridgeStateWired = false;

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
        const buttons = Array.from(document.querySelectorAll('#plan-control [data-plan]'));
        const active = buttons.find(button =>
            button.classList.contains('text-secondary-container') ||
            button.getAttribute('aria-pressed') === 'true' ||
            button.dataset.active === 'true');
        if (active) return { id: active.dataset.plan, label: active.textContent.trim() };
        const id = window.__voltSettings?.get?.()?.override?.plan;
        return { id, label: id ? String(id) : '--' };
    }

    function powerSource() {
        const status = ($('power-flow-status')?.textContent || '').toLowerCase();
        const icon = $('power-flow-status-icon')?.textContent || '';
        if (/charg|ac|plug|corrente|cargando|充电/.test(status) || /charging|power/.test(icon)) {
            return api.t('state_ac');
        }
        if (/discharg|battery|batteria|descarg|放电/.test(status) || /battery/.test(icon)) {
            return api.t('state_battery');
        }
        return status || api.t('state_unknown');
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
        if (onOverview()) return overviewMeters.some(meter => meter.value !== overviewValue(dashboard?.latest, meter.key));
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
            .map($).filter(toggle => toggle?.checked).length;
    }

    function appProfileActive() {
        return !!appProfileStatus?.active;
    }

    function keepAwakeActive() {
        return !!keepAwakeState?.enabled;
    }

    function refreshBridgeState() {
        if (!window.Host || !Host.available) return;
        const keepRevision = keepAwakeEventRevision;
        const profileRevision = appProfileEventRevision;
        Host.call('getKeepAwakeState').then(state => {
            if (keepRevision !== keepAwakeEventRevision) return;
            keepAwakeState = state;
            if (onOverview()) queueStatus();
        }).catch(error => console.error('getKeepAwakeState failed', error));
        Host.call('getAppPowerProfileStatus').then(status => {
            if (profileRevision !== appProfileEventRevision) return;
            appProfileStatus = status;
            if (onOverview()) queueStatus();
        }).catch(error => console.error('getAppPowerProfileStatus failed', error));
    }

    function wireBridgeState() {
        if (bridgeStateWired || !window.Host || !Host.available) return;
        bridgeStateWired = true;
        Host.on('keepAwakeChanged', state => {
            keepAwakeEventRevision += 1;
            keepAwakeState = state;
            if (onOverview()) queueStatus();
        });
        Host.on('appPowerProfileActivityChanged', status => {
            appProfileEventRevision += 1;
            appProfileStatus = status;
            if (onOverview()) queueStatus();
        });
        refreshBridgeState();
    }

    function syncQuickButtons(planId) {
        const planAction = planId === 'powerSaver' ? 'saver' : planId;
        const gaming = !!window.__voltGamingMode?.isActive?.();
        const keepAwake = keepAwakeActive();

        document.querySelectorAll('#view-overview [data-vm-action]').forEach(button => {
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

        set('ov-auto-profile', appProfileActive()
            ? api.t('profile_detected') : api.t('no_profile'));
        set('ov-auto-gaming', window.__voltGamingMode?.isActive?.()
            ? api.t('state_active') : api.t('state_inactive'));
        set('ov-auto-scheduled', $('schedule-active') && !hidden($('schedule-active'))
            ? api.t('scheduled_yes') : api.t('scheduled_no'));

        syncQuickButtons(plan.id);
    }

    function visible() {
        return !document.hidden && window.VoltResourceProfile?.uiVisible !== false;
    }

    function queue() {
        if (frameId !== null || !visible() || (!statusDirty && !metricsChanged())) return;
        frameId = requestAnimationFrame(() => {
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

    function observe() {
        wireBridgeState();
        const ids = [
            'plan-control', 'manual-override-chip', 'monitoring-label',
            'power-flow-percent', 'power-flow-status', 'power-flow-status-icon', 'master-toggle'
        ];
        const observer = new MutationObserver(queueStatus);
        ids.map($).filter(Boolean).forEach(node => observer.observe(node, {
            attributes: true, childList: true, subtree: true, characterData: true
        }));
        // Overview only projects whether a schedule is active, not its ticking countdown.
        const schedule = $('schedule-active');
        if (schedule) observer.observe(schedule, { attributes: true, attributeFilter: ['class', 'style', 'aria-hidden'] });

        // One eager host listener always stores the raw sample before requesting a paint.
        if (dashboard) dashboard.schedule = queue;
        document.addEventListener('change', queueStatus);
        document.addEventListener('gamingmodechanged', queueStatus);
        document.addEventListener('settingsloaded', refreshPresentation);
        document.addEventListener('voltuiviewchanged', queueStatus);
        document.addEventListener('voltuisubviewchanged', queueStatus);
        document.addEventListener('voltuistranslated', refreshPresentation);
        document.addEventListener('themeChanged', refreshPresentation);
        document.addEventListener('systeminfoloaded', refreshPresentation);

        // Programmatic .checked writes do not fire change or notify MutationObserver.
        // Keep one visible-only fallback for those legacy producers.
        let watchdog = null;
        function syncVisibility() {
            if (!visible()) {
                if (watchdog !== null) clearInterval(watchdog);
                watchdog = null;
                if (frameId !== null && typeof cancelAnimationFrame === 'function') {
                    cancelAnimationFrame(frameId);
                    frameId = null;
                }
            } else if (watchdog === null) {
                watchdog = setInterval(queueStatus, 5000);
                refreshPresentation();
            }
        }
        document.addEventListener('visibilitychange', syncVisibility);
        document.addEventListener('resourceprofilechange', syncVisibility);
        syncVisibility();
    }

    if (api.ready) observe();
    else document.addEventListener('voltuiready', observe, { once: true });
})();

/**
 * Compatibility bridge for modules that navigate using the former route names,
 * especially the guided tour and the update/changelog shortcuts.
 */
(function () {
    'use strict';

    const api = window.VoltUiReorg = window.VoltUiReorg || {};
    const legacyViews = ['home', 'power', 'system', 'changelog'];

    function addLegacyLinks() {
        const nav = document.getElementById('nav-list');
        if (!nav) return;
        legacyViews.forEach(name => {
            if (nav.querySelector(`a[data-view="${name}"]`)) return;
            const item = document.createElement('li');
            item.className = 'hidden';
            item.setAttribute('aria-hidden', 'true');
            item.innerHTML = `<a data-view="${name}" href="#${name}" tabindex="-1"></a>`;
            nav.appendChild(item);
        });
    }

    function exposeTourSubnav() {
        const old = document.getElementById('pm-subnav');
        if (old && !old.closest('.vm-reorg-view')) old.id = 'pm-subnav-legacy';
        const current = document.querySelector('[data-vm-subnav="automations"]');
        if (current) current.id = 'pm-subnav';
    }

    function install() {
        if (api.__legacyRoutesInstalled || !api.activateView) return;
        api.__legacyRoutesInstalled = true;
        addLegacyLinks();
        exposeTourSubnav();
    }

    if (api.ready) install();
    else document.addEventListener('voltuiready', install, { once: true });
})();

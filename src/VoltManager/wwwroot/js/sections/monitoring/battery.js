/**
 * Battery health, live power flow, and history polling/export.
 * Shares power source state with active-plan.js through window.__voltBatteryChannel.
 */
(function () {
    const POWER_FLOW_ICON = {
        charging: 'battery_charging_full', discharging: 'battery_5_bar',
        full: 'battery_full', idle: 'power', unknown: 'battery_unknown',
    };
    const byId = id => document.getElementById(id);
    const batteryHealthSection = byId('battery-health-section');
    const batteryHealthRating = byId('battery-health-rating');
    const batteryHealthPct = byId('battery-health-pct');
    const batteryHealthDetail = byId('battery-health-detail');
    const batteryHealthBar = byId('battery-health-bar');
    const powerFlowSection = byId('power-flow-section');
    const powerFlowIcon = byId('power-flow-icon');
    const powerFlowStatusIcon = byId('power-flow-status-icon');
    const powerFlowStatus = byId('power-flow-status');
    const powerFlowWatts = byId('power-flow-watts');
    const powerFlowPercent = byId('power-flow-percent');
    const powerFlowTimeLabel = byId('power-flow-time-label');
    const powerFlowTime = byId('power-flow-time');
    const powerFlowVoltage = byId('power-flow-voltage');
    const powerFlowDetail = byId('power-flow-detail');
    const batteryHistorySection = byId('battery-history-section');
    const batteryHistoryExport = byId('battery-history-export');
    const batteryHistoryRangeButtons = Array.from(document.querySelectorAll('.battery-history-range-btn'));

    // null = sensor has not answered; false = answered without usable data.
    const batteryReadings = { health: null, flow: null, history: null };
    const powerSources = { plan: '', flow: '' };
    let hasBattery = null, batteryGeneration = 0, batteryStatus = null, powerSourceReceipt = 0;
    let lastBatteryHealth = null, lastPowerFlow = null, lastBatteryHistory = null;
    let powerFlowTimer = null, powerFlowPolling = null;
    let batteryHistoryTimer = null, batteryHistoryPolling = null, batteryRouteActive = false;

    const t = key => (window.I18n?.t ? I18n.t(key) : key);
    const setText = (el, val) => { if (el && el.textContent !== val) el.textContent = val; };
    const show = (node, visible) => { if (node && node.classList.contains('hidden') === visible) node.classList.toggle('hidden', !visible); };
    const formatDuration = min => {
        if (min == null || min < 0) return '--';
        const h = Math.floor(min / 60), m = min % 60;
        return h > 0 ? h + 'h ' + m + 'm' : m + 'm';
    };

    function projectPowerSource() {
        const source = hasBattery === true ? powerSources.plan || powerSources.flow : '';
        if (powerFlowStatus && powerFlowStatus.dataset.source !== source) powerFlowStatus.dataset.source = source;
    }

    function receivePowerSource(channel, source) {
        if (hasBattery === false) return;
        const other = channel === 'flow' ? 'plan' : 'flow';
        powerSources[channel] = source;
        if (source && powerSources[other] !== source) powerSources[other] = '';
        if (source || channel === 'plan') powerSourceReceipt++;
        projectPowerSource();
    }

    function receivePlanSource(state) {
        if (typeof state?.powerSourceKnown !== 'boolean') return;
        const known = state.powerSourceKnown && typeof state.pluggedIn === 'boolean';
        receivePowerSource('plan', known ? (state.pluggedIn ? 'ac' : 'battery') : '');
    }

    function syncBatteryStatus() {
        batteryStatus ||= byId('battery-data-status');
        if (!batteryStatus) return;
        const { health, flow, history } = batteryReadings;
        const needed = hasBattery === true && !health && !flow && !history;
        const pending = health === null || flow === null || history === null;
        setText(batteryStatus, needed ? t(pending ? 'dash_battery_loading' : 'dash_battery_unavailable') : '');
        show(batteryStatus, needed);
    }

    function reportBatteryReading(sensor, usable) {
        if (batteryReadings[sensor] === usable) return;
        batteryReadings[sensor] = usable;
        syncBatteryStatus();
    }

    function renderBatteryHealth(state) {
        lastBatteryHealth = state;
        const ok = hasBattery === true && state?.available === true && Number.isFinite(state.healthPercent);
        reportBatteryReading('health', ok);
        show(batteryHealthSection, ok);
        if (!ok) return;
        const health = state.healthPercent;
        if (batteryHealthRating) {
            batteryHealthRating.textContent = ['excellent', 'good', 'fair', 'poor'].includes(state.rating)
                ? t('dash_battery_health_rating_' + state.rating) : '--';
        }
        const wear = state.wearPercent != null ? state.wearPercent : (100 - health);
        const designWh = state.designedCapacityMwh ? (state.designedCapacityMwh / 1000).toFixed(1) : '--';
        const fullWh = state.fullChargedCapacityMwh != null ? (state.fullChargedCapacityMwh / 1000).toFixed(1) : '--';
        if (batteryHealthDetail) {
            batteryHealthDetail.textContent = fullWh + ' Wh / ' + designWh + ' Wh · ' + wear + '% ' + t('dash_battery_health_wear');
        }
        if (window.VoltFx) {
            window.VoltFx.animateNumber(batteryHealthPct, health, { suffix: '%' });
            window.VoltFx.animateBar(batteryHealthBar, health);
        } else {
            if (batteryHealthPct) batteryHealthPct.textContent = Math.round(health) + '%';
            if (batteryHealthBar) batteryHealthBar.style.width = health + '%';
        }
    }

    function renderPowerFlow(state, freshSource = true) {
        const ok = hasBattery === true && state?.available === true;
        lastPowerFlow = ok ? state : null;
        reportBatteryReading('flow', ok);
        show(powerFlowSection, ok);
        const source = ok ? (state.onAc === true ? 'ac' : state.onAc === false ? 'battery' : '') : '';
        if (freshSource) receivePowerSource('flow', source);
        if (!ok) {
            setText(powerFlowPercent, '--');
            setText(powerFlowStatus, '--');
            setText(powerFlowStatusIcon, '');
            return;
        }
        const status = state.status || 'unknown';
        setText(powerFlowStatus, t('power_flow_status_' + status));
        setText(powerFlowStatusIcon, POWER_FLOW_ICON[status] || POWER_FLOW_ICON.unknown);
        if (powerFlowIcon) powerFlowIcon.textContent = status === 'discharging' ? 'battery_horiz_050' : 'bolt';

        const watts = state.powerWatts;
        if (powerFlowWatts) {
            if (watts == null) powerFlowWatts.textContent = '--';
            else if (window.VoltFx) window.VoltFx.animateNumber(powerFlowWatts, watts, { suffix: ' W', decimals: 1, signed: true });
            else powerFlowWatts.textContent = (watts > 0 ? '+' : '') + watts.toFixed(1) + ' W';
        }
        setText(powerFlowPercent, state.batteryPercent != null ? state.batteryPercent + '%' : '--');

        const knownTime = state.timeKind === 'toEmpty' || state.timeKind === 'toFull';
        if (powerFlowTimeLabel) powerFlowTimeLabel.textContent = t(knownTime && state.timeKind === 'toFull' ? 'power_flow_to_full' : 'power_flow_to_empty');
        if (powerFlowTime) powerFlowTime.textContent = knownTime ? formatDuration(state.minutesRemaining) : '--';
        if (powerFlowVoltage) powerFlowVoltage.textContent = state.voltageVolts != null ? state.voltageVolts.toFixed(2) + ' V' : '--';

        if (powerFlowDetail) {
            const acText = source === 'ac' ? t('power_flow_plugged') : source === 'battery' ? t('power_flow_on_battery') : '--';
            const capText = (state.remainingCapacityMwh != null && state.fullChargedCapacityMwh != null)
                ? ' · ' + (state.remainingCapacityMwh / 1000).toFixed(1) + ' / ' + (state.fullChargedCapacityMwh / 1000).toFixed(1) + ' Wh' : '';
            const sessionText = (!state.onAc && state.sessionWh != null && state.sessionWh > 0)
                ? ' · ' + t('power_flow_session') + ' ' + Number(state.sessionWh).toFixed(1) + ' Wh' : '';
            const stableText = state.estimateStable ? ' · ' + t('power_flow_stable') : '';
            powerFlowDetail.textContent = acText + capText + sessionText + stableText;
        }
    }

    async function pollPowerFlow() {
        if (document.hidden || !Host.available) return;
        const generation = batteryGeneration;
        if (powerFlowPolling === generation) return;
        powerFlowPolling = generation;
        const receipt = powerSourceReceipt;
        try {
            const state = await Host.call('getBatteryPower');
            if (generation === batteryGeneration) renderPowerFlow(state, receipt === powerSourceReceipt);
        } catch (err) {
            if (generation === batteryGeneration) {
                renderPowerFlow(null, receipt === powerSourceReceipt);
                console.error('getBatteryPower failed', err);
            }
        } finally {
            if (powerFlowPolling === generation) powerFlowPolling = null;
        }
    }

    function startPowerFlowPolling() {
        if (!batteryRouteActive || powerFlowTimer || hasBattery !== true || document.hidden) return;
        pollPowerFlow();
        powerFlowTimer = setInterval(pollPowerFlow, 5000);
    }
    function stopPowerFlowPolling() { clearInterval(powerFlowTimer); powerFlowTimer = null; }

    const batteryHistoryRequests = window.VoltManagerBatteryHistory
        ? window.VoltManagerBatteryHistory.createBatteryHistoryRequestCoordinator({
            initialHours: 24,
            async request(hours) {
                const generation = batteryGeneration;
                try { return { generation, payload: await Host.call('getBatteryHistory', { hours }) }; }
                catch (err) { console.error('getBatteryHistory failed', err); return { generation, payload: null }; }
            },
            render(result, hours) {
                if (result.generation === batteryGeneration) renderBatteryHistory(result.payload, hours);
            },
        })
        : null;

    function renderBatteryHistory(payload, requestedHours = batteryHistoryRequests?.getHours() || 24) {
        lastBatteryHistory = { payload, hours: requestedHours };
        const samples = Array.isArray(payload?.samples) ? payload.samples : [];
        const pts = samples.filter(s => Number.isFinite(s?.pct) && Number.isFinite(s.t));
        const ok = hasBattery === true && pts.length >= 2;
        reportBatteryReading('history', ok);
        show(batteryHistorySection, ok);
        if (!ok) { window.VoltBatteryChart?.reset?.(); return; }
        window.VoltBatteryChart?.render?.(pts, requestedHours);
    }

    async function pollBatteryHistory() {
        if (document.hidden || !Host.available || !batteryHistoryRequests) return;
        const generation = batteryGeneration;
        if (batteryHistoryPolling === generation) return;
        batteryHistoryPolling = generation;
        try { await batteryHistoryRequests.refresh(); }
        catch (err) { console.error('getBatteryHistory failed', err); }
        finally { if (batteryHistoryPolling === generation) batteryHistoryPolling = null; }
    }

    function startBatteryHistoryPolling() {
        if (!batteryRouteActive || batteryHistoryTimer || hasBattery !== true || document.hidden) return;
        pollBatteryHistory();
        batteryHistoryTimer = setInterval(pollBatteryHistory, 60000);
    }
    function stopBatteryHistoryPolling() { clearInterval(batteryHistoryTimer); batteryHistoryTimer = null; }

    function applyBatteryPresence(present) {
        if (hasBattery === present) return;
        hasBattery = present;
        const generation = ++batteryGeneration;
        if (present) {
            batteryReadings.health = batteryReadings.flow = batteryReadings.history = null;
            projectPowerSource();
            syncBatteryStatus();
            if (Host.available) {
                Host.call('getBatteryHealth')
                    .then(state => { if (generation === batteryGeneration) renderBatteryHealth(state); })
                    .catch(() => { if (generation === batteryGeneration) renderBatteryHealth(null); });
            }
            startPowerFlowPolling();
            startBatteryHistoryPolling();
        } else {
            powerSources.flow = powerSources.plan = '';
            powerSourceReceipt++;
            projectPowerSource();
            stopPowerFlowPolling();
            stopBatteryHistoryPolling();
            renderBatteryHealth(null);
            renderPowerFlow(null);
            renderBatteryHistory(null);
            syncBatteryStatus();
        }
    }

    batteryHistoryRangeButtons.forEach(button => {
        button.addEventListener('click', () => {
            const selectedHours = Number(button.dataset.hours) || 24;
            batteryHistoryRangeButtons.forEach(b => {
                const active = b === button;
                b.classList.toggle('bg-white/10', active);
                b.classList.toggle('text-secondary-container', active);
                b.setAttribute('aria-pressed', active ? 'true' : 'false');
            });
            batteryHistoryRequests?.setHours(selectedHours);
            if (Host.available && batteryHistoryRequests) {
                batteryHistoryRequests.refresh().catch(err => console.error('getBatteryHistory failed', err));
            }
        });
    });

    batteryHistoryExport?.addEventListener('click', async () => {
        if (!Host.available || batteryHistoryExport.disabled) return;
        batteryHistoryExport.disabled = true;
        try { await Host.call('exportBatteryHistory'); }
        catch (err) { Host.fail(err); }
        finally { batteryHistoryExport.disabled = false; }
    });

    document.addEventListener('voltuiready', syncBatteryStatus);
    document.addEventListener('langchanged', () => {
        syncBatteryStatus();
        if (lastBatteryHealth) renderBatteryHealth(lastBatteryHealth);
        if (lastPowerFlow) renderPowerFlow(lastPowerFlow, false);
        if (lastBatteryHistory) renderBatteryHistory(lastBatteryHistory.payload, lastBatteryHistory.hours);
    });
    document.addEventListener('visibilitychange', () => {
        if (document.hidden) { stopPowerFlowPolling(); stopBatteryHistoryPolling(); }
        else if (batteryRouteActive) { startPowerFlowPolling(); startBatteryHistoryPolling(); }
    });
    const onPresence = e => { if (typeof e?.detail?.hasBattery === 'boolean') applyBatteryPresence(e.detail.hasBattery); };
    document.addEventListener('systeminfoloaded', onPresence);
    document.addEventListener('voltbatteryavailabilitychanged', onPresence);

    window.__voltBatteryChannel = {
        receivePlanSource,
        reportBatteryReading,
        getSourceReceipt: () => powerSourceReceipt,
        getPowerSource: () => powerSources.plan || powerSources.flow || '',
        hasBattery: () => hasBattery,
    };

    if (window.VoltViewLifecycle) {
        VoltViewLifecycle.register('dashboard-battery', {
            matches: route => route.view === 'home' || (route.view === 'monitoring' && route.subviews.monitoring === 'battery'),
            init() {},
            activate() { batteryRouteActive = true; startPowerFlowPolling(); startBatteryHistoryPolling(); },
            deactivate() { batteryRouteActive = false; stopPowerFlowPolling(); stopBatteryHistoryPolling(); },
            dispose() { batteryRouteActive = false; stopPowerFlowPolling(); stopBatteryHistoryPolling(); },
        });
    }
    if (Host.available && typeof window.VoltSystemInfo?.hasBattery === 'boolean') {
        applyBatteryPresence(window.VoltSystemInfo.hasBattery);
    }
})();

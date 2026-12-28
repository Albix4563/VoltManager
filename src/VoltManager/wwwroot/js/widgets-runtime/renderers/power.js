import { formatPlanName } from '../chrome.js';

export function createPowerWidget(ctx) {
    const { doc, win, Host, mount, polling } = ctx;
    let lastPlanId = null;

    function renderPower(state) {
        const watts = doc.getElementById('power-watts');
        const battery = doc.getElementById('power-battery');
        const batteryRow = doc.getElementById('power-battery-row');
        if (batteryRow) {
            const noBattery = state?.message === 'no_battery';
            batteryRow.classList.toggle('hidden', noBattery);
            batteryRow.style.display = noBattery ? 'none' : '';
            batteryRow.setAttribute('aria-hidden', noBattery ? 'true' : 'false');
        }
        if (!watts || !battery) return;
        if (!state || !state.available) {
            watts.textContent = '--';
            battery.textContent = 'AC';
            return;
        }
        watts.textContent = state.powerWatts == null
            ? '--'
            : (state.powerWatts > 0 ? '+' : '') + Number(state.powerWatts).toFixed(1) + ' W';
        if (state.batteryPercent != null) {
            let label = state.batteryPercent + '%';
            if ((state.timeKind === 'toEmpty' || state.timeKind === 'toFull') && state.minutesRemaining != null) {
                const m = state.minutesRemaining;
                const h = Math.floor(m / 60);
                const mm = m % 60;
                label += h > 0 ? ' · ' + h + 'h' + mm + 'm' : ' · ' + mm + 'm';
            }
            battery.textContent = label;
        } else {
            battery.textContent = '--';
        }
    }

    function renderPlan(planId) {
        if (planId !== undefined) lastPlanId = planId;
        const planEl = doc.getElementById('power-plan');
        if (planEl) planEl.textContent = formatPlanName(win, lastPlanId);
    }

    function renderCpuAutomation(autoState) {
        const cpuEl = doc.getElementById('power-auto-cpu');
        const sampleEl = doc.getElementById('power-auto-sample');
        if (cpuEl) {
            const avg = Number(autoState && autoState.averageCpu);
            cpuEl.textContent = Number.isFinite(avg) ? Math.round(avg) + '%' : '--';
        }
        if (sampleEl) {
            const seconds = Number(autoState && autoState.sampleIntervalSeconds);
            sampleEl.textContent = Number.isFinite(seconds) ? Math.round(seconds) + 's' : '--';
        }
    }

    async function poll() {
        renderPower(await Host.call('getBatteryPower'));
    }

    async function pollPlan() {
        try {
            const plan = await Host.call('getActivePlan');
            renderPlan(plan && plan.planId);
        } catch { }
    }

    async function pollCpuAutomation() {
        try {
            const state = await Host.call('getCpuAutomationState');
            renderCpuAutomation(state);
        } catch { }
    }

    function start() {
        mount(
            '<div class="power-row"><span class="widget-muted" data-i18n="widget_power_now">Power</span><strong id="power-watts">--</strong></div>' +
            '<div class="power-row" id="power-battery-row"><span class="widget-muted" data-i18n="widget_battery">Battery</span><strong id="power-battery">--</strong></div>' +
            (ctx.size === 'mini' ? '' :
                '<div class="power-row"><span class="widget-muted" data-i18n="widget_plan">Plan</span><strong id="power-plan">--</strong></div>' +
                '<div class="power-row"><span class="widget-muted" data-i18n="widget_cpu_auto">CPU avg</span><strong id="power-auto-cpu">--</strong></div>' +
                '<div class="power-row"><span class="widget-muted" data-i18n="widget_sample_interval">Sample</span><strong id="power-auto-sample">--</strong></div>')
        );
        polling.sync();
        if (ctx.size !== 'mini') {
            void pollPlan();
            void pollCpuAutomation();
        }
        Host.on('activePlanChanged', (data) => renderPlan(data && data.plan));
        Host.on('cpuAutomationStateChanged', renderCpuAutomation);
    }

    return {
        start,
        poll,
        onLocaleChange() {
            if (win?.I18n?.apply) win.I18n.apply();
            if (lastPlanId) renderPlan(lastPlanId);
        },
    };
}

/**
 * Home dashboard: live metrics rings/bars + power plan segmented control.
 */
(function () {
    const CIRC = 251.2; // 2 * PI * r(40)

    const cpuRing = document.getElementById('cpu-ring');
    const cpuPct = document.getElementById('cpu-pct');
    const gpuRing = document.getElementById('gpu-ring');
    const gpuPct = document.getElementById('gpu-pct');
    const gpuName = document.getElementById('gpu-name');
    const ramPct = document.getElementById('ram-pct');
    const ramBar = document.getElementById('ram-bar');
    const ramDetail = document.getElementById('ram-detail');
    const diskPct = document.getElementById('disk-pct');
    const diskBar = document.getElementById('disk-bar');
    const cpuClock = document.getElementById('cpu-clock');
    const ramClock = document.getElementById('ram-clock');
    const batteryHealthSection = document.getElementById('battery-health-section');
    const batteryHealthRating = document.getElementById('battery-health-rating');
    const batteryHealthPct = document.getElementById('battery-health-pct');
    const batteryHealthDetail = document.getElementById('battery-health-detail');
    const batteryHealthBar = document.getElementById('battery-health-bar');
    const powerFlowSection = document.getElementById('power-flow-section');
    const powerFlowIcon = document.getElementById('power-flow-icon');
    const powerFlowStatusIcon = document.getElementById('power-flow-status-icon');
    const powerFlowStatus = document.getElementById('power-flow-status');
    const powerFlowWatts = document.getElementById('power-flow-watts');
    const powerFlowPercent = document.getElementById('power-flow-percent');
    const powerFlowTimeLabel = document.getElementById('power-flow-time-label');
    const powerFlowTime = document.getElementById('power-flow-time');
    const powerFlowVoltage = document.getElementById('power-flow-voltage');
    const powerFlowDetail = document.getElementById('power-flow-detail');

    function setText(el, value) {
        if (el && el.textContent !== value) el.textContent = value;
    }

    function setRing(circle, label, pct) {
        if (window.VoltFx) { window.VoltFx.animateRing(circle, label, pct); return; }
        circle.style.strokeDashoffset = (CIRC * (1 - pct / 100)).toFixed(1);
        setText(label, Math.round(pct) + '%');
    }

    const initialGpuName = gpuName?.textContent || '';

    function setClockText(element, value) {
        const hide = value == null;
        if (element.classList.contains('hidden') !== hide) element.classList.toggle('hidden', hide);
        if (!hide) setText(element, Math.round(value) + ' MHz');
    }

    // null = this sensor has not answered; false = it answered without usable data.
    const batteryReadings = { health: null, flow: null, history: null };
    let hasBattery = null;
    let batteryGeneration = 0;
    let batteryStatus = null;
    const powerSources = { plan: '', flow: '' };

    function projectPowerSource() {
        const source = hasBattery === true ? powerSources.plan || powerSources.flow : '';
        if (powerFlowStatus.dataset.source !== source) powerFlowStatus.dataset.source = source;
    }

    function receivePowerSource(channel, source) {
        if (hasBattery === false) return;
        const other = channel === 'flow' ? 'plan' : 'flow';
        powerSources[channel] = source;
        // Never revive an older reading contradicted by a newer one. Loss of one sensor
        // alone does not disprove independent, agreeing evidence from the other.
        if (source && powerSources[other] !== source) powerSources[other] = '';
        if (source || channel === 'plan') powerSourceReceipt++;
        projectPowerSource();
    }

    function receivePlanSource(state) {
        if (typeof state?.powerSourceKnown !== 'boolean') return;
        const known = state.powerSourceKnown && typeof state.pluggedIn === 'boolean';
        receivePowerSource('plan', known ? (state.pluggedIn ? 'ac' : 'battery') : '');
    }

    function show(node, visible) {
        if (node && node.classList.contains('hidden') === visible) node.classList.toggle('hidden', !visible);
    }

    function syncBatteryStatus() {
        // The dashboard loads before the shell inserts the monitoring panel.
        batteryStatus ||= document.getElementById('battery-data-status');
        if (!batteryStatus) return;
        const { health, flow, history } = batteryReadings;
        const needed = hasBattery === true && !health && !flow && !history;
        const pending = health === null || flow === null || history === null;
        setText(batteryStatus, needed ? I18n.t(pending ? 'dash_battery_loading' : 'dash_battery_unavailable') : '');
        show(batteryStatus, needed);
    }

    function reportBatteryReading(sensor, usable) {
        if (batteryReadings[sensor] === usable) return;
        batteryReadings[sensor] = usable;
        syncBatteryStatus();
    }
    document.addEventListener('voltuiready', syncBatteryStatus);
    document.addEventListener('langchanged', syncBatteryStatus);

    // ----- Battery health (wear level) -----
    let lastBatteryHealth = null;

    function renderBatteryHealth(state) {
        lastBatteryHealth = state;
        const ok = hasBattery === true && state?.available === true && Number.isFinite(state.healthPercent);
        reportBatteryReading('health', ok);
        show(batteryHealthSection, ok);
        if (!ok) return;

        const health = state.healthPercent;
        batteryHealthRating.textContent = ['excellent','good','fair','poor'].includes(state.rating)
            ? I18n.t('dash_battery_health_rating_' + state.rating) : '--';
        const wear = state.wearPercent != null ? state.wearPercent : (100 - health);
        const designWh = state.designedCapacityMwh ? (state.designedCapacityMwh / 1000).toFixed(1) : '--';
        const fullWh = state.fullChargedCapacityMwh != null ? (state.fullChargedCapacityMwh / 1000).toFixed(1) : '--';
        batteryHealthDetail.textContent =
            fullWh + ' Wh / ' + designWh + ' Wh · ' + wear + '% ' + I18n.t('dash_battery_health_wear');
        if (window.VoltFx) {
            window.VoltFx.animateNumber(batteryHealthPct, health, { suffix: '%' });
            window.VoltFx.animateBar(batteryHealthBar, health);
        } else {
            batteryHealthPct.textContent = Math.round(health) + '%';
            batteryHealthBar.style.width = health + '%';
        }
    }

    document.addEventListener('langchanged', () => {
        if (lastBatteryHealth) renderBatteryHealth(lastBatteryHealth);
    });

    // ----- Power flow (live battery charge/discharge wattage) -----
    let lastPowerFlow = null;
    let powerFlowTimer = null;
    let powerFlowPolling = null;
    let batteryRouteActive = false;
    let activeOverride = null;
    let overrideTimer = null;

    const POWER_FLOW_ICON = {
        charging: 'battery_charging_full',
        discharging: 'battery_5_bar',
        full: 'battery_full',
        idle: 'power',
        unknown: 'battery_unknown',
    };

    function formatDuration(minutes) {
        if (minutes == null || minutes < 0) return '--';
        const h = Math.floor(minutes / 60);
        const m = minutes % 60;
        if (h > 0) return h + 'h ' + m + 'm';
        return m + 'm';
    }

    function renderPowerFlow(state, freshSource = true) {
        const ok = hasBattery === true && state?.available === true;
        lastPowerFlow = ok ? state : null;
        reportBatteryReading('flow', ok);
        show(powerFlowSection, ok);
        const source = ok ? (state.onAc === true ? 'ac' : state.onAc === false ? 'battery' : '') : '';
        if (freshSource) receivePowerSource('flow', source);
        if (!ok) {
            // These readouts also feed the global battery chip. A hidden card is not a fresh sample.
            setText(powerFlowPercent, '--');
            setText(powerFlowStatus, '--');
            setText(powerFlowStatusIcon, '');
            return;
        }

        const status = state.status || 'unknown';
        setText(powerFlowStatus, I18n.t('power_flow_status_' + status));
        const iconName = POWER_FLOW_ICON[status] || POWER_FLOW_ICON.unknown;
        setText(powerFlowStatusIcon, iconName);
        powerFlowIcon.textContent = status === 'discharging' ? 'battery_horiz_050' : 'bolt';

        const watts = state.powerWatts;
        if (watts == null) {
            powerFlowWatts.textContent = '--';
        } else if (window.VoltFx) {
            // signed:true keeps the +/- cue through every chase frame.
            window.VoltFx.animateNumber(powerFlowWatts, watts, { suffix: ' W', decimals: 1, signed: true });
        } else {
            powerFlowWatts.textContent = (watts > 0 ? '+' : '') + watts.toFixed(1) + ' W';
        }

        setText(powerFlowPercent, state.batteryPercent != null ? state.batteryPercent + '%' : '--');

        if (state.timeKind === 'toEmpty' || state.timeKind === 'toFull') {
            powerFlowTimeLabel.textContent = I18n.t(
                state.timeKind === 'toFull' ? 'power_flow_to_full' : 'power_flow_to_empty');
            powerFlowTime.textContent = formatDuration(state.minutesRemaining);
        } else {
            powerFlowTimeLabel.textContent = I18n.t('power_flow_to_empty');
            powerFlowTime.textContent = '--';
        }

        powerFlowVoltage.textContent = state.voltageVolts != null ? state.voltageVolts.toFixed(2) + ' V' : '--';

        const acText = source === 'ac' ? I18n.t('power_flow_plugged') : source === 'battery' ? I18n.t('power_flow_on_battery') : '--';
        const capText = (state.remainingCapacityMwh != null && state.fullChargedCapacityMwh != null)
            ? ' · ' + (state.remainingCapacityMwh / 1000).toFixed(1) + ' / '
              + (state.fullChargedCapacityMwh / 1000).toFixed(1) + ' Wh'
            : '';
        // Session energy (Wh discharged while unplugged) + cue that runtime is EMA-stabilized.
        const sessionText = (!state.onAc && state.sessionWh != null && state.sessionWh > 0)
            ? ' · ' + I18n.t('power_flow_session') + ' ' + Number(state.sessionWh).toFixed(1) + ' Wh'
            : '';
        const stableText = state.estimateStable ? ' · ' + I18n.t('power_flow_stable') : '';
        powerFlowDetail.textContent = acText + capText + sessionText + stableText;
    }

    async function pollPowerFlow() {
        if (document.hidden) return;
        const generation = batteryGeneration;
        if (!Host.available || powerFlowPolling === generation) return;
        powerFlowPolling = generation;
        const sourceReceipt = powerSourceReceipt;
        try {
            const state = await Host.call('getBatteryPower');
            if (generation === batteryGeneration) renderPowerFlow(state, sourceReceipt === powerSourceReceipt);
        } catch (err) {
            if (generation === batteryGeneration) {
                renderPowerFlow(null, sourceReceipt === powerSourceReceipt);
                console.error('getBatteryPower failed', err);
            }
        } finally {
            if (powerFlowPolling === generation) powerFlowPolling = null;
        }
    }

    function startPowerFlowPolling() {
        if (!batteryRouteActive) return;
        if (powerFlowTimer || hasBattery !== true || document.hidden) return;
        pollPowerFlow();
        powerFlowTimer = setInterval(pollPowerFlow, 5000);
    }

    function stopPowerFlowPolling() {
        clearInterval(powerFlowTimer);
        powerFlowTimer = null;
    }

    document.addEventListener('langchanged', () => {
        if (lastPowerFlow) renderPowerFlow(lastPowerFlow, false);
    });

    // ----- Battery history (charge % sparkline over time) -----
    const batteryHistorySection = document.getElementById('battery-history-section');
    const batteryHistoryRange = document.getElementById('battery-history-range');
    const batteryHistoryCurrent = document.getElementById('battery-history-current');
    const batteryHistoryStats = document.getElementById('battery-history-stats');
    const batteryHistoryLine = document.getElementById('battery-history-line');
    const batteryHistoryArea = document.getElementById('battery-history-area');
    const batteryHistoryWattLine = document.getElementById('battery-history-watt-line');
    const batteryHistorySourceStrip = document.getElementById('battery-history-source-strip');
    const batteryHistoryExport = document.getElementById('battery-history-export');
    const batteryHistoryRangeButtons = Array.from(document.querySelectorAll('.battery-history-range-btn'));
    let lastBatteryHistory = null;
    let batteryHistoryTimer = null;
    let batteryHistoryPolling = null;
    const batteryHistoryRequests = window.VoltManagerBatteryHistory.createBatteryHistoryRequestCoordinator({
        initialHours: 24,
        async request(hours) {
            const generation = batteryGeneration;
            try { return { generation, payload: await Host.call('getBatteryHistory', { hours }) }; }
            catch (err) {
                console.error('getBatteryHistory failed', err);
                return { generation, payload: null };
            }
        },
        render(result, hours) {
            // The coordinator rejects superseded ranges, including unsuccessful reads.
            if (result.generation === batteryGeneration) renderBatteryHistory(result.payload, hours);
        },
    });

    function renderBatteryHistory(payload, requestedHours = batteryHistoryRequests.getHours()) {
        lastBatteryHistory = { payload, hours: requestedHours };
        const samples = Array.isArray(payload?.samples) ? payload.samples : [];
        const raw = samples.filter(s => Number.isFinite(s?.pct) && Number.isFinite(s.t));
        // Need at least two points to draw a trend; otherwise hide the whole card.
        const ok = hasBattery === true && raw.length >= 2;
        reportBatteryReading('history', ok);
        show(batteryHistorySection, ok);
        if (!ok) return;
        const pts = raw;

        const W = 100, H = 32, padY = 2;
        const t0 = pts[0].t;
        const t1 = pts[pts.length - 1].t;
        const span = Math.max(1, t1 - t0);
        const x = (t) => (t - t0) / span * W;
        const y = (pct) => H - padY - (pct / 100) * (H - padY * 2);

        let d = '';
        pts.forEach((s, i) => {
            d += (i === 0 ? 'M' : 'L') + x(s.t).toFixed(2) + ' ' + y(s.pct).toFixed(2) + ' ';
        });
        d = d.trim();
        batteryHistoryLine.setAttribute('d', d);
        batteryHistoryArea.setAttribute('d',
            d + ' L' + W.toFixed(2) + ' ' + H + ' L0 ' + H + ' Z');

        const watts = pts.filter(s => s.w != null).map(s => Number(s.w)).filter(Number.isFinite);
        const maxAbsW = Math.max(1, ...watts.map(Math.abs));
        let wattPath = '';
        let wattStarted = false;
        pts.forEach(s => {
            if (s.w == null) { wattStarted = false; return; }
            const value = Number(s.w);
            if (!Number.isFinite(value)) { wattStarted = false; return; }
            const yW = H / 2 - (value / maxAbsW) * (H / 2 - padY);
            wattPath += (wattStarted ? 'L' : 'M') + x(s.t).toFixed(2) + ' ' + yW.toFixed(2) + ' ';
            wattStarted = true;
        });
        batteryHistoryWattLine?.setAttribute('d', wattPath.trim());

        if (batteryHistorySourceStrip) {
            const sourceHtml = pts.map(s =>
                '<span class="battery-source-seg ' + (s.ac ? 'is-ac' : 'is-dc') + '" title="' +
                (s.ac ? I18n.t('battery_history_ac') : I18n.t('battery_history_dc')) + '"></span>'
            ).join('');
            if (batteryHistorySourceStrip.innerHTML !== sourceHtml)
                batteryHistorySourceStrip.innerHTML = sourceHtml;
        }

        const cur = pts[pts.length - 1].pct;
        batteryHistoryCurrent.textContent = cur + '%';
        batteryHistoryRange.textContent =
            I18n.t('battery_history_window').replace(
                '{span}',
                window.VoltManagerBatteryHistory.formatSelectedWindow(requestedHours)
            );

        let min = raw[0].pct, max = raw[0].pct;
        for (const s of raw) { if (s.pct < min) min = s.pct; if (s.pct > max) max = s.pct; }
        const discharge = watts.filter(w => w < 0).map(Math.abs);
        const extras = [];
        if (discharge.length) extras.push(I18n.t('battery_history_avg_power') + ' ' + (discharge.reduce((a, b) => a + b, 0) / discharge.length).toFixed(1) + ' W');
        batteryHistoryStats.textContent =
            I18n.t('battery_history_min') + ' ' + min + '% · ' +
            I18n.t('battery_history_max') + ' ' + max + '% · ' +
            raw.length + ' ' + I18n.t('battery_history_samples') +
            (extras.length ? ' · ' + extras.join(' · ') : '');
    }

    async function pollBatteryHistory() {
        if (document.hidden) return;
        const generation = batteryGeneration;
        if (!Host.available || batteryHistoryPolling === generation) return;
        batteryHistoryPolling = generation;
        try {
            await batteryHistoryRequests.refresh();
        } catch (err) {
            console.error('getBatteryHistory failed', err);
        } finally {
            if (batteryHistoryPolling === generation) batteryHistoryPolling = null;
        }
    }

    function startBatteryHistoryPolling() {
        if (!batteryRouteActive) return;
        if (batteryHistoryTimer || hasBattery !== true || document.hidden) return;
        pollBatteryHistory();
        batteryHistoryTimer = setInterval(pollBatteryHistory, 60000);
    }

    function stopBatteryHistoryPolling() {
        clearInterval(batteryHistoryTimer);
        batteryHistoryTimer = null;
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
            batteryHistoryRequests.setHours(selectedHours);
            if (!Host.available) return;
            batteryHistoryRequests.refresh().catch(err => {
                console.error('getBatteryHistory failed', err);
            });
        });
    });

    batteryHistoryExport?.addEventListener('click', async () => {
        if (!Host.available || batteryHistoryExport.disabled) return;
        batteryHistoryExport.disabled = true;
        try { await Host.call('exportBatteryHistory'); }
        catch (err) { Host.fail(err); }
        finally { batteryHistoryExport.disabled = false; }
    });

    document.addEventListener('langchanged', () => {
        if (lastBatteryHistory) {
            renderBatteryHistory(lastBatteryHistory.payload, lastBatteryHistory.hours);
        }
    });

    // The eager dashboard owns the last raw sample, including while hidden or before
    // the reorganized shell loads. A route change can therefore paint immediately.
    const viewHome = document.getElementById('view-home');
    const hardwareFields = ['cpu', 'gpuAvailable', 'ramPct', 'disk', 'cpuClock', 'ramClock', 'ramUsedGb', 'ramTotalGb'];
    const drawnHardware = {};
    const metrics = window.VoltDashboardMetrics = { latest: null, schedule: null, needsHardware, renderHardware };

    function needsHardware() {
        const m = metrics.latest;
        return m && (hardwareFields.some(key => drawnHardware[key] !== m[key]) ||
            (m.gpuAvailable && drawnHardware.gpu !== m.gpu));
    }

    function renderHardware(force = false) {
        const m = metrics.latest;
        if (!m) return;
        const changed = key => force || m[key] !== drawnHardware[key];
        if (changed('cpuClock')) setClockText(cpuClock, m.cpuClock);
        if (changed('ramClock')) setClockText(ramClock, m.ramClock);
        if (changed('cpu')) setRing(cpuRing, cpuPct, m.cpu);
        if (changed('gpuAvailable') || (m.gpuAvailable && changed('gpu'))) {
            if (m.gpuAvailable) {
                setRing(gpuRing, gpuPct, m.gpu);
                setText(gpuName, window.VoltSystemInfo?.gpuName || initialGpuName);
            } else {
                setRing(gpuRing, null, 0);
                setText(gpuPct, 'N/D');
                setText(gpuName, I18n.t('dash_gpu_unavailable'));
            }
        }
        if (changed('ramPct')) renderUsage(ramPct, ramBar, m.ramPct);
        if (changed('disk')) renderUsage(diskPct, diskBar, m.disk);
        if (changed('ramUsedGb') || changed('ramTotalGb')) {
            setText(ramDetail, m.ramUsedGb.toFixed(1) + ' GB / ' + m.ramTotalGb.toFixed(1) + ' GB In Use');
        }
        for (const key of hardwareFields) drawnHardware[key] = m[key];
        drawnHardware.gpu = m.gpu;
    }

    function renderUsage(label, bar, pct) {
        if (window.VoltFx) {
            window.VoltFx.animateNumber(label, pct, { suffix: '%' });
            window.VoltFx.animateBar(bar, pct);
        } else {
            setText(label, Math.round(pct) + '%');
            bar.style.width = pct + '%';
        }
    }

    Host.on('metrics', m => {
        if (!m) return;
        metrics.latest = m;
        if (metrics.schedule) { metrics.schedule(); return; }
        // Keep Hardware usable until the lazy projection actually attaches.
        if (document.hidden || window.VoltResourceProfile?.uiVisible === false) return;
        const shell = window.VoltUiReorg;
        const hardwareVisible = shell?.ready
            ? shell.state?.view === 'monitoring' && shell.state.subviews?.monitoring === 'hardware'
            : viewHome && !viewHome.classList.contains('hidden');
        if (hardwareVisible && needsHardware()) renderHardware();
    });

    // ----- Top Processes -----
    const processesList = document.getElementById('processes-list');
    const processesStatus = document.getElementById('processes-status');
    const PROC_COUNT = 8;
    const procRows = [];
    let processTable = null;
    let lastProcesses = null;
    let failedProcessReadAt = null;
    let processMessage = 'dash_proc_loading';
    let processesTimer = null;
    let processesPolling = false;
    let processRouteActive = false;

    function clampPercent(value) {
        value = Number(value) || 0;
        return Math.max(0, Math.min(100, value));
    }

    function formatRam(mb) {
        mb = Number(mb) || 0;
        if (mb >= 1024) {
            const gb = mb / 1024;
            return gb >= 10 ? Math.round(gb) + ' GB' : gb.toFixed(1) + ' GB';
        }
        return Math.round(mb) + ' MB';
    }

    function setProcessMeter(fill, pct) {
        var next = 'scaleX(' + (clampPercent(pct) / 100).toFixed(3) + ')';
        if (fill.style.transform !== next) fill.style.transform = next;
    }

    function getProcessLoad(cpu) {
        if (cpu >= 20) return 'high';
        if (cpu >= 8) return 'medium';
        return 'low';
    }

    function buildMetricCell(kind) {
        var metric = document.createElement('div');
        metric.className = 'process-metric process-' + kind;

        var value = document.createElement('span');
        value.className = 'process-value';

        var meter = document.createElement('div');
        meter.className = 'process-meter';

        var fill = document.createElement('div');
        fill.className = 'process-meter-fill';

        meter.appendChild(fill);
        metric.appendChild(value);
        metric.appendChild(meter);

        return { root: metric, value: value, fill: fill };
    }

    function buildProcessRows() {
        if (processTable) return;

        var table = document.createElement('div');
        table.className = 'process-table';

        var header = document.createElement('div');
        header.className = 'process-head';
        var hName = document.createElement('span');
        hName.className = 'process-head-name';
        hName.setAttribute('data-i18n', 'dash_proc_name');
        hName.textContent = I18n.t('dash_proc_name');
        var hCpu = document.createElement('span');
        hCpu.className = 'process-head-metric';
        hCpu.textContent = 'CPU';
        var hRam = document.createElement('span');
        hRam.className = 'process-head-metric';
        hRam.textContent = 'RAM';
        header.appendChild(hName);
        header.appendChild(hCpu);
        header.appendChild(hRam);
        table.appendChild(header);

        for (var i = 0; i < PROC_COUNT; i++) {
            var row = document.createElement('div');
            row.className = 'process-row hidden';

            var nameCell = document.createElement('div');
            nameCell.className = 'process-name-cell';

            var rankEl = document.createElement('span');
            rankEl.className = 'process-rank';

            var nameBlock = document.createElement('div');
            nameBlock.className = 'process-name-block';

            var nameEl = document.createElement('span');
            nameEl.className = 'process-name';

            var metaEl = document.createElement('span');
            metaEl.className = 'process-meta';

            nameBlock.appendChild(nameEl);
            nameBlock.appendChild(metaEl);
            nameCell.appendChild(rankEl);
            nameCell.appendChild(nameBlock);

            var cpu = buildMetricCell('cpu');
            var ram = buildMetricCell('ram');

            row.appendChild(nameCell);
            row.appendChild(cpu.root);
            row.appendChild(ram.root);
            table.appendChild(row);

            procRows.push({
                row: row,
                rankEl: rankEl,
                nameEl: nameEl,
                metaEl: metaEl,
                cpuEl: cpu.value,
                cpuFill: cpu.fill,
                ramEl: ram.value,
                ramFill: ram.fill,
            });
        }

        processTable = table;
        processesList.appendChild(table);
    }

    function setProcessMessage(key) {
        if (processMessage === key) return;
        processMessage = key;
        if (key) processesStatus.dataset.i18n = key;
        else processesStatus.removeAttribute('data-i18n');
        setText(processesStatus, key ? I18n.t(key) : '');
        show(processesStatus, !!key);
    }

    function sameProcess(p, previous) {
        return p.pid === previous.pid && p.name === previous.name && p.instances === previous.instances &&
            p.cpuPercent === previous.cpuPercent && p.ramMb === previous.ramMb;
    }

    function renderProcesses(procs) {
        if (!Array.isArray(procs)) {
            setProcessMessage(lastProcesses?.length ? 'dash_proc_stale' : 'dash_proc_error');
            return;
        }
        setProcessMessage(procs.length ? null : 'dash_proc_empty');
        // The bridge may replay a cached array, or deserialize identical rows afresh.
        // Neither case requires scanning or writing the DOM.
        if (lastProcesses?.length === procs.length && procs.every((p,i) => sameProcess(p,lastProcesses[i]))) return;
        lastProcesses = procs;
        if (procs.length === 0 && !processTable) return;
        buildProcessRows();
        show(processTable, procs.length > 0);

        var maxRam = Math.max.apply(null, procs.map(function (p) { return Number(p.ramMb) || 0; }).concat([1]));

        for (var i = 0; i < PROC_COUNT; i++) {
            var r = procRows[i];
            if (i < procs.length) {
                var p = procs[i];
                var cpu = Number(p.cpuPercent) || 0;
                var ram = Number(p.ramMb) || 0;
                var instances = Number(p.instances) || 1;
                var load = getProcessLoad(cpu);

                if (r.row.classList.contains('hidden')) r.row.classList.remove('hidden');
                if (r.row.dataset.load !== load) r.row.dataset.load = load;
                setText(r.rankEl, '#' + (i + 1));
                setText(r.nameEl, p.name || I18n.t('dash_proc_name'));
                setText(r.metaEl, (instances > 1 ? instances + '× · ' : '') + 'PID ' + (p.pid ?? '--'));
                setText(r.cpuEl, cpu.toFixed(1) + '%');
                setText(r.ramEl, formatRam(ram));
                setProcessMeter(r.cpuFill, cpu);
                setProcessMeter(r.ramFill, (ram / maxRam) * 100);
            } else if (!r.row.classList.contains('hidden')) {
                r.row.classList.add('hidden');
            }
        }
    }

    async function pollProcesses() {
        if (document.hidden || processesList.closest('.hidden') ||
            window.VoltResourceProfile?.allowProcessPolling === false) return;
        if (!Host.available || processesPolling) return;
        // Inside the resource throttle the bridge replays its cache (initially []).
        // After a rejection only a new native read can confirm that list is current.
        const cacheMs = Number(window.VoltResourceProfile?.processPollingIntervalMs) || 0;
        if (failedProcessReadAt !== null && Date.now() - failedProcessReadAt < cacheMs) return;
        processesPolling = true;
        let dispatchedAt = Date.now();
        try {
            const request = Host.call('getTopProcesses', { count: PROC_COUNT });
            dispatchedAt = Date.now();
            const result = await request;
            failedProcessReadAt = Array.isArray(result) ? null : dispatchedAt;
            renderProcesses(result);
        } catch (err) {
            failedProcessReadAt = dispatchedAt;
            setProcessMessage(lastProcesses?.length ? 'dash_proc_stale' : 'dash_proc_error');
            console.error('getTopProcesses failed', err);
        } finally {
            processesPolling = false;
        }
    }

    function processPollInterval() {
        // Polling cost follows the hardware, not the user's animation level.
        const tier = document.documentElement.dataset.hwTier || document.documentElement.dataset.perfTier;
        return Math.max(tier === 'lite' ? 10000 : tier === 'balanced' ? 6000 : 3000,
            Number(window.VoltResourceProfile?.processPollingIntervalMs) || 0);
    }

    function startProcessPolling() {
        if (!processRouteActive) return;
        if (processesTimer || document.hidden || processesList.closest('.hidden') ||
            window.VoltResourceProfile?.allowProcessPolling === false) return;
        pollProcesses();
        processesTimer = setInterval(pollProcesses, processPollInterval());
    }

    function stopProcessPolling() {
        clearInterval(processesTimer);
        processesTimer = null;
    }

    function stopDashboardPolling() {
        stopProcessPolling();
        stopPowerFlowPolling();
        stopBatteryHistoryPolling();
    }

    function syncDashboardVisibility() {
        if (document.hidden) {
            stopDashboardPolling();
            if (overrideTimer) {
                clearInterval(overrideTimer);
                overrideTimer = null;
            }
            return;
        }
        if (processRouteActive) startProcessPolling();
        if (batteryRouteActive) {
            startPowerFlowPolling();
            startBatteryHistoryPolling();
        }
        renderOverrideStatus(activeOverride);
    }

    document.addEventListener('visibilitychange', syncDashboardVisibility);
    document.addEventListener('resourceprofilechange', () => {
        stopProcessPolling();
        startProcessPolling();
    });
    document.addEventListener('perftierchange', () => {
        stopProcessPolling();
        startProcessPolling();
    });

    if (window.VoltViewLifecycle) {
        VoltViewLifecycle.register('dashboard-processes', {
            matches: route => route.view === 'home' ||
                (route.view === 'monitoring' && route.subviews.monitoring === 'processes'),
            init() {},
            activate() { processRouteActive = true; startProcessPolling(); },
            deactivate() { processRouteActive = false; stopProcessPolling(); },
            dispose() { processRouteActive = false; stopProcessPolling(); },
        });

        VoltViewLifecycle.register('dashboard-battery', {
            matches: route => route.view === 'home' ||
                (route.view === 'monitoring' && route.subviews.monitoring === 'battery'),
            init() {},
            activate() {
                batteryRouteActive = true;
                startPowerFlowPolling();
                startBatteryHistoryPolling();
            },
            deactivate() {
                batteryRouteActive = false;
                stopPowerFlowPolling();
                stopBatteryHistoryPolling();
            },
            dispose() {
                batteryRouteActive = false;
                stopPowerFlowPolling();
                stopBatteryHistoryPolling();
            },
        });
    }
    // ----- Power plan segmented control -----
    const planButtons = Array.from(document.querySelectorAll('#plan-control button'));
    const pill = document.getElementById('plan-pill');
    const overrideChip = document.getElementById('manual-override-chip');
    const overrideLabel = document.getElementById('manual-override-label');
    const clearOverrideBtn = document.getElementById('btn-clear-manual-override');
    const powerSourcePlanHome = document.getElementById('pref-power-source-plan-home');
    const powerSourcePlanHomeToggle = document.getElementById('toggle-power-source-plan-home');
    const lowBatteryThresholdInput = document.getElementById('low-battery-threshold-input');
    const activePlanReasonText = document.getElementById('active-plan-reason-text');
    const activePlanReasonIcon = document.getElementById('active-plan-reason-icon');
    const openPlanHistoryButton = document.getElementById('open-plan-history');
    const gamingModeHome = document.getElementById('pref-gaming-mode-home');
    const gamingModeHomeToggle = document.getElementById('toggle-gaming-mode-home');
    const overrideOverlay = document.getElementById('manual-override-overlay');
    const overridePlanLabel = document.getElementById('manual-override-plan');
    const overrideWarning = document.getElementById('manual-override-warning');
    const overrideConfirm = document.getElementById('btn-manual-override-confirm');
    const overrideCancel = document.getElementById('btn-manual-override-cancel');
    const overrideOptions = Array.from(document.querySelectorAll('.manual-override-option'));
    const planOrder = ['powerSaver', 'balanced', 'performance'];
    let switching = false;
    let pendingPlan = null;
    let pendingForever = false;
    let pendingHours = null;
    let activePlanReasonState = null;

    function reflectPlan(plan) {
        const index = planOrder.indexOf(plan);
        planButtons.forEach((b) => {
            b.classList.remove('text-secondary-container', 'font-semibold');
            b.classList.add('text-on-surface-variant');
        });
        if (index < 0) {
            // Unknown/custom plan active: park the pill out of view.
            pill.style.opacity = '0';
            return;
        }
        pill.style.opacity = '1';
        pill.style.transform = 'translateX(' + (index * 102) + '%)';
        const btn = planButtons[index];
        btn.classList.add('text-secondary-container', 'font-semibold');
        btn.classList.remove('text-on-surface-variant');
    }

    function planName(plan) {
        const key = {
            powerSaver: 'dash_plan_saver',
            balanced: 'dash_plan_balanced',
            performance: 'dash_plan_performance',
        }[plan];
        return key ? I18n.t(key) : plan;
    }

    function renderActivePlanReason(state) {
        activePlanReasonState = state || { source: 'system', detail: '' };
        if (!activePlanReasonText) return;
        const source = activePlanReasonState.source || 'system';
        const detail = String(activePlanReasonState.detail || '');
        const map = {
            manualOverride: ['lock', 'plan_reason_manual'],
            powerSource: [detail.startsWith('low_battery') ? 'battery_alert' : 'power', detail.startsWith('low_battery') ? 'plan_reason_low_battery' : 'plan_reason_power_source'],
            idle: ['bedtime', 'plan_reason_idle'],
            appProfile: ['app_shortcut', 'plan_reason_app_profile'],
            heavyApp: ['sports_esports', 'plan_reason_heavy_app'],
            cpuAutomation: ['speed', 'plan_reason_cpu'],
            system: ['settings', 'plan_reason_system'],
        };
        const [icon, key] = map[source] || map.system;
        activePlanReasonIcon.textContent = icon;
        let text = I18n.t(key);
        if ((source === 'appProfile' || source === 'heavyApp') && detail) text += ' · ' + detail;
        activePlanReasonText.textContent = text;
    }

    openPlanHistoryButton?.addEventListener('click', () => {
        if (window.VoltUiReorg?.activateView && window.VoltUiReorg?.activateSubview) {
            const disclosure = document.getElementById('vm-power-history-disclosure');
            if (disclosure) disclosure.open = true;
            VoltUiReorg.activateView('power-plans', true);
            VoltUiReorg.activateSubview('power-plans', 'active');
            disclosure?.scrollIntoView({ block: 'start' });
            return;
        }
        document.querySelector('#nav-list a[data-view="power"]')?.click();
        setTimeout(() => document.querySelector('#view-power .pm-seg[data-pm="history"]')?.click(), 0);
    });

    function formatRemaining(expiresAtUtc) {
        const expires = new Date(expiresAtUtc);
        const ms = Math.max(0, expires.getTime() - Date.now());
        const totalMinutes = Math.ceil(ms / 60000);
        const hours = Math.floor(totalMinutes / 60);
        const minutes = totalMinutes % 60;
        if (hours > 0) return hours + 'h ' + minutes + 'm';
        return minutes + 'm';
    }

    function renderOverrideStatus(override) {
        activeOverride = override || null;
        if (overrideTimer) {
            clearInterval(overrideTimer);
            overrideTimer = null;
        }

        if (!activeOverride) {
            overrideChip.classList.add('hidden');
            overrideChip.classList.remove('flex');
            return;
        }

        const update = () => {
            overrideChip.classList.remove('hidden');
            overrideChip.classList.add('flex');
            if (!activeOverride.expiresAtUtc) {
                overrideLabel.textContent = I18n.t('override_locked_forever');
                return;
            }
            overrideLabel.textContent = I18n.t('override_locked_until') + formatRemaining(activeOverride.expiresAtUtc);
        };

        update();
        if (activeOverride.expiresAtUtc && !document.hidden) overrideTimer = setInterval(update, 30000);
    }

    function setMiniToggle(el, on) {
        if (!el) return;
        el.dataset.on = on ? 'true' : 'false';
        el.dataset.state = on ? 'on' : 'off';
        const stateAttribute = el.getAttribute?.('role') === 'switch' ? 'aria-checked' : 'aria-pressed';
        el.setAttribute(stateAttribute, on ? 'true' : 'false');
    }

    function normalizePowerSourcePlan(settings) {
        if (!settings.powerSourcePlan) {
            settings.powerSourcePlan = { enabled: true, pluggedPlan: 'performance', unpluggedMode: 'previous', lowBatteryThresholdPercent: 20 };
        }
        settings.powerSourcePlan.enabled = settings.powerSourcePlan.enabled !== false;
        const threshold = Number(settings.powerSourcePlan.lowBatteryThresholdPercent);
        settings.powerSourcePlan.lowBatteryThresholdPercent = Number.isFinite(threshold)
            ? Math.max(5, Math.min(50, Math.round(threshold)))
            : 20;
        return settings.powerSourcePlan;
    }

    function renderPowerSourcePlanState(state) {
        const enabled = state ? !!state.enabled : true;
        setMiniToggle(powerSourcePlanHomeToggle, enabled);
        if (lowBatteryThresholdInput && state && Number.isFinite(Number(state.lowBatteryThresholdPercent)))
            lowBatteryThresholdInput.value = String(state.lowBatteryThresholdPercent);
        if (window.__voltSettings) {
            const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
            const cfg = normalizePowerSourcePlan(settings);
            cfg.enabled = enabled;
            if (state && Number.isFinite(Number(state.lowBatteryThresholdPercent)))
                cfg.lowBatteryThresholdPercent = Number(state.lowBatteryThresholdPercent);
        }
    }

    function coerceGamingModeState(data) {
        if (data && data.state) return data.state;
        return data || { active: false };
    }

    function renderGamingModeState(data) {
        const state = coerceGamingModeState(data);
        setMiniToggle(gamingModeHomeToggle, !!state.active);
    }

    async function setGamingModeFromHome(enabled) {
        if (!Host.available) return;
        renderGamingModeState({ active: enabled });
        try {
            const res = window.__voltGamingMode && window.__voltGamingMode.setEnabled
                ? await window.__voltGamingMode.setEnabled(enabled)
                : await Host.call('setGamingMode', { enabled });
            renderGamingModeState(res);
        } catch (err) {
            renderGamingModeState({ active: !enabled });
            Host.fail(err);
        }
    }

    function resetOverrideModal() {
        pendingForever = false;
        pendingHours = null;
        overrideWarning.classList.add('hidden');
        overrideConfirm.classList.add('hidden');
        overrideOptions.forEach((option) => {
            option.classList.remove('bg-white/10', 'text-secondary-container');
        });
    }

    function closeOverrideModal() {
        overrideOverlay.style.display = 'none';
        overrideOverlay.classList.add('hidden');
        overrideOverlay.classList.remove('flex');
        pendingPlan = null;
        resetOverrideModal();
    }

    function openOverrideModal(plan) {
        pendingPlan = plan;
        resetOverrideModal();
        overridePlanLabel.textContent = planName(plan);
        overrideOverlay.style.display = 'flex';
        overrideOverlay.classList.remove('hidden');
        overrideOverlay.classList.add('flex');
    }
    window.openOverrideModal = openOverrideModal;

    async function applyOverride() {
        if (!pendingPlan || switching) return;
        switching = true;
        const previous = planButtons.find(b => b.classList.contains('text-secondary-container'));
        reflectPlan(pendingPlan);
        try {
            const payload = { plan: pendingPlan };
            if (!pendingForever) payload.hours = pendingHours;
            const res = await Host.call('setManualOverride', payload);
            if (!res.success && previous) reflectPlan(previous.dataset.plan);
            renderOverrideStatus(res.override);
            closeOverrideModal();
        } catch (err) {
            if (previous) reflectPlan(previous.dataset.plan);
            Host.fail(err, (msg) => {
                if (overrideWarning) {
                    overrideWarning.textContent = msg;
                    overrideWarning.classList.remove('hidden');
                }
            });
        } finally {
            switching = false;
        }
    }

    planButtons.forEach((btn) => {
        btn.addEventListener('click', () => {
            if (switching) return;
            openOverrideModal(btn.dataset.plan);
        });
    });

    overrideOptions.forEach((option) => {
        option.addEventListener('click', async () => {
            overrideOptions.forEach((o) => o.classList.remove('bg-white/10', 'text-secondary-container'));
            option.classList.add('bg-white/10', 'text-secondary-container');

            pendingForever = option.dataset.forever === 'true';
            pendingHours = pendingForever ? null : Number(option.dataset.hours);
            overrideWarning.classList.toggle('hidden', !pendingForever);
            overrideConfirm.classList.toggle('hidden', !pendingForever);
            if (!pendingForever) await applyOverride();
        });
    });

    overrideConfirm.addEventListener('click', applyOverride);
    overrideCancel.addEventListener('click', closeOverrideModal);
    overrideOverlay.addEventListener('click', (event) => {
        if (event.target === overrideOverlay) closeOverrideModal();
    });

    clearOverrideBtn.addEventListener('click', async () => {
        try {
            const res = await Host.call('clearManualOverride');
            renderOverrideStatus(res.override);
        } catch (err) {
            Host.fail(err, (msg) => {
                if (overrideWarning) {
                    overrideWarning.textContent = msg;
                    overrideWarning.classList.remove('hidden');
                }
            });
        }
    });

    powerSourcePlanHome?.addEventListener('click', async () => {
        if (!Host.available) return;
        const enable = powerSourcePlanHomeToggle?.dataset.on !== 'true';
        const revision = ++powerSwitchRevision;
        powerSourcePlanRevision++;
        setMiniToggle(powerSourcePlanHomeToggle, enable);
        try {
            const state = await Host.call('setPowerSourcePlanSwitch', { enabled: enable });
            // This command owns the switch, not a threshold edited while its reply was in flight.
            if (revision === powerSwitchRevision && typeof state?.enabled === 'boolean')
                renderPowerSourcePlanState({ enabled: state.enabled });
        } catch (err) {
            if (revision !== powerSwitchRevision) return;
            const confirmed = window.__voltSettings?.get?.()?.powerSourcePlan?.enabled;
            setMiniToggle(powerSourcePlanHomeToggle, typeof confirmed === 'boolean' ? confirmed : !enable);
            Host.fail(err);
        }
    });

    lowBatteryThresholdInput?.addEventListener('change', () => {
        const value = Math.max(5, Math.min(50, Math.round(Number(lowBatteryThresholdInput.value) || 20)));
        lowBatteryThresholdInput.value = String(value);
        if (!window.__voltSettings) return;
        powerSourcePlanRevision++;
        const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
        normalizePowerSourcePlan(settings).lowBatteryThresholdPercent = value;
        window.__voltSettings.save?.();
    });

    gamingModeHome?.addEventListener('click', () => {
        const enable = gamingModeHomeToggle?.dataset.on !== 'true';
        setGamingModeFromHome(enable);
    });

    // The single native switch already turns Space and Enter into one bubbling click.

    Host.on('activePlanChanged', (data) => {
        reflectPlan(data.plan ? data.plan : null);
    });

    Host.on('activePlanReasonChanged', renderActivePlanReason);

    Host.on('automationStateChanged', (data) => {
        renderOverrideStatus(data.override);
    });

    Host.on('manualOverrideChanged', (data) => {
        renderOverrideStatus(data.override);
    });

    let powerSourcePlanRevision = 0;
    let powerSwitchRevision = 0;
    let powerSourceReceipt = 0;
    let lastPowerSourcePlanEvent = null;
    let dashboardSettingsReady = false;

    function applyDashboardSettings() {
        if (dashboardSettingsReady) return;
        const settings = window.__voltSettings?.get?.();
        if (!settings) return;

        dashboardSettingsReady = true;
        renderOverrideStatus(settings.override);
        renderPowerSourcePlanState(normalizePowerSourcePlan(settings));
        if (powerSourcePlanRevision > 0 && lastPowerSourcePlanEvent)
            renderPowerSourcePlanState(lastPowerSourcePlanEvent);

        // The runtime switch is authoritative; query only after settings are ready.
        if (!Host.available) return;
        const revision = powerSourcePlanRevision;
        const receipt = powerSourceReceipt;
        Host.call('getPowerSourcePlanState').then(state => {
            if (receipt === powerSourceReceipt && typeof state?.powerSourceKnown === 'boolean') receivePlanSource(state);
            if (state && revision === powerSourcePlanRevision) renderPowerSourcePlanState(state);
        }).catch(() => {});
    }

    Host.on('powerSourcePlanChanged', state => {
        if (typeof state?.powerSourceKnown === 'boolean') receivePlanSource(state);
        if (typeof state?.enabled !== 'boolean') return;
        powerSwitchRevision++;
        powerSourcePlanRevision++;
        lastPowerSourcePlanEvent = state;
        renderPowerSourcePlanState(state);
    });
    document.addEventListener('gamingmodechanged', (event) => renderGamingModeState(event.detail));
    document.addEventListener('settingsloaded', applyDashboardSettings);

    const gamingMode = window.__voltGamingMode;
    if (gamingMode?.isActive) renderGamingModeState({ active: gamingMode.isActive() });
    applyDashboardSettings();

    document.addEventListener('langchanged', () => {
        renderOverrideStatus(activeOverride);
        renderActivePlanReason(activePlanReasonState);
    });

    function checkBatteryPresence() {
        const info = window.VoltSystemInfo;
        if (info && typeof info.hasBattery === 'boolean') {
            applyBatteryPresence(info.hasBattery);
        }
        if (!checkBatteryPresence._wired) {
            checkBatteryPresence._wired = true;
            document.addEventListener('systeminfoloaded', (e) => {
                if (e?.detail && typeof e.detail.hasBattery === 'boolean') {
                    applyBatteryPresence(e.detail.hasBattery);
                }
            });
            document.addEventListener('voltbatteryavailabilitychanged', (e) => {
                if (e?.detail && typeof e.detail.hasBattery === 'boolean') {
                    applyBatteryPresence(e.detail.hasBattery);
                }
            });
        }
    }

    function applyBatteryPresence(present) {
        if (hasBattery === present) return;
        hasBattery = present;
        const generation = ++batteryGeneration;
        if (present) {
            // Read health once for a confirmed battery, not on every visit or capability event.
            batteryReadings.health = batteryReadings.flow = batteryReadings.history = null;
            projectPowerSource();
            syncBatteryStatus();
            Host.call('getBatteryHealth').then(state => {
                if (generation === batteryGeneration) renderBatteryHealth(state);
            }).catch(() => {
                if (generation === batteryGeneration) renderBatteryHealth(null);
            });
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

    // Initial active plan.
    if (Host.available) {
        checkBatteryPresence();
        Host.call('getActivePlan').then(p => {
            if (p && p.planId) reflectPlan(p.planId);
        }).catch(() => {});
        Host.call('getActivePlanReason').then(renderActivePlanReason).catch(() => renderActivePlanReason(null));
        syncDashboardVisibility();
    }
})();

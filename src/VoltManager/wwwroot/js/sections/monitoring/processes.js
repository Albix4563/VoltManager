/**
 * Top processes monitoring panel with DOM row pooling and CSSOM meter transforms.
 */
(function () {
    const processesList = document.getElementById('processes-list');
    const processesStatus = document.getElementById('processes-status');
    const PROC_COUNT = 8;
    const procRows = [];
    let processTable = null, lastProcesses = null, failedProcessReadAt = null;
    let processMessage = 'dash_proc_loading', processesTimer = null, processesPolling = false, processRouteActive = false;

    const t = key => (window.I18n?.t ? I18n.t(key) : key);
    const setText = (el, val) => { if (el && el.textContent !== val) el.textContent = val; };
    const show = (node, visible) => { if (node && node.classList.contains('hidden') === visible) node.classList.toggle('hidden', !visible); };
    const clampPct = v => Math.max(0, Math.min(100, Number(v) || 0));
    const el = (tag, cls, text) => {
        const node = document.createElement(tag);
        if (cls) node.className = cls;
        if (text != null) node.textContent = text;
        return node;
    };

    function formatRam(mb) {
        const num = Number(mb) || 0;
        if (num >= 1024) {
            const gb = num / 1024;
            return gb >= 10 ? Math.round(gb) + ' GB' : gb.toFixed(1) + ' GB';
        }
        return Math.round(num) + ' MB';
    }

    function setProcessMeter(fill, pct) {
        const clamped = clampPct(pct);
        const transform = 'scaleX(' + (clamped / 100).toFixed(3) + ')';
        if (fill.style.transform !== transform) fill.style.transform = transform;
        const pctVar = clamped.toFixed(1) + '%';
        if (fill.style.getPropertyValue('--pct') !== pctVar) fill.style.setProperty('--pct', pctVar);
    }

    function buildMetricCell(kind) {
        const root = el('div', 'process-metric process-' + kind);
        const value = el('span', 'process-value');
        const meter = el('div', 'process-meter');
        const fill = el('div', 'process-meter-fill');
        meter.appendChild(fill);
        root.append(value, meter);
        return { root, value, fill };
    }

    function buildProcessRows() {
        if (processTable || !processesList) return;
        const table = el('div', 'process-table');
        const header = el('div', 'process-head');
        const hName = el('span', 'process-head-name', t('dash_proc_name'));
        hName.setAttribute('data-i18n', 'dash_proc_name');
        header.append(hName, el('span', 'process-head-metric', 'CPU'), el('span', 'process-head-metric', 'RAM'));
        table.appendChild(header);

        for (let i = 0; i < PROC_COUNT; i++) {
            const row = el('div', 'process-row hidden');
            const nameCell = el('div', 'process-name-cell');
            const rankEl = el('span', 'process-rank');
            const nameBlock = el('div', 'process-name-block');
            const nameEl = el('span', 'process-name');
            const metaEl = el('span', 'process-meta');
            nameBlock.append(nameEl, metaEl);
            nameCell.append(rankEl, nameBlock);

            const cpu = buildMetricCell('cpu');
            const ram = buildMetricCell('ram');
            row.append(nameCell, cpu.root, ram.root);
            table.appendChild(row);
            procRows.push({ row, rankEl, nameEl, metaEl, cpuEl: cpu.value, cpuFill: cpu.fill, ramEl: ram.value, ramFill: ram.fill });
        }

        processTable = table;
        processesList.appendChild(table);
    }

    function setProcessMessage(key) {
        if (processMessage === key) return;
        processMessage = key;
        if (!processesStatus) return;
        if (key) processesStatus.dataset.i18n = key;
        else processesStatus.removeAttribute('data-i18n');
        setText(processesStatus, key ? t(key) : '');
        show(processesStatus, !!key);
    }

    function sameProcess(p, prev) {
        return p.pid === prev.pid && p.name === prev.name && p.instances === prev.instances &&
            p.cpuPercent === prev.cpuPercent && p.ramMb === prev.ramMb;
    }

    function renderProcesses(procs) {
        if (!Array.isArray(procs)) {
            setProcessMessage(lastProcesses?.length ? 'dash_proc_stale' : 'dash_proc_error');
            return;
        }
        setProcessMessage(procs.length ? null : 'dash_proc_empty');
        if (lastProcesses?.length === procs.length && procs.every((p, i) => sameProcess(p, lastProcesses[i]))) return;
        lastProcesses = procs;
        if (procs.length === 0 && !processTable) return;
        buildProcessRows();
        show(processTable, procs.length > 0);

        let maxRam = 1;
        for (let i = 0; i < procs.length; i++) maxRam = Math.max(maxRam, Number(procs[i]?.ramMb) || 0);

        for (let i = 0; i < PROC_COUNT; i++) {
            const r = procRows[i];
            if (!r) break;
            if (i < procs.length) {
                const p = procs[i];
                const cpu = Number(p.cpuPercent) || 0;
                const ram = Number(p.ramMb) || 0;
                const instances = Number(p.instances) || 1;
                const load = cpu >= 20 ? 'high' : cpu >= 8 ? 'medium' : 'low';
                r.row.classList.remove('hidden');
                if (r.row.dataset.load !== load) r.row.dataset.load = load;
                setText(r.rankEl, '#' + (i + 1));
                setText(r.nameEl, p.name || t('dash_proc_name'));
                setText(r.metaEl, (instances > 1 ? instances + '× · ' : '') + 'PID ' + (p.pid ?? '--'));
                setText(r.cpuEl, cpu.toFixed(1) + '%');
                setText(r.ramEl, formatRam(ram));
                setProcessMeter(r.cpuFill, cpu);
                setProcessMeter(r.ramFill, (ram / maxRam) * 100);
            } else {
                r.row.classList.add('hidden');
            }
        }
    }

    function canPoll() {
        return !document.hidden && processesList && !processesList.closest('.hidden') &&
            window.VoltResourceProfile?.allowProcessPolling !== false;
    }

    async function pollProcesses() {
        if (!canPoll() || !Host.available || processesPolling) return;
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
        const tier = document.documentElement.dataset.hwTier || document.documentElement.dataset.perfTier;
        return Math.max(
            tier === 'lite' ? 10000 : tier === 'balanced' ? 6000 : 3000,
            Number(window.VoltResourceProfile?.processPollingIntervalMs) || 0
        );
    }

    function startProcessPolling() {
        if (!processRouteActive || processesTimer || !canPoll()) return;
        pollProcesses();
        processesTimer = setInterval(pollProcesses, processPollInterval());
    }

    function stopProcessPolling() { clearInterval(processesTimer); processesTimer = null; }
    function restartPolling() { stopProcessPolling(); startProcessPolling(); }

    document.addEventListener('visibilitychange', () => {
        if (document.hidden) stopProcessPolling();
        else if (processRouteActive) startProcessPolling();
    });
    document.addEventListener('resourceprofilechange', restartPolling);
    document.addEventListener('perftierchange', restartPolling);

    if (window.VoltViewLifecycle) {
        VoltViewLifecycle.register('dashboard-processes', {
            matches: route => route.view === 'home' || (route.view === 'monitoring' && route.subviews.monitoring === 'processes'),
            init() {},
            activate() { processRouteActive = true; startProcessPolling(); },
            deactivate() { processRouteActive = false; stopProcessPolling(); },
            dispose() { processRouteActive = false; stopProcessPolling(); },
        });
    }
})();

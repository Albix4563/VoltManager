/**
 * Hardware metrics renderer with active-section DOM gating.
 * Preserves window.VoltDashboardMetrics contract for overview/status projection.
 */
(function () {
    const CIRC = 251.2; // 2 * PI * r(40)
    const HARDWARE_FIELDS = [
        'cpu', 'gpuAvailable', 'ramPct', 'disk',
        'cpuClock', 'ramClock', 'ramUsedGb', 'ramTotalGb',
    ];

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
    const viewHome = document.getElementById('view-home');

    const initialGpuName = gpuName?.textContent || '';
    const drawnHardware = {};

    function setText(el, value) {
        if (el && el.textContent !== value) el.textContent = value;
    }

    function setRing(circle, label, pct) {
        if (window.VoltFx) {
            window.VoltFx.animateRing(circle, label, pct);
            return;
        }
        if (circle) {
            circle.style.strokeDashoffset = (CIRC * (1 - pct / 100)).toFixed(1);
        }
        if (label) setText(label, Math.round(pct) + '%');
    }

    function setClockText(element, value) {
        if (!element) return;
        const hide = value == null;
        if (element.classList.contains('hidden') !== hide) {
            element.classList.toggle('hidden', hide);
        }
        if (!hide) setText(element, Math.round(value) + ' MHz');
    }

    function renderUsage(label, bar, pct) {
        if (window.VoltFx) {
            window.VoltFx.animateNumber(label, pct, { suffix: '%' });
            window.VoltFx.animateBar(bar, pct);
            return;
        }
        setText(label, Math.round(pct) + '%');
        if (bar) bar.style.width = pct + '%';
    }

    function currentRoute() {
        return window.VoltUiReorg?.state || null;
    }

    function isHardwareRouteVisible() {
        const state = window.VoltUiReorg?.ready ? currentRoute() : null;
        if (state) {
            return state.view === 'monitoring' && state.subviews?.monitoring === 'hardware';
        }
        return !viewHome || !viewHome.classList.contains('hidden');
    }

    function isOverviewRouteVisible() {
        const state = currentRoute();
        return !!state && state.view === 'overview';
    }

    function isUiVisible() {
        return !document.hidden && window.VoltResourceProfile?.uiVisible !== false;
    }

    const metrics = window.VoltDashboardMetrics = {
        latest: null,
        schedule: null,
        needsHardware,
        renderHardware,
    };

    function needsHardware() {
        const m = metrics.latest;
        return !!(m && (
            HARDWARE_FIELDS.some(key => drawnHardware[key] !== m[key]) ||
            (m.gpuAvailable && drawnHardware.gpu !== m.gpu)
        ));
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
                setText(gpuName, window.I18n?.t ? I18n.t('dash_gpu_unavailable') : 'N/D');
            }
        }

        if (changed('ramPct')) renderUsage(ramPct, ramBar, m.ramPct);
        if (changed('disk')) renderUsage(diskPct, diskBar, m.disk);
        if (changed('ramUsedGb') || changed('ramTotalGb')) {
            setText(ramDetail, m.ramUsedGb.toFixed(1) + ' GB / ' + m.ramTotalGb.toFixed(1) + ' GB In Use');
        }

        for (const key of HARDWARE_FIELDS) drawnHardware[key] = m[key];
        drawnHardware.gpu = m.gpu;
    }

    function flushIfHardwareVisible(force = false) {
        if (!isUiVisible() || !isHardwareRouteVisible() || !metrics.latest) return;
        if (force || needsHardware()) renderHardware(force);
    }

    function onMetrics(sample) {
        if (!sample) return;
        metrics.latest = sample;
        if (metrics.schedule) {
            // Defer to overview/status rAF scheduler when mounted, while caching latest.
            if (isHardwareRouteVisible() || isOverviewRouteVisible() || !currentRoute()) {
                metrics.schedule();
            }
            return;
        }
        if (!isUiVisible()) return;
        if (isHardwareRouteVisible() && needsHardware()) {
            renderHardware();
        }
    }

    if (window.Host && typeof Host.on === 'function') {
        Host.on('metrics', onMetrics);
    }

    document.addEventListener('voltuiviewchanged', () => flushIfHardwareVisible(false));
    document.addEventListener('voltuisubviewchanged', () => flushIfHardwareVisible(false));
    document.addEventListener('perfmodechange', () => flushIfHardwareVisible(true));
    document.addEventListener('systeminfoloaded', () => {
        if (metrics.latest?.gpuAvailable && gpuName && isHardwareRouteVisible() && isUiVisible()) {
            setText(gpuName, window.VoltSystemInfo?.gpuName || initialGpuName);
        }
    });
    document.addEventListener('langchanged', () => {
        if (metrics.latest && !metrics.latest.gpuAvailable && gpuName && isHardwareRouteVisible() && isUiVisible()) {
            setText(gpuName, window.I18n?.t ? I18n.t('dash_gpu_unavailable') : 'N/D');
        }
    });
})();

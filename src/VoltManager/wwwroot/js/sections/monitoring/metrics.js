/**
 * Hardware metrics renderer with active-section DOM gating.
 * Exports dashboardMetrics for overview/status projection.
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId, setText } from '../../core/dom.js';
import { animateNumber, animateRing, animateBar } from '../../core/effects.js';
import { ui } from '../../core/ui.js';
import { getResourceProfile } from '../../core/state.js';

const HARDWARE_FIELDS = [
    'cpu', 'gpuAvailable', 'ramPct', 'disk',
    'cpuClock', 'ramClock', 'ramUsedGb', 'ramTotalGb',
];

let cpuRing = null;
let cpuPct = null;
let gpuRing = null;
let gpuPct = null;
let gpuName = null;
let ramPct = null;
let ramBar = null;
let ramDetail = null;
let diskPct = null;
let diskBar = null;
let cpuClock = null;
let ramClock = null;
let viewHome = null;
let initialGpuName = '';
let drawnHardware = {};

function setClockText(element, value) {
    if (!element) return;
    const hide = value == null;
    if (element.classList.contains('hidden') !== hide) {
        element.classList.toggle('hidden', hide);
    }
    if (!hide) setText(element, Math.round(value) + ' MHz');
}

function renderUsage(label, bar, pct) {
    animateNumber(label, pct, { suffix: '%' });
    animateBar(bar, pct);
}

function currentRoute() {
    return ui.state || null;
}

function isHardwareRouteVisible() {
    const state = ui.ready ? currentRoute() : null;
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
    return !document.hidden && getResourceProfile()?.uiVisible !== false;
}

export const dashboardMetrics = {
    latest: null,
    schedule: null,
    needsHardware,
    renderHardware,
};

function needsHardware() {
    const m = dashboardMetrics.latest;
    return !!(m && (
        HARDWARE_FIELDS.some(key => drawnHardware[key] !== m[key]) ||
        (m.gpuAvailable && drawnHardware.gpu !== m.gpu)
    ));
}

function renderHardware(force = false) {
    const m = dashboardMetrics.latest;
    if (!m) return;
    const changed = key => force || m[key] !== drawnHardware[key];

    if (changed('cpuClock')) setClockText(cpuClock, m.cpuClock);
    if (changed('ramClock')) setClockText(ramClock, m.ramClock);
    if (changed('cpu')) animateRing(cpuRing, cpuPct, m.cpu);

    if (changed('gpuAvailable') || (m.gpuAvailable && changed('gpu'))) {
        if (m.gpuAvailable) {
            animateRing(gpuRing, gpuPct, m.gpu);
            setText(gpuName, window.VoltSystemInfo?.gpuName || initialGpuName);
        } else {
            animateRing(gpuRing, null, 0);
            setText(gpuPct, 'N/D');
            setText(gpuName, I18n.t('dash_gpu_unavailable'));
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
    if (!isUiVisible() || !isHardwareRouteVisible() || !dashboardMetrics.latest) return;
    if (force || needsHardware()) renderHardware(force);
}

function onMetrics(sample) {
    if (!sample) return;
    dashboardMetrics.latest = sample;
    if (dashboardMetrics.schedule) {
        // Defer to overview/status rAF scheduler when mounted, while caching latest.
        if (isHardwareRouteVisible() || isOverviewRouteVisible() || !currentRoute()) {
            dashboardMetrics.schedule();
        }
        return;
    }
    if (!isUiVisible()) return;
    if (isHardwareRouteVisible() && needsHardware()) {
        renderHardware();
    }
}

export function initMetrics() {
    cpuRing = byId('cpu-ring');
    cpuPct = byId('cpu-pct');
    gpuRing = byId('gpu-ring');
    gpuPct = byId('gpu-pct');
    gpuName = byId('gpu-name');
    ramPct = byId('ram-pct');
    ramBar = byId('ram-bar');
    ramDetail = byId('ram-detail');
    diskPct = byId('disk-pct');
    diskBar = byId('disk-bar');
    cpuClock = byId('cpu-clock');
    ramClock = byId('ram-clock');
    viewHome = byId('view-home');
    initialGpuName = gpuName?.textContent || '';
    drawnHardware = {};
    dashboardMetrics.latest = null;
    dashboardMetrics.schedule = null;

    Host.on('metrics', onMetrics);

    document.addEventListener('voltuiviewchanged', () => flushIfHardwareVisible(false));
    document.addEventListener('voltuisubviewchanged', () => flushIfHardwareVisible(false));
    document.addEventListener('perfmodechange', () => flushIfHardwareVisible(true));
    document.addEventListener('systeminfoloaded', () => {
        if (dashboardMetrics.latest?.gpuAvailable && gpuName && isHardwareRouteVisible() && isUiVisible()) {
            setText(gpuName, window.VoltSystemInfo?.gpuName || initialGpuName);
        }
    });
    document.addEventListener('langchanged', () => {
        if (dashboardMetrics.latest && !dashboardMetrics.latest.gpuAvailable && gpuName && isHardwareRouteVisible() && isUiVisible()) {
            setText(gpuName, I18n.t('dash_gpu_unavailable'));
        }
    });
}

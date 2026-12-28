/**
 * Host route checkpointing and WPF window-reveal synchronization.
 */
import { prepareReveal as prepareSettingsReveal } from '../sections/settings/appearance-settings.js';
import { isWelcomeOpen } from './overlays/welcome.js';
import { isExtraPlansChecked } from './overlays/setup-extra-plans.js';

export function encodedDetail(tab, key, detailRoutes) {
    // Settings updates/maintenance always encode their detail key; other indexes
    // retain their two-part route as canonical default.
    return key && (tab === 'updates' || tab === 'maintenance' || key !== detailRoutes[tab]?.[1]) ? key : null;
}

export function canonicalParts(id, routes, detailRoutes) {
    if (typeof id !== 'string' || id.length > 64) return null;
    if (id === 'automations/gaming/idle') return ['automations', 'gaming'];
    const parts = id.split('/');
    const [view, tab, detail] = parts;
    if (!Object.prototype.hasOwnProperty.call(routes, view)) return null;
    if (view === 'overview') return parts.length === 1 ? parts : null;
    if (!routes[view].includes(tab)) return null;
    const keys = detailRoutes[tab];
    if (keys?.[0] === view) {
        if (parts.length === 2) return tab === 'maintenance' || tab === 'updates' ? null : parts;
        return parts.length === 3 && keys.includes(detail, 1) && encodedDetail(tab, detail, detailRoutes) ? parts : null;
    }
    return parts.length === 2 ? parts : null;
}

export function createRevealCoordinator({
    win,
    doc,
    state,
    detailRoutes,
    routes,
    applyDetailDom,
    applySubviewDom,
    activateView,
}) {
    const $ = (id) => doc.getElementById(id);

    let shellMounted = false;
    let didReportMount = false;
    let checkpointQueued = false;
    let lastCheckpoint = null;
    let waitingForBattery = null;
    let chosenRoute = null;
    let revealRequest = null;
    let newestToken = '';
    let revealQueued = false;
    let observedPanel = null;
    let panelObserver = null;

    function selectedDetail(view, tab) {
        return detailRoutes[tab]?.[0] === view ? state.details[tab] : null;
    }

    function activeCheckpoint() {
        const view = state.view;
        const tab = state.subviews[view];
        return [view, tab, encodedDetail(tab, selectedDetail(view, tab), detailRoutes)].filter(Boolean).join('/');
    }

    function observePanel(panel) {
        if (panel === observedPanel) return;
        panelObserver?.disconnect();
        observedPanel = panel;
        if (!panel) return;
        const ObserverCtor = win.MutationObserver || (typeof MutationObserver !== 'undefined' ? MutationObserver : null);
        if (!ObserverCtor) return;
        panelObserver ??= new ObserverCtor(checkReveal);
        panelObserver.observe(panel, {
            subtree: true,
            childList: true,
            attributes: true,
            attributeFilter: ['class', 'hidden', 'disabled', 'aria-disabled', 'data-lookup'],
        });
    }

    function selectedControlsReady(id) {
        const enabled = (key) => $(key)?.disabled === false;
        switch (id) {
        case 'automations/scheduled':
            return enabled('btn-schedule-action') || enabled('btn-edit-schedule') || enabled('btn-check-schedule');
        case 'power-plans/source':
            return $('power-timeout-loading')?.hidden === true;
        case 'power-plans/advanced':
        case 'power-plans/advanced/devices':
            return $('adv-loading')?.hidden === true;
        case 'power-plans/advanced/cleanup':
            return enabled('btn-clean-extra-plans');
        case 'power-plans/keep-awake':
            return ['ready', 'unavailable'].includes($('keep-awake-status')?.dataset.lookup);
        case 'widgets/widget':
            return prepareSettingsReveal() === true;
        default:
            return true;
        }
    }

    function usableSurface(request) {
        if (!didReportMount) return null;
        const open = (id) => $(id)?.classList.contains('hidden') === false;
        if (win.__voltSettings && isWelcomeOpen()) return 'welcome';
        if (!win.VoltSetup?.checked) return null;
        if (open('setup-overlay')) return $('setup-overlay').getAttribute('aria-busy') !== 'true' ? 'setup' : null;
        if (!win.__voltSettings || !isExtraPlansChecked()) return null;
        if (open('extra-plans-overlay')) return 'extra-plans';

        const current = activeCheckpoint();
        if (waitingForBattery || current !== lastCheckpoint) return null;
        if (current !== request.route && !(state.hasBattery === false &&
            ((request.route === 'monitoring/battery' && current === 'monitoring/hardware') ||
             (request.route === 'power-plans/source/battery' && current === 'power-plans/source')))) {
            observePanel(null);
            return null;
        }
        if (selectedControlsReady(current)) return current;
        observePanel($('vm-panel-' + state.view + '-' + state.subviews[state.view]));
        return null;
    }

    function hasNewChoice(request) {
        return chosenRoute && chosenRoute !== request.route;
    }

    function checkReveal() {
        if (!revealRequest || revealQueued || (revealRequest.ready && !hasNewChoice(revealRequest))) return;
        revealQueued = true;
        queueMicrotask(() => {
            revealQueued = false;
            const request = revealRequest;
            if (!request) return;
            let signal;
            if (hasNewChoice(request) && chosenRoute === lastCheckpoint && chosenRoute === activeCheckpoint()) {
                signal = 'select:' + request.token + ':' + chosenRoute;
                revealRequest = null;
            } else {
                if (request.ready) return;
                const surface = usableSurface(request);
                if (!surface) return;
                signal = 'ready:' + request.token + ':' + surface;
                request.ready = true;
            }
            observePanel(null);
            try { win.chrome?.webview?.postMessage?.('volt:dashboard-route:' + signal); }
            catch (_) { /* Host retired this document. */ }
        });
    }

    function queueCheckpoint(force = false, explicit = false) {
        if (explicit && shellMounted) chosenRoute = activeCheckpoint();
        if (force) lastCheckpoint = null;
        if (!shellMounted || checkpointQueued || !win.chrome?.webview?.postMessage) return;
        checkpointQueued = true;
        queueMicrotask(() => {
            checkpointQueued = false;
            const id = activeCheckpoint();
            checkReveal();
            if (id === lastCheckpoint) return;
            try {
                win.chrome.webview.postMessage('volt:dashboard-route:' + (didReportMount ? '' : 'mounted:') + id);
                didReportMount = true;
                lastCheckpoint = id;
            } catch (_) { /* A retired document has no host. */ }
        });
    }

    function openScheduler() {
        chosenRoute = null;
        if (revealRequest?.route !== 'automations/scheduled') {
            revealRequest = null;
            observePanel(null);
        }
        activateView('system', true, undefined, false);
        queueCheckpoint(true);
    }

    function prepareReveal(event) {
        const request = event.detail;
        const loc = win.location || (typeof location !== 'undefined' ? location : null);
        if (loc?.origin !== 'https://app.local' || loc?.pathname !== '/index.html' ||
            typeof request?.token !== 'string' || !/^[1-9]\d{0,18}$/.test(request.token) ||
            !canonicalParts(request.route, routes, detailRoutes)) return;
        const { token, route } = request;
        if (token.length < newestToken.length || (token.length === newestToken.length && token <= newestToken)) return;
        newestToken = token;
        if (request.openScheduler === true && route === 'automations/scheduled') openScheduler();
        revealRequest = { token, route };
        observePanel(null);
        checkReveal();
    }

    function takeBootRoute() {
        const loc = win.location || (typeof location !== 'undefined' ? location : null);
        if (!loc?.search?.includes('resume=') || loc.origin !== 'https://app.local' ||
            loc.pathname !== '/index.html') return null;
        const url = new URL(loc.href);
        const hints = url.searchParams.getAll('resume');
        url.searchParams.delete('resume');
        try { win.history?.replaceState?.(null, '', url.pathname + url.search + url.hash); } catch (_) {}
        if (url.hash || hints.length !== 1 || hints[0].length > 64) return null;
        return canonicalParts(hints[0], routes, detailRoutes);
    }

    function mountInitialRoute(initialViewName) {
        const resume = takeBootRoute();
        if (!resume) {
            activateView(initialViewName, false);
            return;
        }
        let [view, tab, detail] = resume;
        const batteryOwner = view === 'monitoring' && tab === 'battery' ? 'monitoring'
            : view === 'power-plans' && tab === 'source' && detail === 'battery' ? 'source' : null;
        if (batteryOwner && state.hasBattery !== true) {
            if (batteryOwner === 'monitoring') tab = 'hardware';
            else detail = 'screen';
        }
        if (detail) applyDetailDom(tab, detail);
        if (tab) applySubviewDom(view, tab);
        activateView(view, true);
        waitingForBattery = state.hasBattery === null ? batteryOwner : null;
    }

    return {
        selectedDetail,
        activeCheckpoint,
        queueCheckpoint,
        checkReveal,
        prepareReveal,
        openScheduler,
        mountInitialRoute,
        markShellMounted(mounted) { shellMounted = !!mounted; },
        getWaitingForBattery() { return waitingForBattery; },
        clearWaitingForBattery() { waitingForBattery = null; },
    };
}

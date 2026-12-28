import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import { createDocumentHarness, event, FakeNode } from './dom-harness.mjs';
import { installBridge, Host } from '../../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../../src/VoltManager/wwwroot/js/i18n/index.js';
import { ui } from '../../src/VoltManager/wwwroot/js/core/ui.js';
import { setResourceProfile } from '../../src/VoltManager/wwwroot/js/core/state.js';
import { initEffects } from '../../src/VoltManager/wwwroot/js/core/effects.js';
import { installLifecycle } from '../../src/VoltManager/wwwroot/js/core/lifecycle.js';
import { initBattery } from '../../src/VoltManager/wwwroot/js/sections/monitoring/battery.js';
import { initMetrics, dashboardMetrics } from '../../src/VoltManager/wwwroot/js/sections/monitoring/metrics.js';
import { initProcesses } from '../../src/VoltManager/wwwroot/js/sections/monitoring/processes.js';
import { initOverviewStatus } from '../../src/VoltManager/wwwroot/js/sections/overview/status.js';

const script = name => readFileSync(new URL('../../src/VoltManager/wwwroot/js/' + name, import.meta.url), 'utf8');
const sample = { cpu: 20.1, gpu: 10, gpuAvailable: true, ramPct: 47.8, disk: 8,
    cpuClock: 3200, ramClock: 1600, ramUsedGb: 7.6, ramTotalGb: 16 };

function defineGlobal(name, value) {
    Object.defineProperty(globalThis, name, { value, writable: true, configurable: true });
}

export function metricHarness({ mount = true, bridge = false } = {}) {
    const document = createDocumentHarness();
    const ids = new Map(), frames = new Map(), intervals = new Map(), requests = new Map();
    const stats = { frames: 0, statusQueries: 0, routeQueries: 0 };
    const id = name => {
        if (!ids.has(name)) ids.set(name, new FakeNode({ id: name }));
        return ids.get(name);
    };
    document.getElementById = id;
    for (const kind of ['cpu', 'gpu', 'ram', 'disk']) id(kind + '-pct').textContent = '--%';
    for (const kind of ['cpu', 'gpu']) id(kind + '-ring').closest = selector => selector === '.glass-card' ? id(kind + '-card') : null;
    id('manual-override-chip').classList.add('hidden');
    const plans = ['powerSaver', 'balanced', 'performance'].map((plan, i) => {
        const node = new FakeNode({ dataset: { plan } });
        node.textContent = ['Power Saver', 'Balanced', 'Performance'][i];
        return node;
    });
    plans[1].classList.add('text-secondary-container');
    const actions = ['gaming', 'keep-awake', 'saver', 'balanced', 'performance'].map(vmAction => new FakeNode({ dataset: { vmAction } }));
    const state = { view: 'overview', subviews: { monitoring: 'hardware', automations: 'rules' } };
    document.querySelectorAll = selector => {
        if (selector === '#plan-control button') return plans;
        if (selector === '#plan-control [data-plan]') { stats.statusQueries++; return plans; }
        if (selector.includes('[data-vm-action]')) { stats.statusQueries++; return actions; }
        return [];
    };
    document.querySelector = selector => {
        if (selector === '.vm-reorg-view:not(.hidden)') { stats.routeQueries++; return id('view-' + state.view); }
        return null;
    };
    id('view-monitoring').querySelector = () => state.subviews.monitoring === 'hardware' ? id('hardware') : null;

    let next = 0, lang = 'EN';
    let messageHandler = null;
    const webview = bridge ? {
        addEventListener(name, handler) {
            if (name === 'message') messageHandler = handler;
        },
        postMessage(message) {
            if (message?.method) {
                requests.set(message.method, result => {
                    messageHandler?.({ data: { id: message.id, ok: true, result } });
                });
            }
        },
    } : null;

    class TestCustomEvent {
        constructor(type, options = {}) {
            this.type = type;
            this.detail = options?.detail;
            this.bubbles = !!options?.bubbles;
            this.cancelable = !!options?.cancelable;
        }
    }

    ui.ready = true;
    ui.state = state;
    ui.t = (key, vars) => lang + ':' + key + (vars ? ':' + vars.count : '');
    setResourceProfile(null);

    const requestAnimationFrameFn = fn => { stats.frames++; frames.set(++next, fn); return next; };
    const cancelAnimationFrameFn = key => { frames.delete(key); };
    const setIntervalFn = (fn, ms) => { intervals.set(++next, { fn, ms }); return next; };
    const clearIntervalFn = key => { intervals.delete(key); };
    const timers = new Map();
    const setTimeoutFn = (fn, ms) => { const key = ++next; timers.set(key, { fn, ms }); return key; };
    const clearTimeoutFn = key => { timers.delete(key); };

    const context = vm.createContext({
        document, console, addEventListener() {}, removeEventListener() {}, dispatchEvent() {},
        getComputedStyle: () => ({ getPropertyValue: () => '#3b82f6' }),
        chrome: webview ? { webview } : undefined,
        CustomEvent: TestCustomEvent,
        Event: TestCustomEvent,
        VoltUiReorg: ui,
        VoltDashboardMetrics: dashboardMetrics,
        MutationObserver: class { observe() {} disconnect() {} },
        requestAnimationFrame: requestAnimationFrameFn,
        cancelAnimationFrame: cancelAnimationFrameFn,
        setInterval: setIntervalFn,
        clearInterval: clearIntervalFn,
        setTimeout: setTimeoutFn,
        clearTimeout: clearTimeoutFn,
        localStorage: { getItem: () => null, setItem() {} },
    });
    context.window = context;

    defineGlobal('window', context);
    defineGlobal('document', document);
    defineGlobal('CustomEvent', TestCustomEvent);
    defineGlobal('MutationObserver', context.MutationObserver);
    defineGlobal('requestAnimationFrame', requestAnimationFrameFn);
    defineGlobal('cancelAnimationFrame', cancelAnimationFrameFn);
    defineGlobal('setInterval', setIntervalFn);
    defineGlobal('clearInterval', clearIntervalFn);
    defineGlobal('setTimeout', setTimeoutFn);
    defineGlobal('clearTimeout', clearTimeoutFn);

    installBridge();
    const realOn = Host.on.bind(Host);
    const realCall = Host.call.bind(Host);
    const localSubs = new Map();
    if (!bridge) {
        Host.on = (name, fn) => {
            if (!localSubs.has(name)) localSubs.set(name, []);
            localSubs.get(name).push(fn);
            return realOn(name, fn);
        };
        Host.call = name => new Promise(resolve => requests.set(name, resolve));
    }

    const i18n = createI18n({
        surface: 'dashboard',
        load: async () => ({}),
        view: context,
        doc: document,
        storage: context.localStorage,
        Event: TestCustomEvent,
        warn() {},
    });
    i18n.t = key => lang + ':' + key;
    i18n.ready.catch(() => {});

    installLifecycle(context);
    initEffects();
    initBattery();
    initMetrics();
    initProcesses();

    const dispatch = (name, detail) => document.dispatchEvent(event(name, { detail }));
    const host = (name, value) => {
        if (bridge && messageHandler) {
            messageHandler({ data: { event: name, data: value } });
        } else {
            (localSubs.get(name) || []).forEach(fn => fn(value));
        }
    };
    const metrics = (overrides = {}) => host('metrics', { ...sample, ...overrides });
    const flush = () => {
        for (const [key, fn] of [...frames]) { frames.delete(key); fn(0); }
    };
    function route(view, sub = 'hardware') {
        state.view = view; state.subviews.monitoring = sub;
        dispatch('voltuiviewchanged', { view }); dispatch('voltuisubviewchanged', { group: 'monitoring', view: sub });
    }
    function mountStatus() {
        initOverviewStatus({
            win: context,
            doc: document,
            api: ui,
            Host,
            raf: requestAnimationFrameFn,
            cancelRaf: cancelAnimationFrameFn,
            timers: { setInterval: setIntervalFn, clearInterval: clearIntervalFn },
        });
        flush();
    }

    // active-plan.js is not converted yet (owned by POWER).
    vm.runInContext(script('sections/power-plans/active-plan.js'), context, { filename: 'sections/power-plans/active-plan.js' });
    if (mount) mountStatus();
    return {
        id, plans, actions, stats, frames, intervals, requests, metrics, flush, host, dispatch, context, route, mountStatus,
        language(value) { lang = value; dispatch('langchanged'); dispatch('voltuistranslated'); },
        docHidden(value) { document.hidden = value; dispatch('visibilitychange'); },
        profile(visible, active) {
            const nextProfile = { uiVisible: visible, uiActive: active };
            setResourceProfile(nextProfile);
            context.VoltResourceProfile = nextProfile;
            dispatch('resourceprofilechange', nextProfile);
        },
    };
}

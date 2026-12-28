import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import { createDocumentHarness, event, FakeNode } from './dom-harness.mjs';
import { initOverviewStatus } from '../../src/VoltManager/wwwroot/js/sections/overview/status.js';
import { initEffects } from '../../src/VoltManager/wwwroot/js/core/effects.js';

const script = name => readFileSync(new URL('../../src/VoltManager/wwwroot/js/' + name, import.meta.url), 'utf8');
const sample = { cpu: 20.1, gpu: 10, gpuAvailable: true, ramPct: 47.8, disk: 8,
    cpuClock: 3200, ramClock: 1600, ramUsedGb: 7.6, ramTotalGb: 16 };

export function metricHarness({ mount = true, bridge = false } = {}) {
    const document = createDocumentHarness();
    const ids = new Map(), frames = new Map(), intervals = new Map(), subscriptions = new Map(), requests = new Map();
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
    const context = vm.createContext({
        document, console, addEventListener() {},
        getComputedStyle: () => ({ getPropertyValue: () => '#3b82f6' }),
        Host: {
            available: false,
            on(name, fn) { if (!subscriptions.has(name)) subscriptions.set(name, []); subscriptions.get(name).push(fn); },
            call(name) { return new Promise(resolve => requests.set(name, resolve)); },
        },
        I18n: { t: key => lang + ':' + key },
        VoltUiReorg: { ready: true, state, t: (key, vars) => lang + ':' + key + (vars ? ':' + vars.count : '') },
        MutationObserver: class { observe() {} },
        requestAnimationFrame(fn) { stats.frames++; frames.set(++next, fn); return next; },
        cancelAnimationFrame(key) { frames.delete(key); },
        setInterval(fn, ms) { intervals.set(++next, { fn, ms }); return next; },
        clearInterval(key) { intervals.delete(key); },
    });
    context.window = context;
    const run = name => vm.runInContext(script(name), context, { filename: name });
    const dispatch = (name, detail) => document.dispatchEvent(event(name, { detail }));
    const host = (name, value) => (subscriptions.get(name) || []).forEach(fn => fn(value));
    const metrics = (overrides = {}) => host('metrics', { ...sample, ...overrides });
    const flush = () => {
        for (const [key, fn] of [...frames]) { frames.delete(key); fn(0); }
    };
    function route(view, sub = 'hardware') {
        state.view = view; state.subviews.monitoring = sub;
        dispatch('voltuiviewchanged', { view }); dispatch('voltuisubviewchanged', { group: 'monitoring', view: sub });
    }
    function mountStatus() {
        context.Host.available = bridge;
        initOverviewStatus({
            win: context,
            doc: document,
            api: context.VoltUiReorg,
            Host: context.Host,
            raf: context.requestAnimationFrame,
            cancelRaf: context.cancelAnimationFrame,
            timers: { setInterval: context.setInterval, clearInterval: context.clearInterval },
        });
        flush();
    }
    run('sections/monitoring/battery-history-request.js');
    const prevWindow = globalThis.window;
    globalThis.window = context;
    try { initEffects(); } finally {
        if (prevWindow === undefined) delete globalThis.window;
        else globalThis.window = prevWindow;
    }
    run('sections/monitoring/battery-chart.js');
    run('sections/monitoring/battery.js');
    run('sections/monitoring/metrics.js');
    run('sections/monitoring/processes.js');
    run('sections/power-plans/active-plan.js');
    if (mount) mountStatus();
    return { id, plans, actions, stats, frames, intervals, requests, metrics, flush, host, dispatch, context, route, mountStatus,
        language(value) { lang = value; dispatch('langchanged'); dispatch('voltuistranslated'); },
        docHidden(value) { document.hidden = value; dispatch('visibilitychange'); },
        profile(visible, active) { context.VoltResourceProfile = { uiVisible: visible, uiActive: active }; dispatch('resourceprofilechange', context.VoltResourceProfile); },
    };
}

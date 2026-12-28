import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { initOverviewStatus } from '../src/VoltManager/wwwroot/js/sections/overview/status.js';
import { installBrowser } from './helpers/browser-env.mjs';

test('status projection consumes the dashboard sample without observing metric text nodes', (t) => {
    const env = installBrowser({ timers: false });
    t.after(env.restore);
    const observed = [];
    const listeners = new Map();
    const dashboard = { latest: null };
    let pendingFrame;
    const observers = [];
    let frames = 0;
    const ids = new Map();
    for (const id of ['plan-control', 'manual-override-chip', 'monitoring-label', 'cpu-pct', 'gpu-pct', 'ram-pct', 'disk-pct', 'power-flow-percent', 'power-flow-status', 'schedule-active', 'master-toggle']) {
        ids.set(id, { id, classList: { contains: () => false }, textContent: '--', getAttribute: () => null });
    }
    const api = { ready: true, t: value => value, activateView() {}, activateSubview() {} };
    const win = {
        VoltUiReorg: api,
        MutationObserver: class {
            constructor(callback) { this.callback = callback; this.nodes = []; observers.push(this); }
            observe(node, options) { this.nodes.push(node); observed.push({ node, options }); }
            fire(records) { this.callback(records); }
            disconnect() {}
        },
    };
    const document = {
        hidden: false,
        body: { id: 'body' },
        getElementById: id => ids.get(id) || null,
        querySelectorAll: () => [],
        querySelector: () => null,
        addEventListener: (name, handler) => listeners.set(name, handler),
    };
    initOverviewStatus({
        win,
        doc: document,
        api,
        Host: null,
        dashboard,
        raf: callback => { pendingFrame = callback; return ++frames; },
        cancelRaf: () => {},
        timers: { setInterval: () => 1, clearInterval() {} },
    });
    pendingFrame();
    assert.equal(observed.filter(({ node }) => /^(cpu|gpu|ram|disk)-pct$/.test(node.id)).length, 0);
    assert.equal(observers.length, 1, 'status retains a non-metric observer');
    assert.equal(observed.some(({ node }) => node.id === 'body'), false);
    const before = frames;
    ids.get('cpu-pct').textContent = '20%';
    for (const observer of observers) {
        if (observer.nodes.some(node => node === ids.get('cpu-pct'))) observer.fire([{ target: ids.get('cpu-pct') }]);
    }
    assert.equal(frames, before, 'metric DOM mutation must not enqueue rendering');
    dashboard.latest = { cpu: 20 };
    dashboard.schedule();
    assert.equal(frames, before + 1);
    assert.equal(typeof listeners.get('visibilitychange'), 'function');
});

test('the update version dot stays static without suppressing actual loading indicators', () => {
    const css = readFileSync(new URL('../src/VoltManager/wwwroot/css/theme.css', import.meta.url), 'utf8');
    assert.match(css, /(?:^|\n)\.theme-pulse-dot\s*\{[^}]*animation:\s*none/);
    assert.doesNotMatch(css, /\.(?:animate-spin|spinning)\s*\{[^}]*animation:\s*none/);
});

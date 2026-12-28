import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import { createDocumentHarness, FakeNode } from './helpers/dom-harness.mjs';
import { createLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';

const read = file => readFileSync(new URL('../src/VoltManager/wwwroot/js/' + file, import.meta.url), 'utf8');
const scripts = ['core/bridge.js', 'core/perf-guard.js', 'sections/system-tools/memory.js'].map(read);
const modern = { view: 'system-tools', subviews: { 'system-tools': 'memory' } };
const legacy = { view: 'power', subviews: { power: 'ram' } };
const other = { view: 'system-tools', subviews: { 'system-tools': 'storage' } };
const oldSample = { inUseGb: 8, standbyGb: 4, freeGb: 20, totalGb: 32, inUsePct: 25, standbyPct: 12.5 };
const newSample = { inUseGb: 12.25, standbyGb: 5.5, freeGb: 14.25, totalGb: 32, inUsePct: 38.3, standbyPct: 17.2 };

// Exercise the real router, host bridge/profile publication and panel renderer.
// Only the WebView/native endpoint, clock and document are supplied by this fixture.
function fixture(route = modern) {
  const document = createDocumentHarness();
  const mount = document.registerId(new FakeNode({ id: route === legacy ? 'ram-status-mount' : 'vm-system-memory' }));
  Object.defineProperty(mount, 'innerHTML', { set(html) {
    for (const [, id, value] of html.matchAll(/\bid="([^"]+)"[^>]*>([^<]*)/g)) {
      const node = document.registerId(new FakeNode({ id }));
      node.textContent = value.trim();
    }
    mount.appendChild(document.getElementById('ram-panel'));
  } });
  const calls = [], intervals = new Map(), timeouts = new Map(), errors = [];
  let receive, nextId = 1;
  function schedule(map, callback, delay) {
    const id = nextId++;
    map.set(id, { callback, delay });
    return id;
  }
  const context = vm.createContext({
    document,
    chrome: { webview: {
      addEventListener(name, callback) { if (name === 'message') receive = data => callback({ data }); },
      postMessage(message) { calls.push(message); },
    } },
    addEventListener() {},
    CustomEvent: class { constructor(type, options) { this.type = type; this.detail = options?.detail; } },
    setInterval: (cb, ms) => schedule(intervals, cb, ms), clearInterval: id => intervals.delete(id),
    setTimeout: (cb, ms) => schedule(timeouts, cb, ms), clearTimeout: id => timeouts.delete(id),
    console: { assert: assert.ok, error: (...args) => errors.push(args) },
  });
  context.window = context;
  const lifecycle = createLifecycle(context);
  for (const source of scripts.slice(0, -1)) vm.runInContext(source, context);
  const navigate = (next = route) => lifecycle.transition(next);
  const n = id => document.getElementById(id);
  const sample = () => ['ram-val-inuse', 'ram-val-standby', 'ram-val-free', 'ram-total-val']
    .map(id => n(id).textContent).concat([n('ram-bar-inuse').style.width, n('ram-bar-standby').style.width]);
  function dom(visible) {
    document.hidden = !visible;
    document.dispatchEvent({ type: 'visibilitychange' });
  }
  function host(visible, active = visible) {
    receive({ event: 'resourceProfileChanged', data: { profile: 'full', uiVisible: visible, uiActive: active } });
  }
  async function reply(index, response) {
    const call = calls[index];
    assert.equal(call?.method, 'getMemoryStatus', 'dispatch a real memory bridge request');
    receive({ id: call.id, ...response });
    await new Promise(resolve => setImmediate(resolve));
  }
  return {
    document, calls, intervals, timeouts, errors, mount, n, sample, navigate, dom, host,
    load: () => vm.runInContext(scripts.at(-1), context),
    tick: () => { for (const timer of [...intervals.values()]) timer.callback(); },
    resolve: (index, result) => reply(index, { ok: true, result }),
    reject: index => reply(index, { ok: false, error: 'Memory unavailable' }),
    dispose: () => lifecycle.dispose(),
  };
}

const oldDisplay = ['8.0 GB', '4.0 GB', '20.0 GB', '32.0 GB', '25%', '12.5%'];
const newDisplay = ['12.3 GB', '5.5 GB', '14.3 GB', '32.0 GB', '38.3%', '17.2%'];

for (const [label, route] of [['system-tools/memory', modern], ['power/ram', legacy]]) {
  test(label + ': one visible 5 s poll owner, also when the app is unfocused', async () => {
    const h = fixture(route);
    h.navigate(other);
    h.load();
    h.dom(true);
    assert.equal(h.calls.length, 0);
    assert.equal(h.intervals.size, 0);
    h.navigate(); // No resource profile received yet.
    h.host(true, false);
    h.navigate();
    h.dom(true);
    assert.equal(h.n('ram-panel').parentElement, h.mount);
    assert.deepEqual([...h.intervals.values()].map(t => t.delay), [5000]);
    assert.equal(h.calls.length, 1);
    h.tick();
    h.tick();
    assert.equal(h.calls.length, 1, 'slow sample must not overlap same-generation ticks');
    await h.resolve(0, oldSample);
    assert.deepEqual(h.sample(), oldDisplay);
    h.tick();
    assert.equal(h.calls.length, 2);
    await h.resolve(1, newSample);
    assert.deepEqual(h.sample(), newDisplay);
    h.navigate(other);
    h.tick(); h.host(false); h.host(true);
    assert.equal(h.intervals.size, 0);
    assert.equal(h.calls.length, 2);
  });
}

for (const [first, second] of [['dom', 'host'], ['host', 'dom']]) {
  test(first + ' alone pauses; both signals must be visible to open the panel once', async () => {
    const h = fixture();
    h[first](false);
    h.navigate(); // Simulate advanced.js finishing its lazy load after a hidden route was selected.
    h.load();
    h.tick();
    assert.equal(h.intervals.size, 0);
    assert.equal(h.calls.length, 0);
    h[second](false);
    h[first](true);
    h.dom(!h.document.hidden); // duplicate document signal
    assert.equal(h.calls.length, 0, 'second signal still hidden');
    h[second](true);
    h.host(true, false); h.dom(true);
    assert.equal(h.intervals.size, 1);
    assert.equal(h.calls.length, 1);
    await h.resolve(0, newSample);
    assert.deepEqual(h.sample(), newDisplay);
    h[first](false);
    h.tick();
    assert.equal(h.intervals.size, 0);
    assert.equal(h.calls.length, 1);
    h[first](true);
    assert.equal(h.calls.length, 2, 'single-signal resume must not depend on receiving the other event');
  });
}

test('reopen bypasses an unfinished read; its late reply cannot overwrite fresh values on the same DOM', async () => {
  const h = fixture();
  h.load(); h.navigate();
  const panel = h.n('ram-panel');
  await h.resolve(0, oldSample);
  h.tick(); // Old generation: a second read is now stalled.
  const obsoleteTick = [...h.intervals.values()][0].callback;
  h.navigate(other);
  h.navigate();
  assert.equal(h.calls.length, 3, 'immediate resume, before the old 120 s bridge timeout');
  assert.equal(h.n('ram-panel'), panel);
  assert.deepEqual(h.sample(), oldDisplay); // Keep the last known sample pending fresh data.
  await h.resolve(2, newSample);
  await h.resolve(1, oldSample);
  obsoleteTick();
  assert.deepEqual(h.sample(), newDisplay);
  assert.equal(h.calls.length, 3, 'no late timer work or retry from an obsolete generation');
});

for (const firstToSettle of [0, 1]) {
  test('two stalled generations coalesce repeated resumes and drain when reply ' + firstToSettle + ' arrives', async () => {
    const h = fixture();
    h.load(); h.navigate();
    const placeholder = h.sample();
    for (let i = 0; i < 10; i++) {
      h.dom(false); h.dom(true); h.tick(); h.dom(true);
    }
    assert.equal(h.calls.length, 2);
    assert.equal(h.timeouts.size, 2, 'two real transport requests, no pretend cancellation');
    assert.equal(h.intervals.size, 1);
    if (firstToSettle === 0) await h.resolve(0, oldSample); else await h.reject(1);
    assert.equal(h.calls.length, 3, 'exactly one pending resume is dispatched upon settlement');
    assert.deepEqual(h.sample(), placeholder);
    h.tick(); h.host(true); h.dom(true);
    assert.equal(h.calls.length, 3);
    await h.resolve(2, newSample);
    await h.resolve(1 - firstToSettle, oldSample);
    assert.deepEqual(h.sample(), newDisplay);
    assert.equal(h.calls.length, 3);
    assert.equal(h.timeouts.size, 0);
  });
}

test('active sample failure retains the last display and retries on the normal interval, never in a loop', async () => {
  const h = fixture();
  h.load(); h.navigate();
  await h.resolve(0, oldSample);
  h.tick();
  await h.reject(1);
  assert.equal(h.errors.length, 1);
  assert.equal(h.calls.length, 2);
  assert.deepEqual(h.sample(), oldDisplay);
  h.tick();
  assert.equal(h.calls.length, 3);
  await h.resolve(2, newSample);
  assert.deepEqual(h.sample(), newDisplay);
});

test('leaving or disposing cancels queued refresh, listeners and all subsequent hidden or late writes', async () => {
  const h = fixture();
  h.load(); h.navigate();
  await h.resolve(0, oldSample);
  h.tick(); h.host(false); h.host(true); h.host(false); h.host(true); // Two stale calls; resume queued.
  assert.equal(h.calls.length, 3, 'one completed sample plus two stalled requests');
  h.navigate(other);
  await h.resolve(1, newSample);
  await h.reject(2);
  h.tick(); h.dom(false); h.dom(true); h.host(false); h.host(true);
  assert.equal(h.intervals.size, 0);
  assert.equal(h.calls.length, 3);
  assert.deepEqual(h.sample(), oldDisplay);
  h.navigate();
  assert.equal(h.calls.length, 4);
  h.dispose(); h.dispose();
  await h.resolve(3, newSample);
  h.tick(); h.dom(false); h.dom(true); h.host(false); h.host(true);
  assert.equal(h.document.listenerCount('resourceprofilechange'), 0);
  assert.equal(h.document.listenerCount('visibilitychange'), 1, 'only perf-guard keeps its document listener');
  assert.equal(h.intervals.size, 0);
  assert.equal(h.timeouts.size, 0);
  assert.equal(h.calls.length, 4);
  assert.deepEqual(h.sample(), oldDisplay);
});

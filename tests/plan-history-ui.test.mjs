import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import { namespaces } from './i18n-catalogs.mjs';
import { installLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';

function source(path) {
  return readFileSync(new URL('../' + path, import.meta.url), 'utf8');
}

const html = source('src/VoltManager/wwwroot/index.html');

test('plan history is reachable from the plan reason and both power navigation shells', () => {
  assert.match(html, /id="open-plan-history"/);
  assert.match(html, /id="vm-panel-power-plans-active"[\s\S]*?id="vm-power-history-disclosure"[\s\S]*?id="vm-power-history"/);
  // Active-plan click wiring to activateSubview('power-plans', 'active') and vm-power-history-disclosure
  // is covered by 'clicking plan history opens the disclosure and active power plans' below.
});

test('clicking plan history opens the disclosure and active power plans', async (t) => {
  const { installBrowser } = await import('./helpers/browser-env.mjs');
  const { FakeNode } = await import('./helpers/dom-harness.mjs');
  const { installBridge } = await import('../src/VoltManager/wwwroot/js/core/bridge.js');
  const { ui } = await import('../src/VoltManager/wwwroot/js/core/ui.js');
  const env = installBrowser({ timers: false });
  t.after(env.restore);

  const btn = env.document.registerId(new FakeNode({ id: 'open-plan-history' }));
  const disclosure = env.document.registerId(new FakeNode({ id: 'vm-power-history-disclosure' }));
  disclosure.open = false;
  disclosure.scrollIntoView = function (options) { this.scrolled = options.block; };

  const calls = [];
  const prevActivateView = ui.activateView;
  const prevActivateSubview = ui.activateSubview;
  ui.activateView = (...args) => calls.push(['view', ...args]);
  ui.activateSubview = (...args) => calls.push(['subview', ...args]);
  t.after(() => {
    ui.activateView = prevActivateView;
    ui.activateSubview = prevActivateSubview;
  });

  installBridge();
  const { initActivePlan } = await import('../src/VoltManager/wwwroot/js/sections/power-plans/active-plan.js?case=history-click');
  initActivePlan();
  btn.dispatchEvent({ type: 'click', target: btn });

  assert.equal(disclosure.open, true);
  assert.deepEqual(calls, [['view', 'power-plans', true], ['subview', 'power-plans', 'active']]);
  assert.equal(disclosure.scrolled, 'start');
});

test('history filters, 50-row paging and problem semantics are explicit', async (t) => {
  const h = await historyHarness(t);
  const filters = h.nodes.get('plan-history-shell').children[0].children[0].children.map(c => c.dataset?.filter);
  assert.deepEqual(filters, ['all', 'automatic', 'manual', 'external', 'problems']);
  h.state.entries = [
    { id: 1, category: 'automatic', source: 'rule', reasonCode: 'r', outcome: 'applied', lastTimestampUtc: '2026-09-06T08:00:00Z' },
    { id: 2, category: 'manual', source: 'manual', reasonCode: 'r', outcome: 'failed', lastTimestampUtc: '2026-09-06T08:00:01Z' },
    { id: 3, category: 'external', source: 'external', reasonCode: 'r', outcome: 'unverifiable', lastTimestampUtc: '2026-09-06T08:00:02Z' },
  ];
  h.state.filter = 'problems';
  h.renderPlanHistory();
  assert.equal(h.nodes.get('plan-history-list').children.length, 2, 'problems filter includes failed and unverifiable');
  // 50-row paging is covered by 'actual history renderer pages, filters, and keeps app names literal'.
});

test('history revision handling rejects stale notifications and stale snapshots', async (t) => {
  const h = await historyHarness(t);
  h.requests[0].resolve({ revision: 5, entries: [] });
  await flush();
  assert.equal(h.state.revision, 5);
  h.events.get('planHistoryChanged')({ revision: 4 });
  assert.equal(h.requests.length, 1, 'stale notification must not trigger a reload');
  h.events.get('planHistoryChanged')({ revision: 6 });
  assert.equal(h.requests.length, 2, 'newer visible notification triggers a reload');
  // In-flight revision races and hidden dirty queueing are covered by the harness tests below.
});

test('history renders names as text and formats localized dates down to seconds', async (t) => {
  const h = await historyHarness(t, 'en');
  h.state.entries = [{
    id: 1, category: 'automatic', source: 'appProfile', reasonCode: 'profile_applied',
    outcome: 'applied', details: { appName: 'App' }, lastTimestampUtc: '2026-09-06T08:04:09Z',
  }];
  h.renderPlanHistory();
  const timeText = h.nodes.get('plan-history-list').children[0].children[0].children[0].textContent;
  assert.match(timeText, /:\d{2}:\d{2}/, 'formatted timestamp must include seconds');
  // Text-only rendering (innerHTML throws) is covered by 'actual history renderer pages, filters, and keeps app names literal'.
});

test('history exposes empty, filtered-empty, load-error retry and clear states', async (t) => {
  const h = await historyHarness(t, 'en');
  const stateEl = h.nodes.get('plan-history-state');
  const catalog = namespaces.planHistory.en;

  h.requests[0].resolve({ revision: 1, entries: [] });
  await flush();
  assert.equal(stateEl.hidden, false);
  const emptyText = stateEl.textContent;
  assert.equal(emptyText, catalog.empty);

  h.state.entries = [{
    id: 1, category: 'automatic', source: 'rule', reasonCode: 'r',
    outcome: 'applied', lastTimestampUtc: '2026-09-06T08:00:00Z',
  }];
  h.state.filter = 'problems';
  h.renderPlanHistory();
  assert.equal(stateEl.hidden, false);
  assert.equal(stateEl.textContent, catalog.noResults);
  assert.notEqual(stateEl.textContent, emptyText, 'empty and filtered-empty must show distinct messages');

  const failing = h.loadPlanHistory();
  h.requests[1].reject(new Error('boom'));
  await failing;
  assert.equal(stateEl.hidden, false);
  assert.equal(stateEl.textContent, catalog.loadError);
  // Retry button visibility/recovery and clearPlanHistory are covered by
  // 'history retries failed reads without starting a request loop' and
  // 'clearing history cannot lose a newer event while an older snapshot is in flight'.
});

test('history translations cover Italian, English, Spanish and Chinese', () => {
  for (const locale of ['it', 'en', 'es', 'zh']) {
    assert.ok(namespaces.core[locale].plan_history_link);
    assert.ok(namespaces.uiReorganization[locale].tab_plan_history);
  }
  assert.match(namespaces.planHistory.it.note, /^Ultimi 500 eventi della sessione/);
  assert.match(namespaces.planHistory.en.note, /^Last 500 events from this session/);
  assert.match(namespaces.planHistory.es.note, /^Últimos 500 eventos de la sesión/);
  assert.match(namespaces.planHistory.zh.note, /^本次会话最近 500 个事件/);
});

test('bridge event subscription supports lifecycle cleanup', async (t) => {
  const h = await historyHarness(t);
  h.requests[0].resolve({ revision: 1, entries: [] });
  await flush();
  h.descriptor.dispose();
  h.state.dirty = false;
  h.events.get('planHistoryChanged')({ revision: 9 });
  assert.equal(h.state.dirty, false, 'a disposed subscription must not mark the history as stale');
  assert.equal(h.requests.length, 1, 'disposed history must unsubscribe from planHistoryChanged');
});

// Execute the real history module with a small DOM and deferred bridge replies.
async function historyHarness(t, language = 'en', withDisclosure = false) {
  const { installBrowser } = await import('./helpers/browser-env.mjs');
  const { installBridge } = await import('../src/VoltManager/wwwroot/js/core/bridge.js');
  const { createI18n } = await import('../src/VoltManager/wwwroot/js/i18n/index.js');
  const env = installBrowser({ timers: false, storage: { volt_lang: language } });
  t.after(env.restore);

  const previousConfirm = Object.getOwnPropertyDescriptor(env.window, 'confirm');
  const confirmations = [];
  let confirm = () => true;
  Object.defineProperty(env.window, 'confirm', {
    configurable: true, value: message => { confirmations.push(message); return confirm(); },
  });
  t.after(() => {
    if (previousConfirm) Object.defineProperty(env.window, 'confirm', previousConfirm);
    else delete env.window.confirm;
  });

  const nodes = new Map();
  const events = new Map();
  const requests = [];
  const node = () => ({
    children: [], dataset: {}, textContent: '', hidden: false, disabled: false, isConnected: true,
    classList: { contains: () => false },
    setAttribute() {},
    getClientRects() { return [{}]; },
    focus() { env.document.activeElement = this; },
    set innerHTML(_) { throw new Error('Dynamic history content must remain text'); },
    appendChild(child) { this.children.push(child); if (child.id) nodes.set(child.id, child); },
    replaceChildren() { this.children = []; },
    addEventListener(name, handler) { this[name] = handler; },
    removeEventListener(name) { delete this[name]; },
    closest() { return this; },
  });
  nodes.set('plan-history-mount', node());
  if (withDisclosure) nodes.set('vm-power-history-disclosure', Object.assign(node(), { open: false }));
  const panel = node();
  env.document.hidden = false;
  env.document.getElementById = id => nodes.get(id);
  env.document.createElement = node;
  env.document.querySelector = selector => selector.startsWith('[data-vm-panel-group=') ? panel : null;
  env.document.querySelectorAll = () => [];
  const origDocAdd = env.document.addEventListener.bind(env.document);
  const origDocRemove = env.document.removeEventListener.bind(env.document);
  env.document.addEventListener = (name, handler) => { events.set(name, handler); origDocAdd(name, handler); };
  env.document.removeEventListener = (name, handler) => { events.delete(name); origDocRemove(name, handler); };

  const origConsoleError = console.error;
  console.error = () => {};
  t.after(() => { console.error = origConsoleError; });

  installBridge();
  env.window.chrome.webview.postMessage = msg => {
    requests.push({
      method: msg.method,
      resolve: result => env.respond({ id: msg.id, ok: true, result }),
      reject: err => env.respond({ id: msg.id, ok: false, error: err.message }),
    });
  };
  const i18n = createI18n({
    surface: 'dashboard',
    storage: { getItem: () => language, setItem() {} },
    load: async lang => ({
      core: (namespaces.core && namespaces.core[lang]) || {},
      planHistory: (namespaces.planHistory && namespaces.planHistory[lang]) || {},
    }),
  });
  await i18n.ready;

  let registered;
  const lifecycle = installLifecycle();
  lifecycle.reset();
  const origRegister = lifecycle.register.bind(lifecycle);
  lifecycle.register = (_id, descriptor) => {
    registered = descriptor;
    descriptor.init();
    descriptor.activate({ view: 'power-plans', subviews: { 'power-plans': 'history' } });
  };
  t.after(() => { lifecycle.register = origRegister; lifecycle.reset(); });
  const caseId = `${language}-${withDisclosure}-${Math.random()}`;
  const mod = await import(`../src/VoltManager/wwwroot/js/sections/power-plans/history.js?case=${caseId}`);
  mod.initPlanHistory();
  events.set('planHistoryChanged', data => env.respond({ event: 'planHistoryChanged', data }));

  return {
    loadPlanHistory: mod.loadPlanHistory,
    historyExplanation: mod.historyExplanation,
    historyNumber: mod.historyNumber,
    renderPlanHistory: mod.renderPlanHistory,
    state: mod.planHistoryState,
    descriptor: registered,
    nodes, events, requests, confirmations, document: env.document,
    setConfirm: fn => { confirm = fn; },
    clickClear: () => nodes.get('plan-history-shell').click({ target: {
      closest: selector => selector === '#plan-history-clear' ? nodes.get('plan-history-clear') : null,
    } }),
  };
}

const flush = () => new Promise(resolve => setImmediate(resolve));

test('history waits for the disclosure to open and responds to subsequent toggles', async (t) => {
  const h = await historyHarness(t, 'en', true);
  const disclosure = h.nodes.get('vm-power-history-disclosure');
  assert.equal(h.requests.length, 0);
  disclosure.open = true;
  disclosure.toggle();
  assert.equal(h.requests[0].method, 'getPlanHistory');
  h.requests[0].resolve({ revision: 1, entries: [] });
  await flush();
  disclosure.open = false;
  disclosure.toggle();
  assert.equal(h.requests.length, 1);
  disclosure.open = true;
  disclosure.toggle();
  assert.equal(h.requests.length, 2);
  h.requests[1].resolve({ revision: 1, entries: [] });
  await flush();
});

test('a notification arriving during a read triggers a fresh snapshot without rendering stale data', async (t) => {
  const h = await historyHarness(t);
  const loading = h.loadPlanHistory();
  h.events.get('planHistoryChanged')({ revision: 2 });
  h.requests[0].resolve({ revision: 1, entries: [{ id: 1 }] });
  await loading;
  assert.equal(h.state.revision, -1);
  assert.equal(h.requests.length, 2);
  h.requests[1].resolve({ revision: 2, entries: [] });
  await flush();
  assert.equal(h.state.revision, 2);
  assert.equal(h.state.dirty, false);
});

const syntheticHistory = [
  { id: 21, category: 'manual', reasonCode: 'manual_selection', outcome: 'applied', lastTimestampUtc: '2026-09-06T08:00:00Z' },
  { id: 22, category: 'manual', reasonCode: 'manual_selection', outcome: 'applied', lastTimestampUtc: '2026-09-06T08:00:01Z' },
];

test('cancelling the history confirmation sends no destructive request and leaves focus and records intact', async (t) => {
  const h = await historyHarness(t, 'es');
  h.requests[0].resolve({ revision: 1, entries: syntheticHistory });
  await flush();
  const button = h.nodes.get('plan-history-clear');
  button.focus();
  h.setConfirm(() => false);
  const clicking = h.clickClear();
  assert.deepEqual(h.confirmations, ['¿Vaciar historial?']);
  assert.deepEqual(h.requests.map(r => r.method), ['getPlanHistory']);
  await clicking;
  assert.equal(h.document.activeElement, button);
  assert.equal(button.disabled, false);
  assert.equal(h.nodes.get('plan-history-list').children.length, 2);
});

for (const failure of ['reject', 'negative-ack', 'malformed-ack']) {
  test('a ' + failure + ' keeps the page and requires a newly confirmed attempt', async (t) => {
    const h = await historyHarness(t);
    const entries = Array.from({ length: 60 }, (_, i) => ({ ...syntheticHistory[i % 2], id: i + 1 }));
    h.requests[0].resolve({ revision: 10, entries });
    await flush();
    h.state.filter = 'manual';
    h.state.visibleCount = 100;
    h.renderPlanHistory();
    const button = h.nodes.get('plan-history-clear');
    button.focus();
    const first = h.clickClear();
    assert.equal(button.disabled, true);
    const duplicate = h.clickClear();
    assert.equal(h.confirmations.length, 1);
    assert.deepEqual(h.requests.map(r => r.method), ['getPlanHistory', 'clearPlanHistory']);
    await duplicate;
    // Chromium can put focus on body when the active button is disabled.
    h.document.activeElement = h.document.body;
    if (failure === 'reject') h.requests[1].reject(new Error('synthetic clear failure'));
    else if (failure === 'negative-ack') h.requests[1].resolve({ success: false, revision: 11 });
    else h.requests[1].resolve({ revision: '11' });
    await first;
    assert.equal(h.nodes.get('plan-history-list').children.length, 60);
    assert.match(h.nodes.get('plan-history-state').textContent, /Clear history: The action could not be completed/);
    assert.equal(h.state.filter, 'manual');
    assert.equal(h.state.visibleCount, 100);
    assert.equal(h.state.revision, 10);
    assert.equal(button.disabled, false);
    assert.equal(h.nodes.get('plan-history-retry').hidden, true, 'failure is not a read error');
    assert.equal(h.document.activeElement, button);
    assert.equal(h.requests.length, 2, 'failure does not replay the clear');

    const retry = h.clickClear();
    assert.equal(h.confirmations.length, 2);
    assert.equal(h.requests[2].method, 'clearPlanHistory');
    const otherControl = h.nodes.get('plan-history-more');
    otherControl.focus();
    h.requests[2].resolve({ revision: 11 });
    await retry;
    assert.equal(h.document.activeElement, otherControl, 'completion cannot take focus from another control');
    assert.equal(h.nodes.get('plan-history-list').children.length, 0);
    assert.equal(h.nodes.get('plan-history-state').textContent, namespaces.planHistory.en.empty);
    assert.equal(button.disabled, false);
  });
}

for (const readFirst of [true, false]) {
  test('concurrent read and clear failures preserve cached history, read first: ' + readFirst, async (t) => {
    const h = await historyHarness(t);
    h.requests[0].resolve({ revision: 10, entries: syntheticHistory });
    await flush();
    const clearing = h.clickClear();
    h.events.get('planHistoryChanged')({ revision: 11 });
    assert.deepEqual(h.requests.map(r => r.method), ['getPlanHistory', 'clearPlanHistory', 'getPlanHistory']);
    const failRead = async () => {
      h.requests[2].reject(new Error('synthetic read failure'));
      await flush();
      assert.equal(h.nodes.get('plan-history-list').children.length, 2);
    };
    const failClear = async () => {
      h.requests[1].reject(new Error('synthetic clear failure'));
      await clearing;
      assert.equal(h.nodes.get('plan-history-list').children.length, 2);
    };
    if (readFirst) {
      await failRead();
      await failClear();
    } else {
      await failClear();
      await failRead();
    }

    assert.equal(h.nodes.get('plan-history-retry').hidden, false);
    assert.equal(h.nodes.get('plan-history-state').textContent,
      'Clear history: The action could not be completed. Could not load history.');
    const freshRead = h.loadPlanHistory();
    assert.equal(h.requests[3].method, 'getPlanHistory');
    h.requests[3].resolve({ revision: 11, entries: [{ ...syntheticHistory[0], id: 31 }] });
    await freshRead;
    assert.deepEqual(h.state.entries.map(entry => entry.id), [31], 'a fresh authoritative read takes precedence');
    assert.equal(h.nodes.get('plan-history-list').children.length, 1);
    assert.equal(h.confirmations.length, 1, 'read retry must not replay deletion');
  });
}

test('clearing history cannot lose a newer event while an older snapshot is in flight', async (t) => {
  const h = await historyHarness(t);
  const loading = h.loadPlanHistory();
  const clearing = h.clickClear();
  assert.equal(h.confirmations.length, 1);
  h.events.get('planHistoryChanged')({ revision: 3 });
  h.requests[1].resolve({ revision: 2 });
  await clearing;
  h.requests[0].resolve({ revision: 1, entries: [] });
  await loading;
  assert.equal(h.requests.length, 3);
  h.requests[2].resolve({ revision: 3, entries: [{ id: 3 }] });
  await flush();
  assert.equal(h.state.entries[0].id, 3);
  assert.equal(h.state.revision, 3);
});

test('history parks bridge reads while hidden and catches up when visible again', async (t) => {
  const h = await historyHarness(t);
  h.requests[0].resolve({ revision: 0, entries: [] });
  await flush();
  h.document.hidden = true;
  h.events.get('planHistoryChanged')({ revision: 4 });
  assert.equal(h.requests.length, 1);
  assert.equal(h.state.dirty, true);
  h.document.hidden = false;
  h.events.get('visibilitychange')();
  h.requests[1].resolve({ revision: 4, entries: [] });
  await flush();
  assert.equal(h.state.revision, 4);
});

test('history retries failed reads without starting a request loop', async (t) => {
  const h = await historyHarness(t);
  const loading = h.loadPlanHistory();
  h.requests[0].reject(new Error('bridge unavailable'));
  await loading;
  assert.equal(h.state.error, true);
  assert.equal(h.requests.length, 1);
  assert.equal(h.nodes.get('plan-history-retry').hidden, false);
  const retrying = h.loadPlanHistory();
  h.events.get('planHistoryChanged')({ revision: 1 });
  h.requests[1].resolve({ revision: 0, entries: [] });
  await retrying;
  assert.equal(h.requests.length, 3);
  h.requests[2].resolve({ revision: 1, entries: [] });
  await flush();
  assert.equal(h.state.error, false);
  assert.equal(h.state.revision, 1);
});

test('an invalid bridge snapshot fails once and offers retry', async (t) => {
  const h = await historyHarness(t);
  const loading = h.loadPlanHistory();
  h.requests[0].resolve(null);
  await loading;
  assert.equal(h.state.error, true);
  assert.equal(h.requests.length, 1);
  assert.equal(h.nodes.get('plan-history-retry').hidden, false);
});

test('actual history renderer pages, filters, and keeps app names literal', async (t) => {
  const h = await historyHarness(t);
  const name = 'Editor $& <img src=x onerror=alert(1)>';
  h.state.entries = Array.from({ length: 60 }, (_, id) => ({
    id, category: 'automatic', source: 'appProfile', reasonCode: 'profile_applied',
    outcome: 'applied', details: { appName: name }, lastTimestampUtc: '2026-09-06T08:00:00Z',
  }));
  h.renderPlanHistory();
  const list = h.nodes.get('plan-history-list');
  assert.equal(list.children.length, 50);
  assert.equal(list.children[0].children[1].textContent, `App profile: ${name}`);
  assert.equal(h.nodes.get('plan-history-more').hidden, false);
  h.state.visibleCount += 50;
  h.renderPlanHistory();
  assert.equal(list.children.length, 60);
  h.state.filter = 'problems';
  h.renderPlanHistory();
  assert.equal(list.children.length, 0);
  assert.match(h.nodes.get('plan-history-state').textContent, /No events match/);
});

test('reason codes shared by different automations retain the right cause in every language', async (t) => {
  for (const language of ['it', 'en', 'es', 'zh']) {
    const h = await historyHarness(t, language);
    const explain = (source, reasonCode) => h.historyExplanation({ source, reasonCode });
    assert.notEqual(explain('powerSource', 'disabled_restore'), explain('powerSource', 'unplugged_restore'));
    assert.equal(h.historyNumber(null), '—');
  }
});

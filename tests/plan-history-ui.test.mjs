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
const history = source('src/VoltManager/wwwroot/js/sections/power-plans/history.js');
const dashboard = source('src/VoltManager/wwwroot/js/sections/power-plans/active-plan.js');
const bridge = source('src/VoltManager/wwwroot/js/core/bridge.js');

test('plan history is reachable from the plan reason and both power navigation shells', () => {
  assert.match(html, /id="open-plan-history"/);
  assert.match(html, /id="vm-panel-power-plans-active"[\s\S]*?id="vm-power-history-disclosure"[\s\S]*?id="vm-power-history"/);
  assert.match(dashboard, /activateSubview\('power-plans', 'active'\)/);
  assert.match(dashboard, /vm-power-history-disclosure/);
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

test('history filters, 50-row paging and problem semantics are explicit', () => {
  assert.match(history, /visibleCount: 50/);
  assert.match(history, /\['all', 'automatic', 'manual', 'external', 'problems'\]/);
  assert.match(history, /entry\.outcome === 'failed' \|\| entry\.outcome === 'unverifiable'/);
  assert.match(history, /filtered\.slice\(0, planHistoryState\.visibleCount\)/);
  assert.match(history, /planHistoryState\.visibleCount \+= 50/);
});

test('history revision handling rejects stale notifications and stale snapshots', () => {
  assert.match(history, /revision >= Math\.max\(planHistoryState\.revision, planHistoryState\.notifiedRevision\)/);
  assert.match(history, /revision <= planHistoryState\.revision\) return/);
  assert.match(history, /planHistoryState\.dirty = true/);
  assert.match(history, /if \(planHistoryVisible\(\)\) loadPlanHistory\(\)/);
});

test('history renders names as text and formats localized dates down to seconds', () => {
  const historyUi = history;
  assert.match(historyUi, /second: '2-digit'/);
  assert.match(historyUi, /I18n\.date/);
  assert.match(historyUi, /I18n\.number/);
  assert.match(historyUi, /node\.textContent = String\(textValue\)/);
  assert.doesNotMatch(historyUi, /innerHTML/);
});

test('history exposes empty, filtered-empty, load-error retry and clear states', () => {
  assert.match(history, /state\.textContent = ht\('empty'\)/);
  assert.match(history, /state\.textContent = ht\('noResults'\)/);
  assert.match(history, /state\.textContent = ht\('loadError'\)/);
  assert.match(history, /Host\.call\('clearPlanHistory'\)/);
  assert.match(history, /id = 'plan-history-retry'/);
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

test('bridge event subscription supports lifecycle cleanup', () => {
  assert.match(bridge, /return \(\) => \{/);
  assert.match(bridge, /current\.splice\(index, 1\)/);
  assert.match(history, /planHistoryUnsubscribe = Host\.on\('planHistoryChanged'/);
  assert.match(history, /dispose\(\)/);
  assert.match(history, /planHistoryUnsubscribe\(\)/);
});

// Execute the real history module with a small DOM and deferred bridge replies.
async function historyHarness(t, language = 'en', withDisclosure = false) {
  const { installBrowser } = await import('./helpers/browser-env.mjs');
  const { installBridge } = await import('../src/VoltManager/wwwroot/js/core/bridge.js');
  const { createI18n } = await import('../src/VoltManager/wwwroot/js/i18n/index.js');
  const env = installBrowser({ timers: false, storage: { volt_lang: language } });
  t.after(env.restore);

  const nodes = new Map();
  const events = new Map();
  const requests = [];
  const node = () => ({
    children: [], dataset: {}, textContent: '', hidden: false,
    classList: { contains: () => false },
    setAttribute() {},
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
    nodes, events, requests, document: env.document,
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

test('clearing history cannot lose a newer event while an older snapshot is in flight', async (t) => {
  const h = await historyHarness(t);
  const loading = h.loadPlanHistory();
  const clearing = h.nodes.get('plan-history-shell').click({ target: {
    closest: selector => selector === '#plan-history-clear' ? {} : null,
  } });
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

import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { createRouter } from '../src/VoltManager/wwwroot/js/core/router.js';
import { initOverviewStatus } from '../src/VoltManager/wwwroot/js/sections/overview/status.js';

const read = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');
const resolveFile = (rel) => fileURLToPath(new URL(rel, import.meta.url));
const runFile = (rel, ctx) => vm.runInContext(readFileSync(resolveFile(rel), 'utf8'), ctx, { filename: resolveFile(rel) });

class FakeClassList {
  constructor(initial = []) { this.set = new Set(initial); }
  add(...names) { names.forEach(n => this.set.add(n)); }
  remove(...names) { names.forEach(n => this.set.delete(n)); }
  contains(name) { return this.set.has(name); }
  toggle(name, force) {
    const on = force === undefined ? !this.set.has(name) : !!force;
    if (on) this.set.add(name); else this.set.delete(name);
    return on;
  }
}

function makeEl(tag, { id = '', classes = [], dataset = {}, rect = { left: 0, top: 0, width: 120, height: 40 } } = {}) {
  const attrs = new Map();
  const listeners = new Map();
  const el = {
    tagName: tag.toUpperCase(),
    id,
    classList: new FakeClassList(classes),
    dataset: { ...dataset },
    style: {
      props: {},
      setProperty(k, v) { this.props[k] = v; },
      getPropertyValue(k) { return this.props[k] || ''; },
    },
    children: [],
    textContent: '',
    scrollTop: 120,
    setAttribute(k, v) { attrs.set(k, String(v)); },
    getAttribute(k) { return attrs.has(k) ? attrs.get(k) : null; },
    appendChild(child) { this.children.push(child); return child; },
    insertBefore(child) { this.children.unshift(child); return child; },
    remove() { this.removed = true; },
    querySelector() { return null; },
    querySelectorAll() { return []; },
    closest(sel) {
      if (sel.split(',').some(s => this.classList.contains(s.trim().replace(/^\./, '')))) return this;
      return null;
    },
    getBoundingClientRect() { return rect; },
    addEventListener(type, fn) { (listeners.get(type) || listeners.set(type, []).get(type)).push(fn); },
    removeEventListener(type, fn) {
      const list = listeners.get(type);
      if (list) listeners.set(type, list.filter(f => f !== fn));
    },
    dispatch(type, ev = {}) { (listeners.get(type) || []).forEach(fn => fn({ currentTarget: this, ...ev })); },
  };
  return el;
}

test('activateView positions sidebar indicator before toggling views, never blocks on advanced.js, and ignores repeat clicks', async () => {
  const order = [];
  const timers = [];
  let powerLoadCalls = 0;
  let resolvePowerLoad;
  const overview = makeEl('section', { classes: ['vm-reorg-view', 'flex'], dataset: { vmView: 'overview' } });
  const plans = makeEl('section', { classes: ['vm-reorg-view', 'hidden'], dataset: { vmView: 'power-plans' } });
  const origToggle = plans.classList.toggle.bind(plans.classList);
  plans.classList.toggle = (name, force) => {
    if (name === 'hidden') order.push('toggle-view');
    return origToggle(name, force);
  };
  const overviewLink = makeEl('a', { classes: ['nav-item'], dataset: { view: 'overview' } });
  const plansLink = makeEl('a', { classes: ['nav-item'], dataset: { view: 'power-plans' } });
  const main = makeEl('main', { id: 'main-content' });
  const emitted = [];
  let lifecycleCalls = 0;

  const doc = {
    readyState: 'loading',
    documentElement: { dataset: {} },
    getElementById: (id) => (id === 'main-content' ? main : null),
    querySelector: (sel) => {
      if (sel === '.vm-reorg-view[data-vm-view="power-plans"]') return plans;
      if (sel === '.vm-reorg-view[data-vm-view="overview"]') return overview;
      return null;
    },
    querySelectorAll: (sel) => {
      if (sel === '.vm-reorg-view') return [overview, plans];
      if (sel === '#nav-list .nav-item[data-view]') return [overviewLink, plansLink];
      return [];
    },
    addEventListener() {},
    dispatchEvent(ev) { emitted.push(ev); },
  };
  const win = {
    document: doc,
    VoltUiReorg: {
      positionIndicator() { order.push('position-indicator'); },
    },
    VoltViewLifecycle: { transition() { lifecycleCalls += 1; } },
    __voltEnsurePowerScripts() {
      powerLoadCalls += 1;
      return new Promise(resolve => { resolvePowerLoad = resolve; });
    },
    CustomEvent: class { constructor(type, init = {}) { this.type = type; this.detail = init.detail; } },
    MouseEvent: class { constructor(type, init = {}) { this.type = type; Object.assign(this, init); } },
    Event: class { constructor(type, init = {}) { this.type = type; Object.assign(this, init); } },
    history: { replaceState() {} },
    location: { hash: '' },
    addEventListener() {},
    removeEventListener() {},
    dispatchEvent() {},
  };

  const { api } = createRouter({
    win,
    doc,
    Host: null,
    timers: {
      setTimeout: (fn, delay) => { timers.push({ fn, delay }); return timers.length; },
      requestAnimationFrame: () => 1,
    },
    getComputedStyleFn: () => ({ display: 'block' }),
  });

  api.activateView('power-plans', false);
  // Indicator positioned BEFORE view visibility toggle, and switch completed synchronously
  assert.deepEqual(order, ['position-indicator', 'toggle-view']);
  assert.equal(plans.classList.contains('hidden'), false);
  assert.equal(plans.getAttribute('aria-hidden'), 'false');
  assert.equal(overview.getAttribute('aria-hidden'), 'true');
  assert.ok(timers.every(t => t.delay === 0), 'only deferred legacy dispatch may be scheduled');
  assert.equal(powerLoadCalls, 1);
  assert.equal(lifecycleCalls, 1);

  // Clicking the already-active section is a no-op (still updates hash when requested)
  const eventsBefore = emitted.length;
  api.activateView('power-plans', true);
  assert.equal(emitted.length, eventsBefore);
  assert.equal(powerLoadCalls, 1);

  // Subview activation updates state and emits voltuisubviewchanged
  api.activateSubview('power-plans', 'advanced');
  assert.equal(plans.classList.contains('vm-view-switching'), false);
  assert.equal(api.state.subviews['power-plans'], 'advanced');
  assert.equal(lifecycleCalls, 2);

  // When deferred advanced.js finishes loading, lifecycle syncs once
  resolvePowerLoad();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(lifecycleCalls, 3);
});

test('overview status skips overview DOM writes off-overview and uses scaleX meters without getComputedStyle', () => {
  const nodes = new Map();
  for (const id of [
    'cpu-pct', 'gpu-pct', 'ram-pct', 'disk-pct',
    'ov-metric-cpu', 'ov-meter-cpu', 'ov-metric-gpu', 'ov-meter-gpu',
    'ov-metric-ram', 'ov-meter-ram', 'ov-metric-disk', 'ov-meter-disk',
    'vm-top-plan', 'vm-top-automation', 'manual-override-chip', 'master-toggle',
  ]) {
    nodes.set(id, makeEl('div', { id }));
  }
  nodes.get('cpu-pct').textContent = '45%';
  nodes.get('manual-override-chip').classList.add('hidden');
  nodes.get('master-toggle').checked = true;

  const dashboard = { latest: { cpu: 45 } };
  let paint;
  const flush = () => { const callback = paint; paint = null; callback?.(); };
  const api = { ready: true, state: { view: 'overview' }, t: k => k, activateView() {}, activateSubview() {} };

  initOverviewStatus({
    win: {
      VoltUiReorg: api,
      VoltDashboardMetrics: dashboard,
      MutationObserver: class { observe() {} disconnect() {} },
    },
    doc: {
      hidden: false,
      body: { id: 'body' },
      getElementById: id => nodes.get(id) || null,
      querySelector: () => null,
      querySelectorAll: () => [],
      addEventListener() {},
    },
    Host: null,
    raf: cb => { paint = cb; return 1; },
    cancelRaf: () => {},
    timers: { setInterval: () => 1, clearInterval() {} },
  });
  flush();

  assert.equal(nodes.get('ov-meter-cpu').style.transform, 'scaleX(0.45)');
  assert.equal(nodes.get('ov-meter-cpu').style.width, undefined);

  // Switching away from overview skips hidden overview metric writes on metrics ticks
  api.state.view = 'automations';
  nodes.get('cpu-pct').textContent = '88%';
  dashboard.latest = { cpu: 88 }; dashboard.schedule(); flush();
  assert.equal(nodes.get('ov-metric-cpu').textContent, '45%');
  assert.equal(nodes.get('ov-meter-cpu').style.transform, 'scaleX(0.45)');

  api.state.view = 'settings';
  dashboard.latest = { cpu: 90 }; dashboard.schedule(); flush();
  assert.equal(nodes.get('ov-metric-cpu').textContent, '45%');
});

test('energy-suggestions avoids redundant viewchange and desktop metrics work after mounting', () => {
  const docListeners = new Map();
  const hostSubs = new Map();
  const overview = makeEl('section', { id: 'view-overview' });
  const grid = makeEl('div', { classes: ['vm-overview-grid'] });
  const btn = makeEl('button', { id: 'btn-energy-tips' });
  const badge = makeEl('span', { id: 'vm-tips-badge' });
  let selectorQueries = 0;

  const ctx = vm.createContext({
    window: {
      Host: {
        available: false,
        on: (name, fn) => hostSubs.set(name, fn),
      },
      I18n: { t: k => k, getLang: () => 'en' },
    },
    document: {
      readyState: 'complete',
      hidden: false,
      documentElement: { dataset: { vmHasBattery: 'false' } },
      getElementById: (id) => {
        if (id === 'view-overview') return overview;
        if (id === 'btn-energy-tips') return btn;
        if (id === 'vm-tips-badge') return badge;
        return null;
      },
      querySelector: (sel) => {
        selectorQueries += 1;
        return sel === '#view-overview .vm-overview-grid' ? grid : null;
      },
      querySelectorAll: () => [],
      createElement: (tag) => makeEl(tag),
      addEventListener(type, fn) { (docListeners.get(type) || docListeners.set(type, []).get(type)).push(fn); },
    },
    console,
    Date,
    setTimeout: () => 1,
    clearTimeout: () => {},
  });
  ctx.Host = ctx.window.Host;
  ctx.I18n = ctx.window.I18n;
  ctx.window.document = ctx.document;
  runFile('../src/VoltManager/wwwroot/js/sections/overview/suggestions-rules.js', ctx);
  runFile('../src/VoltManager/wwwroot/js/sections/overview/energy-suggestions.js', ctx);

  // Already mounted after boot -> subsequent viewchange/voltuiviewchanged do not re-query or re-mount
  docListeners.get('voltuiready')[0]();
  const queriesAfterMount = selectorQueries;
  docListeners.get('viewchange')[0]();
  docListeners.get('voltuiviewchanged')[0]();
  assert.equal(selectorQueries, queriesAfterMount);

  // Desktop metrics tick with vmHasBattery === 'false' skips render
  let badgeWrites = 0;
  const origDesc = Object.getOwnPropertyDescriptor(badge, 'textContent');
  Object.defineProperty(badge, 'textContent', {
    get() { return origDesc ? origDesc.value : ''; },
    set(v) { badgeWrites += 1; if (origDesc) origDesc.value = v; },
    configurable: true,
  });
  hostSubs.get('metrics')({ cpu: 15 });
  assert.equal(badgeWrites, 0);
});

test('shell only pulls deferred power modules for power/system views and marks loaded flag', async () => {
  const shellPath = resolveFile('../src/VoltManager/wwwroot/js/sections/overview/shell.js');
  const shellSrc = readFileSync(shellPath, 'utf8');
  const start = shellSrc.indexOf('    const deferredPowerScripts');
  const end = shellSrc.indexOf('    function isHostAvailable');
  const loadStart = shellSrc.indexOf('    function loadScriptOnce(');
  const loadEnd = shellSrc.indexOf('    function needsPowerScripts(') + shellSrc.slice(shellSrc.indexOf('    function needsPowerScripts(')).indexOf('    }') + 5;
  const loads = [];
  const docListeners = new Map();
  const ctx = vm.createContext({
    window: {
      VM_ASSET_URL: p => p,
      VoltSectionLoader: {
        loadModuleOnce: async (p) => { loads.push(p); },
      },
    },
    document: {
      addEventListener(type, fn) { (docListeners.get(type) || docListeners.set(type, []).get(type)).push(fn); },
    },
  });
  vm.runInContext(
    shellSrc.slice(start, shellSrc.indexOf('    const navList')) + '\n' +
    'let pendingPowerScripts = null;\n' +
    shellSrc.slice(loadStart, loadEnd),
    ctx,
    { filename: shellPath },
  );
  assert.equal(ctx.needsPowerScripts('settings'), false);
  assert.equal(ctx.needsPowerScripts('automations'), false);
  assert.equal(ctx.needsPowerScripts('power-plans'), true);
  assert.equal(ctx.needsPowerScripts('system-tools'), true);
  await ctx.ensurePowerScripts();
  assert.equal(loads.length, 4);
  assert.equal(ctx.window.__voltPowerScriptsLoaded, true);
});

test('main layout still contains offscreen work and preserves the overview meter geometry', () => {
  const effectsCss = read('../src/VoltManager/wwwroot/css/layout.css');
  const polishCss = read('../src/VoltManager/wwwroot/css/layout.css');
  const reorgCss = read('../src/VoltManager/wwwroot/css/sections/overview.css');
  assert.match(polishCss, /#main-content\s*\{[^}]*contain:\s*layout\s+style;/);
  assert.match(effectsCss, /content-visibility:\s*hidden/);
  assert.match(reorgCss, /\.vm-meter\s*>\s*span\s*\{[^}]*transform:\s*scaleX\(0\)/);
  assert.doesNotMatch(effectsCss, /\.vm-(?:reorg-view|subview)\.hidden/);
});

test('startup waits for DOMContentLoaded instead of window load', () => {
  const source = read('../src/VoltManager/wwwroot/js/core/router.js');
  assert.match(source, /doc\.readyState !== 'loading'/);
  assert.match(source, /doc\.addEventListener\('DOMContentLoaded'/);
  assert.match(source, /typeof doc\.addEventListener === 'function'/);
});

test('real metric events only paint the active surface, without querying for the visible route', async () => {
  const { metricHarness } = await import('./helpers/main-metric-projection.mjs');
  const h = metricHarness();
  h.metrics({ cpu: 18.6, cpuClock: 2800 }); h.flush();
  assert.equal(h.id('ov-metric-cpu').textContent, '19%');
  assert.equal(h.id('cpu-clock').textContent, '', 'the Hardware clock is off-route');
  h.route('monitoring', 'battery'); h.flush();
  h.metrics({ cpu: 44.6, cpuClock: 4200 }); h.flush();
  assert.equal(h.id('cpu-clock').textContent, '');
  assert.equal(h.id('ov-metric-cpu').textContent, '19%');
  h.route('monitoring', 'hardware'); h.flush();
  assert.equal(h.id('cpu-pct').textContent, '45%');
  assert.equal(h.id('cpu-clock').textContent, '4200 MHz');
  assert.equal(h.stats.routeQueries, 0, 'use router state; do not walk the DOM on every sample');
});

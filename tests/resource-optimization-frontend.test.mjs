import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initOverviewStatus } from '../src/VoltManager/wwwroot/js/sections/overview/status.js';
import { classifyHardwareTier } from '../src/VoltManager/wwwroot/js/core/animation-level.js';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { initPerfGuard } from '../src/VoltManager/wwwroot/js/core/perf-guard.js';
import { installBrowser } from './helpers/browser-env.mjs';

const resolvePath = (rel) => fileURLToPath(new URL(rel, import.meta.url));
const readText = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');
const readBytes = (rel) => readFileSync(new URL(rel, import.meta.url));

const perfGuardJsPath = resolvePath('../src/VoltManager/wwwroot/js/core/perf-guard.js');
const animationLevelJsPath = resolvePath('../src/VoltManager/wwwroot/js/core/animation-level.js');

const effectsCss = readText('../src/VoltManager/wwwroot/css/theme.css');
const redesignCss = readText('../src/VoltManager/wwwroot/css/layout.css');
const themeColorsCss = effectsCss;
const indexHtml = readText('../src/VoltManager/wwwroot/index.html');
const perfGuardJs = readText('../src/VoltManager/wwwroot/js/core/perf-guard.js');
const animationLevelJs = readText('../src/VoltManager/wwwroot/js/core/animation-level.js');
const appJs = readText('../src/VoltManager/wwwroot/js/sections/overview/shell.js');

test('balanced surfaces keep their opaque, blur-free treatment and ring shadows stay off', () => {
  assert.doesNotMatch(redesignCss, /filter:\s*blur\(/);
  const sideNavTag = indexHtml.match(/<nav\s+id="side-nav"[^>]*>/)?.[0] || '';
  assert.doesNotMatch(sideNavTag, /backdrop-blur-/);
  assert.match(sideNavTag, /\bbg-surface-container\b/);
  assert.match(effectsCss, /\.glass-panel,\s*\.glass-modal\s*\{[^}]*background:\s*var\(--vm-card/);
  assert.match(effectsCss, /#cpu-ring,\s*#gpu-ring\s*\{[^}]*filter:\s*none/);
  assert.match(themeColorsCss, /#cpu-ring,\s*#gpu-ring\s*\{[^}]*filter:\s*none/);
});

test('perf-guard.js preserves the hidden lifecycle signal while backgrounded', (t) => {
  const env = installBrowser({ hasWebView: false, timers: false });
  t.after(env.restore);
  const { document } = env;
  document.hidden = true;

  initPerfGuard();
  assert.equal(document.documentElement.dataset.hidden, 'true');

  document.hidden = false;
  document.dispatchEvent({ type: 'visibilitychange' });
  assert.equal(document.documentElement.dataset.hidden, undefined);

  document.hidden = true;
  document.dispatchEvent({ type: 'visibilitychange' });
  assert.equal(document.documentElement.dataset.hidden, 'true');
});

test('perf-guard.js enforces RAM hysteresis and delegates hardware tier classification', (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  const { document } = env;

  installBridge();
  initPerfGuard();

  const classify = classifyHardwareTier;
  assert.equal(classify(4, 2), 'lite');
  assert.equal(classify(7.9, 8), 'lite');
  assert.equal(classify(8, 4), 'balanced');
  assert.equal(classify(8, 2), 'lite');
  assert.equal(classify(16, 4), 'balanced');
  assert.equal(classify(16, 5), 'full');
  assert.equal(classify(32, 8), 'full');
  assert.equal(classify(undefined, 8), 'full');
  assert.equal(classify(16, NaN), 'full');

  const onMetrics = data => env.respond({ event: 'metrics', data });
  onMetrics({ ramPct: 80 });
  assert.notEqual(document.documentElement.dataset.perf, 'lite');
  onMetrics({ ramPct: 90 });
  assert.equal(document.documentElement.dataset.perf, 'lite');
  onMetrics({ ramPct: 80 });
  assert.equal(document.documentElement.dataset.perf, 'lite');
  onMetrics({ ramPct: 70 });
  assert.equal(document.documentElement.dataset.perf, '');
});

test('background intervals stop on document.hidden and restart when visible', () => {
  const docListeners = new Map();
  const cleared = [];
  let nextId = 10;
  const created = [];
  const document = {
    hidden: false,
    getElementById: () => null,
    addEventListener: (t, fn) => docListeners.set(t, fn),
  };
  initOverviewStatus({
    win: {
      MutationObserver: class { observe() {} disconnect() {} },
    },
    api: { ready: true },
    doc: document,
    Host: null,
    raf: () => 1,
    cancelRaf: () => {},
    timers: {
      setInterval: (fn, ms) => { const id = nextId++; created.push({ id, fn, ms }); return id; },
      clearInterval: (id) => { cleared.push(id); },
    },
  });
  assert.equal(created.length, 1);
  assert.equal(created[0].ms, 5000);

  document.hidden = true;
  docListeners.get('visibilitychange')();
  assert.deepEqual(cleared, [10]);

  document.hidden = false;
  docListeners.get('visibilitychange')();
  assert.equal(created.length, 2);

});

test('one visible deadline wake updates remaining minutes; hidden routes and host expiry never dispatch power', () => {
  const scheduledJs = readText('../src/VoltManager/wwwroot/js/sections/automations/scheduled.js');
  const block =
    scheduledJs.slice(scheduledJs.indexOf('    const stopCountdown ='), scheduledJs.indexOf('    function refreshLabels(')) + '\n' +
    scheduledJs.slice(scheduledJs.indexOf("    window.VoltViewLifecycle?.register('schedule-countdown'"), scheduledJs.indexOf('    window.VoltScheduledTab ='));
  const timers = new Map(), listeners = new Map();
  const el = { textContent: '' };
  let lifecycle, now = 0, id = 0;
  const context = {
    known: true, id: () => el, countdownTimer: null, routeVisible: false,
    currentState: { enabled: true, mode: 'relative', executeAt: 125000 },
    Date: { now: () => now }, Intl, I18n: { getLocale: () => 'en-GB' }, t: k => k,
    setTimeout: (fn, delay) => { timers.set(++id, { fn, delay }); return id; },
    clearTimeout: key => timers.delete(key),
    document: { hidden: false, addEventListener: (key, fn) => listeners.set(key, fn),
      removeEventListener: key => listeners.delete(key) },
    window: { VoltViewLifecycle: { register: (_, module) => { lifecycle = module; } }, VoltResourceProfile: { uiVisible: true } }
  };
  vm.runInNewContext(block, context);
  assert.equal(lifecycle.matches({view:'overview', subviews:{}}), false);
  assert.equal(lifecycle.matches({view:'automations', subviews:{automations:'scheduled'}}), true);
  lifecycle.init(); lifecycle.activate();
  assert.match(el.textContent, /3 min/);
  assert.deepEqual([...timers.values()].map(t => t.delay), [5000]);
  now = 5000; [...timers.values()][0].fn();
  assert.match(el.textContent, /2 min/);
  assert.deepEqual([...timers.values()].map(t => t.delay), [60000]);
  context.document.hidden = true; listeners.get('visibilitychange')();
  assert.equal(timers.size, 0);
  now = 9000; context.document.hidden = false; listeners.get('visibilitychange')();
  assert.deepEqual([...timers.values()].map(t => t.delay), [56000]);
  context.window.VoltResourceProfile.uiVisible = false; listeners.get('resourceprofilechange')();
  assert.equal(timers.size, 0);
  now = 125001; context.window.VoltResourceProfile.uiVisible = true; listeners.get('resourceprofilechange')();
  assert.equal(timers.size, 0);
  assert.equal(el.textContent, 'awaitingHost', 'a local deadline is not confirmation from the OS');
  assert.equal(context.currentState.enabled, true);
  lifecycle.deactivate(); lifecycle.dispose();
  assert.equal(listeners.size, 0);
});

test('i18n loads only core catalogs in widget mode without loading dashboard sections', async () => {
  const widgetCatalogs = await loadSurfaceCatalogs('en', 'widget');
  assert.deepEqual(Object.keys(widgetCatalogs), ['core']);

  const widgetApi = createI18n({
    surface: 'widget',
    load: loadSurfaceCatalogs,
    view: { addEventListener() {} },
    doc: { documentElement: { lang: '' }, querySelectorAll: () => [], addEventListener() {}, dispatchEvent() {} },
    storage: { getItem: () => 'en', setItem() {} },
    Event: class {},
  });
  await widgetApi.ready;
  assert.ok(widgetApi.t('widget_usage') && widgetApi.t('widget_usage') !== 'widget_usage');

  const appCatalogs = await loadSurfaceCatalogs('en', 'dashboard');
  assert.ok(Object.keys(appCatalogs).length > 1);
  assert.ok(Object.hasOwn(appCatalogs, 'power'));
});

test('PNG logos are downscaled to 96x96 RGBA and WOFF2 font is subsetted', () => {
  for (const name of ['project_logo.png', 'sponsor_logo.png']) {
    const buf = readBytes(`../src/VoltManager/wwwroot/images/${name}`);
    assert.equal(buf.subarray(0, 8).toString('hex'), '89504e470d0a1a0a', `${name} PNG header`);
    assert.equal(buf.subarray(12, 16).toString('ascii'), 'IHDR', `${name} IHDR chunk`);
    assert.equal(buf.readUInt32BE(16), 96, `${name} width`);
    assert.equal(buf.readUInt32BE(20), 96, `${name} height`);
    assert.equal(buf[25], 6, `${name} RGBA colorType`);
    assert.ok(buf.length < 15 * 1024, `${name} should be compact (<15KB), got ${buf.length}`);
  }

  const woff2 = readBytes('../src/VoltManager/wwwroot/vendor/fonts/material-symbols-outlined.woff2');
  assert.equal(woff2.subarray(0, 4).toString('ascii'), 'wOF2');
  assert.ok(woff2.length < 60 * 1024, `subsetted woff2 should be <60KB, got ${woff2.length}`);
});

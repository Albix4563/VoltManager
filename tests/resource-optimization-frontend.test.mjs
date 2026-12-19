import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const resolvePath = (rel) => fileURLToPath(new URL(rel, import.meta.url));
const readText = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');
const readBytes = (rel) => readFileSync(new URL(rel, import.meta.url));

const perfGuardJsPath = resolvePath('../src/VoltManager/wwwroot/js/perf-guard.js');
const statusJsPath = resolvePath('../src/VoltManager/wwwroot/js/ui-reorganization.status.js');
const i18nJsPath = resolvePath('../src/VoltManager/wwwroot/js/i18n.js');

const effectsCss = readText('../src/VoltManager/wwwroot/css/effects.css');
const redesignCss = readText('../src/VoltManager/wwwroot/css/redesign.css');
const themeColorsCss = readText('../src/VoltManager/wwwroot/css/theme-colors.css');
const indexHtml = readText('../src/VoltManager/wwwroot/index.html');
const perfGuardJs = readText('../src/VoltManager/wwwroot/js/perf-guard.js');
const statusJs = readText('../src/VoltManager/wwwroot/js/ui-reorganization.status.js');
const appJs = readText('../src/VoltManager/wwwroot/js/app.js');
const i18nCatalogsJs = readText('../src/VoltManager/wwwroot/js/i18n.catalogs.js');
const i18nJs = readText('../src/VoltManager/wwwroot/js/i18n.js');

test('balanced surfaces keep their opaque, blur-free treatment and ring shadows stay off', () => {
  assert.doesNotMatch(redesignCss, /filter:\s*blur\(/);
  const sideNavTag = indexHtml.match(/<nav\s+id="side-nav"[^>]*>/)?.[0] || '';
  assert.doesNotMatch(sideNavTag, /backdrop-blur-/);
  assert.match(sideNavTag, /\bbg-surface-container\b/);
  assert.match(effectsCss, /\.glass-panel,\s*\.glass-modal\s*\{[^}]*background:\s*var\(--vm-card/);
  assert.match(effectsCss, /\.vm-search-overlay[^{]*\{[^}]*backdrop-filter:\s*none/);
  assert.match(effectsCss, /#cpu-ring,\s*#gpu-ring\s*\{[^}]*filter:\s*none/);
  assert.match(themeColorsCss, /#cpu-ring,\s*#gpu-ring\s*\{[^}]*filter:\s*none/);
});

test('perf-guard.js preserves the hidden lifecycle signal while backgrounded', () => {
  const docListeners = new Map();
  const document = {
    hidden: true,
    documentElement: { dataset: {} },
    addEventListener: (t, fn) => docListeners.set(t, fn),
    dispatchEvent() {},
  };
  const window = {};

  vm.runInNewContext(perfGuardJs, { window, document, console, CustomEvent: class {} }, { filename: perfGuardJsPath });
  assert.equal(document.documentElement.dataset.hidden, 'true');

  document.hidden = false;
  docListeners.get('visibilitychange')();
  assert.equal(document.documentElement.dataset.hidden, undefined);

  document.hidden = true;
  docListeners.get('visibilitychange')();
  assert.equal(document.documentElement.dataset.hidden, 'true');
});

test('background intervals stop on document.hidden and restart when visible', () => {
  const docListeners = new Map();
  const cleared = [];
  let nextId = 10;
  const created = [];
  const context = {
    VoltUiReorg: { ready: true },
    document: {
      hidden: false,
      getElementById: () => null,
      addEventListener: (t, fn) => docListeners.set(t, fn),
    },
    MutationObserver: class { observe() {} },
    requestAnimationFrame: () => 1,
    setInterval: (fn, ms) => { const id = nextId++; created.push({ id, fn, ms }); return id; },
    clearInterval: (id) => { cleared.push(id); },
  };
  context.window = context;

  vm.runInNewContext(statusJs, context, { filename: statusJsPath });
  assert.equal(created.length, 1);
  assert.equal(created[0].ms, 5000);

  context.document.hidden = true;
  docListeners.get('visibilitychange')();
  assert.deepEqual(cleared, [10]);

  context.document.hidden = false;
  docListeners.get('visibilitychange')();
  assert.equal(created.length, 2);

});

test('one visible deadline wake updates remaining minutes; hidden routes and host expiry never dispatch power', () => {
  const block = appJs.slice(appJs.indexOf('    function stopScheduleCountdownTimer('),
    appJs.indexOf('    function renderSchedule('));
  const timers = new Map(), listeners = new Map();
  const el = { textContent: '' };
  let lifecycle, now = 0, id = 0;
  const context = {
    scheduleKnown: true, scheduleId: () => el, scheduleCountdownTimer: null, scheduleRouteVisible: false,
    currentScheduleState: { enabled: true, mode: 'relative', executeAt: 125000 },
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
  assert.equal(context.currentScheduleState.enabled, true);
  lifecycle.deactivate(); lifecycle.dispose();
  assert.equal(listeners.size, 0);
});

test('i18n.js prunes non-core namespaces in widget mode without affecting full app mode', () => {
  const runI18n = (hasWidgetRoot) => {
    const window = { addEventListener() {} };
    const document = {
      documentElement: { lang: '' },
      getElementById: (id) => (hasWidgetRoot && id === 'widget-root' ? {} : null),
      querySelectorAll: () => [],
      addEventListener() {},
      dispatchEvent() {},
    };
    const ctx = vm.createContext({
      window,
      document,
      localStorage: { getItem: () => 'en', setItem() {} },
      CustomEvent: class {},
      Intl,
      console,
    });
    vm.runInNewContext(i18nCatalogsJs, ctx);
    vm.runInNewContext(i18nJs, ctx, { filename: i18nJsPath });
    return {
      namespaces: Object.keys(ctx.window.VoltI18nCatalogs.namespaces),
      title: ctx.window.I18n.t('app_title'),
    };
  };

  const widgetRes = runI18n(true);
  assert.deepEqual(widgetRes.namespaces, ['core']);
  assert.ok(widgetRes.title && widgetRes.title !== 'app_title');

  const appRes = runI18n(false);
  assert.ok(appRes.namespaces.length > 1);
  assert.ok(appRes.namespaces.includes('power'));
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

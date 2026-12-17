import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const resolvePath = (rel) => fileURLToPath(new URL(rel, import.meta.url));
const readText = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');
const readBytes = (rel) => readFileSync(new URL(rel, import.meta.url));

const effectsJsPath = resolvePath('../src/VoltManager/wwwroot/js/effects.js');
const perfGuardJsPath = resolvePath('../src/VoltManager/wwwroot/js/perf-guard.js');
const statusJsPath = resolvePath('../src/VoltManager/wwwroot/js/ui-reorganization.status.js');
const i18nJsPath = resolvePath('../src/VoltManager/wwwroot/js/i18n.js');

const effectsCss = readText('../src/VoltManager/wwwroot/css/plancia.css');
const redesignCss = readText('../src/VoltManager/wwwroot/css/redesign.css');
const themeColorsCss = readText('../src/VoltManager/wwwroot/css/theme-colors.css');
const indexHtml = readText('../src/VoltManager/wwwroot/index.html');
const effectsJs = readText('../src/VoltManager/wwwroot/js/effects.js');
const perfGuardJs = readText('../src/VoltManager/wwwroot/js/perf-guard.js');
const statusJs = readText('../src/VoltManager/wwwroot/js/ui-reorganization.status.js');
const appJs = readText('../src/VoltManager/wwwroot/js/app.js');
const i18nCatalogsJs = readText('../src/VoltManager/wwwroot/js/i18n.catalogs.js');
const i18nJs = readText('../src/VoltManager/wwwroot/js/i18n.js');

test('Plancia is a static vector with no aurora, blur sampling or continuous render loop', () => {
  assert.doesNotMatch(indexHtml,/vm-aurora|backdrop-blur/);
  assert.match(effectsCss,/backdrop-filter:\s*none\s*!important/);
  assert.doesNotMatch(effectsCss,/@keyframes|will-change|blur\(/);
  assert.doesNotMatch(effectsJs,/requestAnimationFrame|setInterval|setTimeout|MutationObserver/);
});

test('perf-guard.js syncs data-hidden with no decorative render loop to stop', () => {
  const docListeners = new Map();
  let stopCalls = 0;
  const document = {
    hidden: true,
    documentElement: { dataset: {} },
    addEventListener: (t, fn) => docListeners.set(t, fn),
    dispatchEvent() {},
  };
  const window = { VoltFx: { stopMotion: () => { stopCalls++; } } };

  vm.runInNewContext(perfGuardJs, { window, document, console, CustomEvent: class {} }, { filename: perfGuardJsPath });
  assert.equal(document.documentElement.dataset.hidden, 'true');
  assert.equal(stopCalls, 0);

  document.hidden = false;
  docListeners.get('visibilitychange')();
  assert.equal(document.documentElement.dataset.hidden, undefined);

  document.hidden = true;
  docListeners.get('visibilitychange')();
  assert.equal(document.documentElement.dataset.hidden, 'true');
  assert.equal(stopCalls, 0);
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
  assert.equal(created.length, 0, 'overview does not poll without a state change');

  context.document.hidden = true;
  docListeners.get('visibilitychange')();
  assert.deepEqual(cleared, []);

  context.document.hidden = false;
  docListeners.get('visibilitychange')();
  assert.equal(created.length, 0);

  // app.js scheduleCountdownTimer pause/resume wiring
  assert.match(appJs, /function stopScheduleCountdownTimer\(\)[\s\S]*clearInterval\(scheduleCountdownTimer\)/);
  assert.match(appJs, /function startScheduleCountdownTimer\(\)[\s\S]*setInterval\(scheduleCountdownTick,\s*1000\)/);
  assert.match(appJs, /addEventListener\('visibilitychange'[\s\S]*stopScheduleCountdownTimer\(\)[\s\S]*startScheduleCountdownTimer\(\)/);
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

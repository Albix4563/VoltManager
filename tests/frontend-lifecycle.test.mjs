import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createLifecycle, installLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { setResourceProfile } from '../src/VoltManager/wwwroot/js/core/state.js';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';

const advanced = [
  readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/power-plans/timeouts.js', import.meta.url), 'utf8'),
  readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/power-plans/advanced-params.js', import.meta.url), 'utf8'),
].join('\n');
const reorgRouter = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/core/router.js', import.meta.url),
  'utf8'
);
const dashboard = [
  readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/monitoring/processes.js', import.meta.url), 'utf8'),
  readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/monitoring/battery.js', import.meta.url), 'utf8'),
].join('\n');
const settings = [
  readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/settings/core.js', import.meta.url), 'utf8'),
  readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/settings/appearance-settings.js', import.meta.url), 'utf8'),
].join('\n');
const indexHtml = readFileSync(
  new URL('../src/VoltManager/wwwroot/index.html', import.meta.url),
  'utf8'
);

function loadLifecycle() {
  return { lifecycle: createLifecycle(null) };
}

test('view lifecycle initializes once and does not duplicate activation for the same route', () => {
  const { lifecycle } = loadLifecycle();
  const calls = [];
  lifecycle.register('history', {
    matches: route => route.view === 'power-plans' && route.subviews['power-plans'] === 'history',
    init: () => calls.push('init'),
    activate: () => calls.push('activate'),
    deactivate: () => calls.push('deactivate'),
    dispose: () => calls.push('dispose'),
  });

  lifecycle.transition({ view: 'power-plans', subviews: { 'power-plans': 'history' } });
  lifecycle.transition({ view: 'power-plans', subviews: { 'power-plans': 'history' } });

  assert.deepEqual(calls, ['init', 'activate']);
});

test('view lifecycle deactivates the old module before activating the new route owner', () => {
  const { lifecycle } = loadLifecycle();
  const calls = [];
  lifecycle.register('history', {
    matches: route => route.subviews['power-plans'] === 'history',
    init() {},
    activate: () => calls.push('history:on'),
    deactivate: () => calls.push('history:off'),
  });
  lifecycle.register('advanced', {
    matches: route => route.subviews['power-plans'] === 'advanced',
    init() {},
    activate: () => calls.push('advanced:on'),
    deactivate: () => calls.push('advanced:off'),
  });

  lifecycle.transition({ view: 'power-plans', subviews: { 'power-plans': 'history' } });
  lifecycle.transition({ view: 'power-plans', subviews: { 'power-plans': 'advanced' } });

  assert.deepEqual(calls, ['history:on', 'history:off', 'advanced:on']);
});

test('disposing the lifecycle releases every initialized module exactly once', () => {
  const { lifecycle } = loadLifecycle();
  let disposals = 0;
  lifecycle.register('tools', {
    matches: () => true,
    init() {},
    activate() {},
    deactivate() {},
    dispose: () => { disposals += 1; },
  });

  lifecycle.transition({ view: 'system-tools', subviews: {} });
  lifecycle.dispose();
  lifecycle.dispose();

  assert.equal(disposals, 1);
});

test('advanced lazy views are lifecycle-owned instead of route-event owned', async (t) => {
  const env = installBrowser();
  t.after(env.restore);
  installBridge();
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {}, power: {} }) });
  await i18n.ready;
  const lifecycle = installLifecycle();
  lifecycle.reset();
  t.after(() => lifecycle.dispose());
  const advMount = env.document.registerId(new FakeNode({ id: 'vm-power-advanced' }));
  let advHtml = '';
  Object.defineProperty(advMount, 'innerHTML', { get: () => advHtml, set: v => { advHtml = v; } });
  advMount.insertAdjacentHTML = (_pos, html) => { advHtml += html; };
  const timeoutMount = env.document.registerId(new FakeNode({ id: 'power-timeouts-mount' }));
  let timeoutHtml = '';
  Object.defineProperty(timeoutMount, 'innerHTML', { get: () => timeoutHtml, set: v => { timeoutHtml = v; } });

  const { initTimeouts } = await import('../src/VoltManager/wwwroot/js/sections/power-plans/timeouts.js?case=lc');
  const { initAdvancedParams } = await import('../src/VoltManager/wwwroot/js/sections/power-plans/advanced-params.js?case=lc');
  initTimeouts();
  initAdvancedParams();

  // Route events alone do not mount; lifecycle transitions do.
  env.document.dispatchEvent({ type: 'viewchange' });
  env.document.dispatchEvent({ type: 'voltuiviewchanged' });
  env.document.dispatchEvent({ type: 'voltuisubviewchanged' });
  assert.equal(advHtml, '');
  assert.equal(timeoutHtml, '');

  lifecycle.transition({ view: 'power-plans', subviews: { 'power-plans': 'source' }, detail: 'screen' });
  assert.match(timeoutHtml, /id="power-timeout-panel"/);
  assert.equal(advHtml, '');

  lifecycle.transition({ view: 'power-plans', subviews: { 'power-plans': 'advanced' }, detail: 'params' });
  assert.match(advHtml, /id="adv-panel"/);

  assert.doesNotMatch(advanced, /addEventListener\('viewchange'/);
  assert.doesNotMatch(advanced, /addEventListener\('voltuiviewchanged'/);
  assert.doesNotMatch(advanced, /addEventListener\('voltuisubviewchanged'/);
  assert.doesNotMatch(reorgRouter, /activateLegacyPowerPanel\('advanced'\)/);
  assert.doesNotMatch(reorgRouter, /move\(\$\('advanced-params-mount'\), \$\('vm-power-advanced'\)\)/);
});

test('dashboard polling is route-owned and does not subscribe to parallel routing events', async (t) => {
  const env = installBrowser();
  t.after(env.restore);
  installBridge();
  setResourceProfile({ uiVisible: true, allowProcessPolling: true, processPollingIntervalMs: 3000 });
  env.window.VoltSystemInfo = { hasBattery: true };
  const processesList = env.document.registerId(new FakeNode({ id: 'processes-list' }));
  processesList.closest = () => null;
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {} }) });
  await i18n.ready;
  const lifecycle = installLifecycle();
  lifecycle.reset();
  t.after(() => lifecycle.dispose());

  const { initProcesses } = await import('../src/VoltManager/wwwroot/js/sections/monitoring/processes.js?case=lc');
  const { initBattery } = await import('../src/VoltManager/wwwroot/js/sections/monitoring/battery.js?case=lc');
  initProcesses();
  initBattery();

  const count = method => env.sent.filter(m => m.method === method).length;
  const fireAllTimers = () => {
    for (const [id, timer] of [...env.timers]) {
      if (!timer.interval) env.timers.delete(id);
      timer.handler();
    }
  };
  const answerPending = method => {
    for (const req of env.sent.filter(m => m.method === method)) {
      env.respond({ id: req.id, ok: true, result: method === 'getBatteryPower' ? {} : [] });
    }
  };

  // Off-route transitions never poll processes or battery power.
  lifecycle.transition({ view: 'overview', subviews: {} });
  assert.equal(count('getTopProcesses'), 0);
  assert.equal(count('getBatteryPower'), 0);

  lifecycle.transition({ view: 'monitoring', subviews: { monitoring: 'processes' } });
  const procCountActive = count('getTopProcesses');
  assert.ok(procCountActive >= 1);
  answerPending('getTopProcesses');
  await new Promise(resolve => setImmediate(resolve));

  lifecycle.transition({ view: 'monitoring', subviews: { monitoring: 'battery' } });
  const batPowerActive = count('getBatteryPower');
  const batHistActive = count('getBatteryHistory');
  assert.ok(batPowerActive >= 1);
  assert.ok(batHistActive >= 1);
  answerPending('getBatteryPower');
  answerPending('getBatteryHistory');
  await new Promise(resolve => setImmediate(resolve));

  // After leaving both routes, advancing past the poll cache window and firing timers must not poll.
  lifecycle.transition({ view: 'overview', subviews: {} });
  env.setNow(10000);
  fireAllTimers();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(count('getTopProcesses'), procCountActive, 'processes polling must stop off-route');
  assert.equal(count('getBatteryPower'), batPowerActive, 'battery power polling must stop off-route');
  assert.equal(count('getBatteryHistory'), batHistActive, 'battery history polling must stop off-route');

  assert.doesNotMatch(dashboard, /\['viewchange', 'voltuiviewchanged', 'voltuisubviewchanged', 'voltuiready'\]/);
});

test('settings preferences and maintenance tools have one lifecycle owner with cleanup', async (t) => {
  const env = installBrowser();
  t.after(env.restore);
  installBridge();
  const lifecycle = installLifecycle();
  lifecycle.reset();

  const controls = [
    ['pref-autostart', 'setStartWithWindows'],
    ['pref-start-maximized', 'setStartMaximized'],
    ['pref-tray', 'setCloseToTray'],
    ['btn-export-settings', 'exportSettings'],
    ['btn-import-settings', 'importSettings'],
    ['btn-export-diagnostics', 'exportDiagnostics'],
    ['btn-open-logs', 'openLogFolder'],
  ];
  const nodes = new Map();
  for (const [id] of controls) {
    nodes.set(id, env.document.registerId(new FakeNode({ id })));
  }

  const { initPreferencesTools } = await import('../src/VoltManager/wwwroot/js/sections/settings/preferences-tools.js?case=lc');
  initPreferencesTools();
  lifecycle.transition({ view: 'settings', subviews: {} });

  for (const [id, method] of controls) {
    nodes.get(id).dispatchEvent({ type: 'click', target: nodes.get(id) });
    assert.ok(env.sent.some(m => m.method === method), `expected Host.call('${method}') on #${id} click`);
  }

  const countBeforeDispose = env.sent.length;
  lifecycle.dispose();
  for (const [id] of controls) {
    nodes.get(id).dispatchEvent({ type: 'click', target: nodes.get(id) });
  }
  assert.equal(env.sent.length, countBeforeDispose, 'disposed lifecycle must remove click listeners');

  assert.doesNotMatch(settings, /getElementById\('pref-autostart'\)\?\.addEventListener/);
  assert.doesNotMatch(settings, /getElementById\('btn-export-settings'\)\?\.addEventListener/);
});

test('power feature styles are owned by one stylesheet instead of runtime injection', () => {
  const power = readFileSync(
    new URL('../src/VoltManager/wwwroot/js/sections/automations/rules.js', import.meta.url),
    'utf8'
  );
  assert.match(indexHtml, /css\/sections\/power-plans\.css/);
  assert.doesNotMatch(power, /power-feature-styles/);
  assert.doesNotMatch(power, /style\.textContent\s*=/);
});

test('extracted power features declare lifecycle ownership and release subscriptions', async (t) => {
  const env = installBrowser();
  t.after(env.restore);
  installBridge();
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {}, power: {} }) });
  await i18n.ready;
  const lifecycle = installLifecycle();
  lifecycle.reset();

  const { initSettingsStore } = await import('../src/VoltManager/wwwroot/js/sections/settings/settings-recovery.js');
  const { loadSettings } = await import('../src/VoltManager/wwwroot/js/shared/settings-store.js');
  initSettingsStore();
  const reading = loadSettings();
  const req = env.sent.find(m => m.method === 'getSettings');
  env.respond({ id: req.id, ok: true, result: { settings: { masterAutomationEnabled: true, rules: [], language: 'en' } } });
  await reading;

  let appSaves = 0;
  let detSaves = 0;
  const appSettings = { appPowerProfiles: { enabled: true, rules: [] } };
  const detSettings = { heavyAppDetection: { enabled: true, targetPlan: 'performance', rules: [] } };
  const core = {
    planIds: ['powerSaver', 'balanced', 'performance'],
    tt: k => k,
    lifecycle,
    setToggle(el, on) { if (el) { el.dataset.on = on ? 'true' : 'false'; el.setAttribute?.('aria-checked', on ? 'true' : 'false'); } },
    optionHtml: () => '',
    refreshPowerLabels() {},
    checkBatteryPresence() {},
    scheduleSave() { appSaves += 1; },
    appNameFromPath: p => p,
    saveNow: async () => { detSaves += 1; return true; },
    runGamingEdit: fn => fn(),
  };

  // DOM nodes for all four modules
  for (const id of [
    'app-profile-state-badge', 'app-profile-state-label', 'app-profile-count',
    'heavy-app-state-badge', 'heavy-app-state-label', 'heavy-app-count', 'heavy-app-list', 'heavy-last-scan',
  ]) {
    env.document.registerId(new FakeNode({ id }));
  }
  const keepMount = env.document.registerId(new FakeNode({ id: 'vm-keep-awake' }));
  let keepHtml = '';
  Object.defineProperty(keepMount, 'innerHTML', {
    get: () => keepHtml,
    set: v => {
      keepHtml = v;
      for (const [, id] of v.matchAll(/\bid="([^"]+)"/g)) {
        env.document.registerId(new FakeNode({ id }));
      }
    },
  });
  const historyShell = env.document.registerId(new FakeNode({ id: 'plan-history-shell' }));

  const { createAppProfiles } = await import('../src/VoltManager/wwwroot/js/sections/automations/app-profiles.js?case=lc');
  const { createDetection } = await import('../src/VoltManager/wwwroot/js/sections/automations/detection.js?case=lc');
  const { createKeepAwake } = await import('../src/VoltManager/wwwroot/js/sections/power-plans/keep-awake.js?case=lc');
  const { initPlanHistory, planHistoryState } = await import('../src/VoltManager/wwwroot/js/sections/power-plans/history.js?case=lc');

  const appProfiles = createAppProfiles(core);
  const detection = createDetection(core);
  const keepAwake = createKeepAwake(core);
  initPlanHistory();

  appProfiles.load(appSettings);
  detection.load(detSettings);

  // --- 1. app-power-profiles ---
  lifecycle.transition({ view: 'automations', subviews: { automations: 'profiles' } });
  const appLabel = env.document.getElementById('app-profile-state-label');
  env.respond({ event: 'appPowerProfileActivityChanged', data: { active: true, profileName: 'IDE' } });
  const appLabelAfterActive = appLabel.textContent;
  assert.notEqual(appLabelAfterActive, '');
  env.document.dispatchEvent({ type: 'click', target: { closest: sel => sel === '#pref-app-profile-main' ? {} : null } });
  assert.equal(appSettings.appPowerProfiles.enabled, false);
  assert.equal(appSaves, 1);

  // --- 2. heavy-app-detection ---
  lifecycle.transition({ view: 'automations', subviews: { automations: 'gaming' } });
  const heavyLabel = env.document.getElementById('heavy-app-state-label');
  env.respond({ event: 'heavyAppActivityChanged', data: { active: true, matchedName: 'Game' } });
  const heavyLabelAfterActive = heavyLabel.textContent;
  assert.notEqual(heavyLabelAfterActive, '');
  env.document.dispatchEvent({ type: 'click', target: { closest: sel => sel.includes('#pref-heavy-main') ? { id: 'pref-heavy-main' } : null } });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(detSettings.heavyAppDetection.enabled, false);
  assert.equal(detSaves, 1);

  // --- 3. keep-awake ---
  lifecycle.transition({ view: 'power-plans', subviews: { 'power-plans': 'keep-awake' } });
  const keepToggle = env.document.getElementById('toggle-keep-awake-toggle');
  env.respond({ event: 'keepAwakeChanged', data: { enabled: false, applied: false, autoDisableOnBattery: false, maxMinutes: 0 } });
  assert.equal(keepToggle.getAttribute('aria-checked'), 'false');
  keepToggle.dispatchEvent({ type: 'click', target: keepToggle });
  const keepWritesActive = env.sent.filter(m => m.method === 'setKeepAwake').length;
  assert.equal(keepWritesActive, 1);
  const keepReq = env.sent.find(m => m.method === 'setKeepAwake');
  env.respond({ id: keepReq.id, ok: true, result: { enabled: true, applied: true, autoDisableOnBattery: false, maxMinutes: 0 } });
  await new Promise(resolve => setImmediate(resolve));

  // --- 4. plan-history ---
  lifecycle.transition({ view: 'power-plans', subviews: { 'power-plans': 'active' } });
  const histReqBefore = env.sent.filter(m => m.method === 'getPlanHistory').length;
  assert.ok(histReqBefore >= 1);
  historyShell.dispatchEvent({ type: 'click', target: { closest: sel => sel === '.plan-history-filter' ? { dataset: { filter: 'manual' } } : null } });
  assert.equal(planHistoryState.filter, 'manual');

  // Deactivate and dispose all four modules
  lifecycle.transition({ view: 'overview', subviews: {} });
  lifecycle.dispose();

  // After dispose: host events and DOM clicks must have NO effect.
  appLabel.textContent = 'sentinel-app';
  env.respond({ event: 'appPowerProfileActivityChanged', data: { active: false } });
  assert.equal(appLabel.textContent, 'sentinel-app', 'app-profiles host listener must be released');
  env.document.dispatchEvent({ type: 'click', target: { closest: sel => sel === '#pref-app-profile-main' ? {} : null } });
  assert.equal(appSettings.appPowerProfiles.enabled, false, 'app-profiles DOM click must be released');
  assert.equal(appSaves, 1);

  heavyLabel.textContent = 'sentinel-heavy';
  env.respond({ event: 'heavyAppActivityChanged', data: { active: false } });
  assert.equal(heavyLabel.textContent, 'sentinel-heavy', 'detection host listener must be released');
  env.document.dispatchEvent({ type: 'click', target: { closest: sel => sel.includes('#pref-heavy-main') ? { id: 'pref-heavy-main' } : null } });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(detSettings.heavyAppDetection.enabled, false, 'detection DOM click must be released');
  assert.equal(detSaves, 1);

  keepToggle.setAttribute('aria-checked', 'sentinel');
  env.respond({ event: 'keepAwakeChanged', data: { enabled: true, applied: true } });
  assert.equal(keepToggle.getAttribute('aria-checked'), 'sentinel', 'keep-awake host listener must be released');
  keepToggle.dispatchEvent({ type: 'click', target: keepToggle });
  assert.equal(env.sent.filter(m => m.method === 'setKeepAwake').length, keepWritesActive, 'keep-awake DOM click must be released');

  planHistoryState.dirty = false;
  const histReqAfterDispose = env.sent.filter(m => m.method === 'getPlanHistory').length;
  env.respond({ event: 'planHistoryChanged', data: { revision: 99 } });
  assert.equal(planHistoryState.dirty, false, 'plan-history host listener must be released');
  assert.equal(env.sent.filter(m => m.method === 'getPlanHistory').length, histReqAfterDispose);
  historyShell.dispatchEvent({ type: 'click', target: { closest: sel => sel === '.plan-history-filter' ? { dataset: { filter: 'auto' } } : null } });
  assert.equal(planHistoryState.filter, 'manual', 'plan-history DOM click must be released');
});

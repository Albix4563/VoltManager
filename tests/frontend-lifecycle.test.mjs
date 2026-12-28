import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';

const advanced = [
  readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/power-plans/timeouts.js', import.meta.url), 'utf8'),
  readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/power-plans/advanced-params.js', import.meta.url), 'utf8'),
  readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/system-tools/memory.js', import.meta.url), 'utf8'),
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
const settingsPreferencesTools = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/sections/settings/preferences-tools.js', import.meta.url),
  'utf8'
);
const indexHtml = readFileSync(
  new URL('../src/VoltManager/wwwroot/index.html', import.meta.url),
  'utf8'
);
const powerModules = [
  ['sections/automations/app-profiles.js', 'app-power-profiles'],
  ['sections/automations/detection.js', 'heavy-app-detection'],
  ['sections/power-plans/keep-awake.js', 'keep-awake'],
  ['sections/automations/protections.js', 'power-protections'],
  ['sections/power-plans/history.js', 'plan-history'],
].map(([file, id]) => [
  readFileSync(new URL(`../src/VoltManager/wwwroot/js/${file}`, import.meta.url), 'utf8'),
  id,
]);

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

test('advanced and read-only RAM lazy views are lifecycle-owned instead of route-event owned', () => {
  assert.match(advanced, /const CONSUMER_ID = 'advanced-parameters'/);
  assert.match(advanced, /VoltViewLifecycle\.register\((?:'advanced-parameters'|CONSUMER_ID)/);
  assert.match(advanced, /VoltViewLifecycle\.register\('memory-status'/);
  assert.match(advanced, /const CONSUMER_ID = 'power-timeouts'/);
  assert.match(advanced, /VoltViewLifecycle\.register\((?:'power-timeouts'|CONSUMER_ID)/);
  assert.match(advanced, /(?:document\.getElementById|byId)\('vm-power-advanced'\) \|\| (?:document\.getElementById|byId)\('advanced-params-mount'\)/);
  assert.match(advanced, /(?:document\.getElementById|byId)\('vm-system-memory'\) \|\| (?:document\.getElementById|byId)\('ram-status-mount'\)/);
  // The actual 5 s cadence, single owner and pause/resume are exercised in memory-panel-lifecycle.test.mjs.
  assert.doesNotMatch(advanced, /addEventListener\('viewchange'/);
  assert.doesNotMatch(advanced, /addEventListener\('voltuiviewchanged'/);
  assert.doesNotMatch(advanced, /addEventListener\('voltuisubviewchanged'/);
  assert.doesNotMatch(reorgRouter, /activateLegacyPowerPanel\('advanced'\)/);
  assert.doesNotMatch(reorgRouter, /activateLegacyPowerPanel\('ram'\)/);
  assert.doesNotMatch(reorgRouter, /move\(\$\('advanced-params-mount'\), \$\('vm-power-advanced'\)\)/);
  assert.doesNotMatch(reorgRouter, /move\(\$\('ram-status-mount'\), \$\('vm-system-memory'\)\)/);
});

test('dashboard polling is route-owned and does not subscribe to parallel routing events', () => {
  assert.match(dashboard, /VoltViewLifecycle\.register\('dashboard-processes'/);
  assert.match(dashboard, /VoltViewLifecycle\.register\('dashboard-battery'/);
  assert.doesNotMatch(dashboard, /\['viewchange', 'voltuiviewchanged', 'voltuisubviewchanged', 'voltuiready'\]/);
  assert.match(dashboard, /if \(!processRouteActive[^;]*\)\s*return;/);
  assert.match(dashboard, /if \(!batteryRouteActive[^;]*\)\s*return;/);
});

test('settings preferences and maintenance tools have one lifecycle owner with cleanup', () => {
  assert.match(settingsPreferencesTools, /VoltViewLifecycle\.register\('settings-preferences-tools'/);
  assert.match(settingsPreferencesTools, /removeEventListener\(type, handler, options\)/);
  for (const method of ['setStartWithWindows', 'setStartMaximized', 'setCloseToTray', 'exportSettings', 'importSettings', 'exportDiagnostics', 'openLogFolder']) {
    assert.match(settingsPreferencesTools, new RegExp(`Host\\.call\\('${method}'`));
  }
  assert.doesNotMatch(settings, /getElementById\('pref-autostart'\)\?\.addEventListener/);
  assert.doesNotMatch(settings, /getElementById\('btn-export-settings'\)\?\.addEventListener/);
  const mainJs = readFileSync(
    new URL('../src/VoltManager/wwwroot/js/main.js', import.meta.url),
    'utf8'
  );
  assert.ok(mainJs.indexOf('js/sections/settings/core.js') >= 0);
  assert.ok(mainJs.indexOf('js/sections/settings/core.js') < mainJs.indexOf('js/sections/settings/preferences-tools.js'));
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

test('extracted power features declare lifecycle ownership and release subscriptions', () => {
  for (const [moduleSource, id] of powerModules) {
    assert.match(moduleSource, new RegExp(`register\\('${id}'`));
    assert.match(moduleSource, /matches\(route\)/);
    assert.match(moduleSource, /deactivate/);
    assert.match(moduleSource, /dispose/);
  }
  for (const [moduleSource] of powerModules.slice(0, 4)) {
    assert.match(moduleSource, /disposeListeners\(\)/);
  }
  assert.match(powerModules[4][0], /planHistoryUnsubscribe\(\)/);
});

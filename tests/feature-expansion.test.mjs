import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { capturedGesture, normalizeGlobalHotkeys, mountGlobalHotkeysUi } from '../src/VoltManager/wwwroot/js/sections/settings/hotkeys.js';

function source(path) {
  return readFileSync(new URL('../' + path, import.meta.url), 'utf8');
}

const html = source('src/VoltManager/wwwroot/index.html');
const dashboard = source('src/VoltManager/wwwroot/js/sections/monitoring/battery.js') + '\n' +
  source('src/VoltManager/wwwroot/js/sections/power-plans/active-plan.js');
const power = source('src/VoltManager/wwwroot/js/sections/automations/rules.js');
const appProfiles = source('src/VoltManager/wwwroot/js/sections/automations/app-profiles.js');
const settings = [
  source('src/VoltManager/wwwroot/js/sections/settings/appearance-settings.js'),
  source('src/VoltManager/wwwroot/js/sections/settings/hotkeys.js'),
  source('src/VoltManager/wwwroot/js/sections/settings/updates-section.js'),
].join('\n');
const app = source('src/VoltManager/wwwroot/js/sections/automations/scheduled.js');
const hostBridge = source('src/VoltManager/WebView/HostBridge.cs');
const energyRpcHandler = source('src/VoltManager/Features/Power/ScheduledPowerRpcHandler.cs');
const bridgeHandlerFactory = source('src/VoltManager/WebView/BridgeHandlerFactory.Services.cs');

test('advanced battery history exposes range, metrics and CSV export', () => {
  assert.match(html, /data-hours="6"/);
  assert.match(html, /data-hours="24"/);
  assert.match(html, /data-hours="48"/);
  assert.match(html, /battery-history-watt-line/);
  assert.doesNotMatch(html, /battery-history-temp-line/);
  assert.match(html, /battery-history-source-strip/);
  assert.match(dashboard, /Host\.call\('getBatteryHistory', \{ hours \}\)/);
  assert.match(dashboard, /Host\.call\('exportBatteryHistory'\)/);
});

test('power-plan reason and low-battery threshold are wired end to end in the UI', () => {
  assert.match(html, /id="active-plan-reason-text"/);
  assert.match(html, /id="low-battery-threshold-input"[^>]*min="5"[^>]*max="50"/);
  assert.match(dashboard, /Host\.call\('getActivePlanReason'\)/);
  assert.match(dashboard, /Host\.on\('activePlanReasonChanged'/);
  assert.match(dashboard, /lowBatteryThresholdPercent = value/);
});

test('app profiles can request Keep Awake without adding another subsystem', () => {
  assert.match(appProfiles, /rule\.keepAwake = rule\.keepAwake === true/);
  assert.match(appProfiles, /app-profile-keep-awake/);
  assert.match(appProfiles, /keepAwake: false/);
});

test('global shortcut UI captures and persists native hotkey gestures', async (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  const { window, document, localStorage, CustomEvent } = env;
  installBridge();
  const i18n = createI18n({
    surface: 'dashboard',
    load: loadSurfaceCatalogs,
    view: window,
    doc: document,
    storage: localStorage,
    Event: CustomEvent,
  });
  await i18n.ready;

  const settings = {};
  const defaults = normalizeGlobalHotkeys(settings);
  assert.equal(defaults.powerSaver, 'Ctrl+Alt+1');
  assert.equal(capturedGesture({ key: 'k', ctrlKey: true, altKey: true }), 'Ctrl+Alt+K');
  assert.equal(capturedGesture({ key: 'Control', ctrlKey: true }), null);
  assert.equal(capturedGesture({ key: 'a' }), '');

  let saves = 0;
  window.__voltSettings = { get: () => settings, save: () => { saves++; } };
  const target = new FakeNode({ id: 'vm-settings-shortcuts' });
  let injected = '';
  target.insertAdjacentHTML = (_pos, html) => { injected += html; };
  document.registerId(target);
  const input = new FakeNode({ dataset: { hotkeyField: 'powerSaver' } });
  document.registerSelector('[data-hotkey-field]', [input]);

  mountGlobalHotkeysUi(settings);
  assert.match(injected, /data-hotkey-field="powerSaver"/);
  input.dispatchEvent({
    type: 'keydown',
    key: '9',
    ctrlKey: true,
    shiftKey: true,
    preventDefault() {},
    stopPropagation() {},
  });
  assert.equal(settings.globalHotkeys.powerSaver, 'Ctrl+Shift+9');
  assert.equal(saves, 1);
});

test('power action presets select a delay without scheduling immediately', async (t) => {
  const { installBrowser } = await import('./helpers/browser-env.mjs');
  const { FakeNode } = await import('./helpers/dom-harness.mjs');
  const { installBridge } = await import('../src/VoltManager/wwwroot/js/core/bridge.js');
  const { createI18n } = await import('../src/VoltManager/wwwroot/js/i18n/index.js');
  const env = installBrowser();
  t.after(env.restore);

  const ids = [
    'schedule-panel', 'schedule-editor', 'schedule-active', 'schedule-active-label',
    'schedule-active-text', 'schedule-active-when', 'schedule-active-countdown',
    'btn-edit-schedule', 'btn-discard-schedule', 'btn-cancel-schedule', 'btn-schedule-action',
    'schedule-inputs', 'schedule-relative-content', 'schedule-daily-content',
    'schedule-custom-fields', 'scheduled-power-action', 'schedule-feedback',
    'btn-check-schedule', 'schedule-mode-tabs', 'schedule-custom-hours',
    'schedule-custom-minutes', 'scheduled-power-time',
  ];
  for (const name of ids) {
    const node = new FakeNode({ id: name });
    node.getClientRects = () => [];
    env.document.registerId(node);
  }
  const action = env.document.getElementById('scheduled-power-action');
  action.value = 'shutdown';
  action.querySelector = () => null;
  action.focus = () => {};

  installBridge();
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {}, system: {} }) });
  await i18n.ready;
  const { initScheduled } = await import('../src/VoltManager/wwwroot/js/sections/automations/scheduled.js?case=presets');
  initScheduled();
  const getReq = env.sent.find(m => m.method === 'getScheduledPowerAction');
  env.respond({ id: getReq.id, ok: true, result: { enabled: false } });
  await new Promise(resolve => setImmediate(resolve));

  const panel = env.document.getElementById('schedule-panel');
  const buttons = new Map(['30', '45', '60', '120', '240', 'custom'].map(n => [n, new FakeNode({ dataset: { minutes: n } })]));
  panel.querySelectorAll = selector => selector === '#schedule-presets [data-minutes]' ? [...buttons.values()] : [];
  for (const n of ['30', '45', '60', '120', '240', 'custom', '60']) {
    panel.dispatchEvent({ type: 'click', target: { closest: () => buttons.get(n) } });
    assert.deepEqual([...buttons].filter(([, b]) => b.getAttribute('aria-pressed') === 'true').map(([value]) => value), [n]);
    assert.equal(env.sent.filter(m => m.method === 'schedulePowerAction').length, 0,
      'selecting a delay must not call the power service');
  }
  env.document.getElementById('schedule-editor').dispatchEvent({ type: 'submit', preventDefault() {} });
  const writes = env.sent.filter(m => m.method === 'schedulePowerAction');
  assert.deepEqual(writes.map(w => w.payload), [{ mode: 'relative', action: 'shutdown', delayMinutes: 60 }]);
  env.respond({ id: writes[0].id, ok: true, result: { enabled: true, mode: 'relative', action: 'shutdown', executeAtUtc: new Date(Date.now() + 3600000).toISOString(), delayMinutes: 60 } });
  await new Promise(resolve => setImmediate(resolve));
});

test('immediate shutdown and restart are confirmed and delegated to the host', () => {
  assert.match(html, /data-power-action="shutdown"/);
  assert.match(html, /data-power-action="restart"/);
  assert.match(app, /window\.confirm\(t\(/);
  assert.match(app, /Host\.call\('executePowerAction', \{ action: btn\.dataset\.powerAction \}\)/);
  assert.doesNotMatch(hostBridge, /case "executePowerAction":/);
  assert.match(energyRpcHandler, /case "executePowerAction":/);
  assert.match(energyRpcHandler, /action is not \(ScheduledPowerActionType\.Shutdown or ScheduledPowerActionType\.Restart\)/);
  assert.match(energyRpcHandler, /_actions\.ExecutePowerAction\(action\)/);
  assert.match(bridgeHandlerFactory, /app\.ScheduledPowerActions\.ExecuteNow/);
});

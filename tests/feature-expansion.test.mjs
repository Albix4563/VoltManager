import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { capturedGesture, normalizeGlobalHotkeys, mountGlobalHotkeysUi } from '../src/VoltManager/wwwroot/js/sections/settings/hotkeys.js';
import { installLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';
import { createAppProfiles } from '../src/VoltManager/wwwroot/js/sections/automations/app-profiles.js';

function source(path) {
  return readFileSync(new URL('../' + path, import.meta.url), 'utf8');
}

const flush = () => new Promise(resolve => setImmediate(resolve));
const html = source('src/VoltManager/wwwroot/index.html');
const hostBridge = source('src/VoltManager/WebView/HostBridge.cs');
const energyRpcHandler = source('src/VoltManager/Features/Power/ScheduledPowerRpcHandler.cs');
const bridgeHandlerFactory = source('src/VoltManager/WebView/BridgeHandlerFactory.Services.cs');

test('advanced battery history exposes range, metrics and CSV export', async (t) => {
  assert.match(html, /data-hours="6"/);
  assert.match(html, /data-hours="24"/);
  assert.match(html, /data-hours="48"/);
  assert.match(html, /battery-history-watt-line/);
  assert.doesNotMatch(html, /battery-history-temp-line/);
  assert.match(html, /battery-history-source-strip/);

  const env = installBrowser({ timers: false });
  t.after(env.restore);
  installLifecycle().reset();
  const { document } = env;
  const exportBtn = document.registerId(new FakeNode({ id: 'battery-history-export', tagName: 'BUTTON' }));
  exportBtn.disabled = false;
  const btn6 = new FakeNode({ dataset: { hours: '6' } });
  const btn48 = new FakeNode({ dataset: { hours: '48' } });
  document.registerSelector('.battery-history-range-btn', [btn6, btn48]);
  installBridge();
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {} }) });
  await i18n.ready;
  const { initBattery } = await import('../src/VoltManager/wwwroot/js/sections/monitoring/battery.js?case=history-export');
  initBattery();

  btn6.dispatchEvent({ type: 'click', target: btn6 });
  const histReq = env.sent.find(m => m.method === 'getBatteryHistory');
  assert.deepEqual(histReq?.payload, { hours: 6 });
  env.respond({ id: histReq.id, ok: true, result: { samples: [] } });
  await flush();

  exportBtn.dispatchEvent({ type: 'click', target: exportBtn });
  const exportReq = env.sent.find(m => m.method === 'exportBatteryHistory');
  assert.ok(exportReq, 'clicking export must call exportBatteryHistory');
  env.respond({ id: exportReq.id, ok: true, result: {} });
  await flush();
});

test('power-plan reason and low-battery threshold are wired end to end in the UI', async (t) => {
  assert.match(html, /id="active-plan-reason-text"/);
  assert.match(html, /id="low-battery-threshold-input"[^>]*min="5"[^>]*max="50"/);

  const env = installBrowser({ timers: false });
  t.after(env.restore);
  installLifecycle().reset();
  const reasonText = env.document.registerId(new FakeNode({ id: 'active-plan-reason-text' }));
  installBridge();
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {} }) });
  await i18n.ready;
  const { initActivePlan } = await import('../src/VoltManager/wwwroot/js/sections/power-plans/active-plan.js?case=reason');
  initActivePlan();

  const req = env.sent.find(m => m.method === 'getActivePlanReason');
  assert.ok(req, 'initActivePlan must request getActivePlanReason');
  env.respond({ id: req.id, ok: true, result: { source: 'manual', reasonCode: 'override' } });
  await flush();
  const initialReason = reasonText.textContent;
  assert.ok(initialReason.length > 0, 'reason text must be populated from initial RPC');

  env.respond({ event: 'activePlanReasonChanged', data: { source: 'powerSource', reasonCode: 'ac' } });
  assert.notEqual(reasonText.textContent, initialReason, 'activePlanReasonChanged event must update reason text');
  // lowBatteryThresholdPercent persistence is covered by tests/dashboard-shared-state.test.mjs.
});

test('app profiles can request Keep Awake without adding another subsystem', async (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  installLifecycle().reset();
  const { document } = env;
  installBridge();
  const mount = document.registerId(new FakeNode({ id: 'app-power-profile-mount' }));
  let htmlOut = '';
  Object.defineProperty(mount, 'innerHTML', {
    get: () => htmlOut,
    set: (v) => { htmlOut = String(v); },
  });
  const list = document.registerId(new FakeNode({ id: 'app-profile-list' }));
  const rowHtml = [];
  const origCreate = document.createElement.bind(document);
  const makeStub = tag => {
    const el = origCreate(tag);
    el.options = [];
    el.firstElementChild = origCreate('span');
    el.querySelector = () => makeStub('span');
    el.querySelectorAll = () => [];
    el.remove = () => {};
    Object.defineProperty(el, 'innerHTML', {
      get: () => el._html || '',
      set: v => { el._html = String(v); rowHtml.push(el._html); },
    });
    return el;
  };
  document.createElement = makeStub;
  list.insertBefore = (row) => { list.children.push(row); };

  const settings = {
    appPowerProfiles: {
      enabled: true,
      rules: [
        { path: 'C:\\Apps\\a.exe', targetPlan: 'performance', keepAwake: 'yes' },
        { path: 'C:\\Apps\\b.exe', targetPlan: 'balanced', keepAwake: true },
      ],
    },
  };
  const profiles = createAppProfiles({
    lifecycle: { register() {} },
    planIds: ['powerSaver', 'balanced', 'performance'],
    tt: k => k,
    setToggle() {},
    optionHtml: () => '',
    refreshPowerLabels() {},
    scheduleSave() {},
    appNameFromPath: p => p.split('\\').pop(),
  });
  profiles.load(settings);
  profiles.descriptor.init();
  assert.equal(settings.appPowerProfiles.rules[0].keepAwake, false, 'non-boolean keepAwake must normalize to false');
  assert.equal(settings.appPowerProfiles.rules[1].keepAwake, true);
  assert.ok(rowHtml.some(h => h.includes('app-profile-keep-awake')), 'rendered rule must include app-profile-keep-awake control');

  const addBtn = new FakeNode({ id: 'btn-app-profile-add', tagName: 'BUTTON' });
  addBtn.closest = sel => sel === '#btn-app-profile-add' ? addBtn : null;
  document.dispatchEvent({ type: 'click', target: addBtn });
  const pickReq = env.sent.find(m => m.method === 'pickAppPowerProfileExecutable');
  assert.ok(pickReq, 'clicking add must invoke pickAppPowerProfileExecutable');
  env.respond({ id: pickReq.id, ok: true, result: { path: 'C:\\Apps\\c.exe' } });
  await flush();
  const added = settings.appPowerProfiles.rules.find(r => r.path === 'C:\\Apps\\c.exe');
  assert.equal(added?.keepAwake, false, 'newly added rule must default keepAwake to false');

  const statusReq = env.sent.find(m => m.method === 'getAppPowerProfileStatus');
  if (statusReq) env.respond({ id: statusReq.id, ok: true, result: { active: false, detectedCount: 0 } });
  await flush();
});

test('global shortcut UI captures and persists native hotkey gestures', async (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  installLifecycle().reset();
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
  installLifecycle().reset();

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

test('immediate shutdown and restart are confirmed and delegated to the host', async (t) => {
  assert.match(html, /data-power-action="shutdown"/);
  assert.match(html, /data-power-action="restart"/);
  assert.doesNotMatch(hostBridge, /case "executePowerAction":/);
  assert.match(energyRpcHandler, /case "executePowerAction":/);
  assert.match(energyRpcHandler, /action is not \(ScheduledPowerActionType\.Shutdown or ScheduledPowerActionType\.Restart\)/);
  assert.match(energyRpcHandler, /_actions\.ExecutePowerAction\(action\)/);
  assert.match(bridgeHandlerFactory, /app\.ScheduledPowerActions\.ExecuteNow/);

  const env = installBrowser({ timers: false });
  t.after(env.restore);
  installLifecycle().reset();
  const confirms = [];
  let allowConfirm = false;
  env.window.confirm = msg => { confirms.push(msg); return allowConfirm; };
  installBridge();
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {}, system: {} }) });
  await i18n.ready;
  const { initScheduled } = await import('../src/VoltManager/wwwroot/js/sections/automations/scheduled.js?case=immediate');
  initScheduled();

  const btn = new FakeNode({ dataset: { powerAction: 'restart' } });
  btn.disabled = false;
  btn.closest = sel => sel === '[data-power-action]' ? btn : null;
  env.document.dispatchEvent({ type: 'click', target: btn });
  assert.equal(confirms.length, 1);
  assert.equal(env.sent.filter(m => m.method === 'executePowerAction').length, 0, 'declining confirm must not invoke host');

  allowConfirm = true;
  env.document.dispatchEvent({ type: 'click', target: btn });
  const req = env.sent.find(m => m.method === 'executePowerAction');
  assert.deepEqual(req?.payload, { action: 'restart' });
  env.respond({ id: req.id, ok: true, result: {} });
  await flush();
});

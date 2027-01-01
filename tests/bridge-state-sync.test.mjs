import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { readMainWindow } from './backend-source.mjs';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge, Host } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initSettingsStore } from '../src/VoltManager/wwwroot/js/sections/settings/settings-recovery.js';
import { loadSettings } from '../src/VoltManager/wwwroot/js/shared/settings-store.js';
import { createRouterActions } from '../src/VoltManager/wwwroot/js/core/router-actions.js';
import { initOverviewStatus } from '../src/VoltManager/wwwroot/js/sections/overview/status.js';

const root = new URL('../', import.meta.url);
const read = path => readFileSync(new URL(path, root), 'utf8');

const mainWindow = readMainWindow();
const adaptive = read('src/VoltManager/Shell/MainWindow.AdaptiveResources.cs');
const flush = () => new Promise(resolve => setImmediate(resolve));

function methodBody(source, signature, nextSignature) {
  const start = source.indexOf(signature);
  assert.notEqual(start, -1, `missing method ${signature}`);
  const end = nextSignature ? source.indexOf(nextSignature, start + signature.length) : source.length;
  assert.notEqual(end, -1, `missing method boundary ${nextSignature}`);
  return source.slice(start, end);
}

// Keep Awake RPC ordering, revision checks, and error handling are covered by tests/keep-awake-state.test.mjs.

test('Overview Keep Awake quick action is bridge-driven and concurrency guarded', async (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  const queried = [];
  const doc = {
    querySelector(sel) { queried.push(sel); return null; },
    querySelectorAll() { return []; },
    getElementById() { return null; },
  };
  installBridge();
  const actions = createRouterActions({
    win: env.window, doc, $: () => null, Host,
    state: { hasBattery: true, details: {}, subviews: {} },
    reveal: { getWaitingForBattery: () => null, clearWaitingForBattery() {} },
    hidden: () => true, click() {}, dispatchEvent() {},
    syncLaptopOnly() {}, setBatteryOnlyVisible() {},
    activateView() {}, activateSubview() {}, activateDetail() {},
  });

  await createI18n({ surface: 'dashboard', load: async () => ({ core: {} }) }).ready;
  initSettingsStore();
  await actions.quickAction('keep-awake');
  assert.equal(env.sent.filter(m => m.method === 'getKeepAwakeState').length, 0, 'not writable before settings');
  const reading = loadSettings();
  const req = env.sent.find(m => m.method === 'getSettings');
  env.respond({ id: req.id, ok: true, result: { settings: { masterAutomationEnabled: true, rules: [], language: 'en' } } });
  await reading;

  const first = actions.quickAction('keep-awake');
  const second = actions.quickAction('keep-awake');
  const stateReads = env.sent.filter(m => m.method === 'getKeepAwakeState');
  assert.equal(stateReads.length, 1, 'concurrent quickAction must be guarded while in flight');
  assert.equal(queried.length, 0, 'keep-awake quick action must not query the DOM checkbox');

  env.respond({ id: stateReads[0].id, ok: true, result: { enabled: false } });
  await flush();
  const writes = env.sent.filter(m => m.method === 'setKeepAwake');
  assert.equal(writes.length, 1);
  assert.deepEqual(writes[0].payload, { enabled: true });

  env.respond({ id: writes[0].id, ok: true, result: { enabled: true } });
  await Promise.all([first, second]);

  const third = actions.quickAction('keep-awake');
  const nextRead = env.sent.filter(m => m.method === 'getKeepAwakeState')[1];
  assert.ok(nextRead, 'guard must release after previous call finishes');
  env.respond({ id: nextRead.id, ok: true, result: { enabled: true } });
  await flush();
  const nextWrite = env.sent.filter(m => m.method === 'setKeepAwake')[1];
  assert.deepEqual(nextWrite.payload, { enabled: false });
  env.respond({ id: nextWrite.id, ok: true, result: { enabled: false } });
  await third;
});

test('Overview status uses bridge snapshots for Keep Awake and App Profiles', async (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  const { document } = env;
  document.hidden = false;

  const profileText = document.registerId(new FakeNode({ id: 'ov-auto-profile' }));
  const keepBtn = new FakeNode({ dataset: { vmAction: 'keep-awake' } });
  document.registerSelector('#view-overview [data-vm-action]', [keepBtn]);

  installBridge();
  const api = {
    ready: true,
    state: { view: 'overview', subviews: {} },
    t: key => ({ profile_detected: 'DETECTED', no_profile: 'NONE' }[key] || key),
  };
  let rafQueue = [];
  const overview = initOverviewStatus({
    win: env.window, doc: document, api, Host, dashboard: null,
    raf: cb => rafQueue.push(cb), cancelRaf() { rafQueue = []; },
    timers: { setInterval: () => 1, clearInterval() {} },
  });
  const drainRaf = () => { const q = rafQueue; rafQueue = []; q.forEach(cb => cb()); };
  t.after(() => overview.dispose());

  const keepReq = env.sent.find(m => m.method === 'getKeepAwakeState');
  const profileReq = env.sent.find(m => m.method === 'getAppPowerProfileStatus');
  assert.ok(keepReq, 'must request getKeepAwakeState');
  assert.ok(profileReq, 'must request getAppPowerProfileStatus');

  env.respond({ id: keepReq.id, ok: true, result: { enabled: true } });
  env.respond({ id: profileReq.id, ok: true, result: { active: true } });
  await flush();
  drainRaf();
  assert.equal(keepBtn.classList.contains('active'), true);
  assert.equal(profileText.textContent, 'DETECTED');

  env.respond({ event: 'keepAwakeChanged', data: { enabled: false } });
  env.respond({ event: 'appPowerProfileActivityChanged', data: { active: false } });
  drainRaf();
  assert.equal(keepBtn.classList.contains('active'), false);
  assert.equal(profileText.textContent, 'NONE');
});

test('fresh WebView state replays all stateful bridge snapshots', () => {
  const publish = methodBody(
    adaptive,
    'private void PublishFreshAdaptiveStateAfterResume()',
    'private void OnAdaptiveWindowClosed'
  );
  for (const eventName of [
    'ActivePlanChanged',
    'ActivePlanReasonChanged',
    'AutomationStateChanged',
    'ManualOverrideChanged',
    'GamingModeChanged',
    'KeepAwakeChanged',
    'PowerSourcePlanChanged',
    'ScheduledPowerActionChanged',
    'AppPowerProfileActivityChanged',
    'HeavyAppActivityChanged',
    'ThemeChanged',
    'LanguageChanged',
    'FontChanged',
    'GlobalHotkeysChanged',
  ]) {
    assert.match(publish, new RegExp(`BridgeEventNames\\.${eventName}`), `missing ${eventName}`);
  }
  assert.match(publish, /PushAdaptiveResourceProfile\(/);
});

test('global hotkey registration result is cached for bridge replay', () => {
  assert.match(mainWindow, /_lastHotkeyRegistrations/);
  assert.match(mainWindow, /_lastHotkeyRegistrations\s*=\s*_globalHotkeys\.Rebind/);
});

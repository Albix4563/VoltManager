import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { event, FakeNode } from './helpers/dom-harness.mjs';
import { installBridge, Host } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initSettingsStore, loadSettings } from '../src/VoltManager/wwwroot/js/sections/overview/settings-store.js';
import { initWelcome, isWelcomeOpen } from '../src/VoltManager/wwwroot/js/core/overlays/welcome.js';

const root = new URL('../src/VoltManager/wwwroot/', import.meta.url);
const read = file => readFileSync(new URL(file, root), 'utf8');
const html = read('index.html');
const markup = html.slice(html.indexOf('id="welcome-overlay"'), html.indexOf('<!-- ============ SETUP MODAL'));

const settle = () => new Promise(resolve => setImmediate(resolve));

async function openWelcome(t, { welcomeCompleted = false, onSave, failFirstRead = false } = {}) {
  const env = installBrowser({ timers: true });
  t.after(env.restore);
  const { document, window } = env;
  const ids = [...markup.matchAll(/\bid="([^"]+)"/g)].map(match => match[1]);
  for (const id of ['welcome-overlay', 'btn-show-welcome', ...ids]) {
    const classes = id === 'welcome-overlay' ? ['hidden'] : [];
    document.registerId(new FakeNode({ id, classes }));
  }
  const get = id => document.getElementById(id);
  const steps = [...markup.matchAll(/class="welcome-step\b[^"]*" data-step="(\d+)"/g)]
    .map(([, step]) => new FakeNode({ dataset: { step } }));
  const dots = [...markup.matchAll(/class="welcome-dot" data-go="(\d+)"/g)]
    .map(([, go]) => new FakeNode({ dataset: { go } }));
  get('welcome-overlay').registerQuery('.welcome-step', steps).registerQuery('.welcome-dot', dots);
  get('welcome-overlay').contains = node => ids.includes(node?.id);

  let persisted = { welcomeCompleted, masterAutomationEnabled: true, language: 'en', rules: [],
    autoUpdates: { silentInstallEnabled: true }, widgets: { enabled: false } };
  const hostCalls = [];
  const notifications = [];
  let reads = 0;
  let saves = 0;

  installBridge();
  Host.call = async (method, payload) => {
    hostCalls.push([method, payload]);
    if (method === 'getSettings') {
      if (++reads === 1 && failFirstRead) throw new Error('Synthetic initial read failure.');
      return { settings: structuredClone(persisted), startWithWindows: false };
    }
    if (method === 'getSystemInfo') return { hasBattery: false };
    if (method === 'saveSettings') {
      saves++;
      const result = onSave ? await onSave() : { success: true };
      if (result?.success === true) persisted = structuredClone(payload);
      return result;
    }
  };
  const oldError = console.error;
  console.error = () => {};
  t.after(() => { console.error = oldError; });
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({}), storage: env.localStorage, warn() {} });
  await i18n.ready;
  initSettingsStore();
  for (const eventName of ['welcomeclosed', 'welcomecompleted'])
    document.addEventListener(eventName, () => notifications.push(eventName));

  initWelcome();
  await loadSettings();
  return {
    document, window, get, steps, dots, hostCalls, notifications,
    get settings() { return window.__voltSettings?.get(); },
    setNativeWelcomeState(value) { persisted.welcomeCompleted = value; },
    click: id => get(id).dispatchEvent(event('click')),
    saves: () => saves,
    reads: () => reads,
    flushPreference: () => env.fireFirstDelay(400),
    completeTourHandoff: () => {
      for (const id of [...env.timers.keys()]) env.fireTimer(id);
    },
  };
}

test('first-run preferences are the last of four navigable steps and Start persists completion', async (t) => {
  const h = await openWelcome(t);
  assert.equal(isWelcomeOpen(), true);
  assert.equal(h.steps.length, 4);
  assert.equal(h.dots.length, h.steps.length);

  const current = () => h.steps.filter(step => !step.classList.contains('hidden')).map(step => step.dataset.step);
  const hidden = id => h.get(id).classList.contains('hidden');
  assert.deepEqual(current(), ['0']);
  assert.equal(hidden('welcome-btn-back'), true);
  assert.equal(hidden('welcome-btn-start'), true);
  h.click('welcome-btn-next');
  assert.deepEqual(current(), ['1']);
  h.click('welcome-btn-next');
  assert.deepEqual(current(), ['2']);
  h.click('welcome-btn-next');
  assert.deepEqual(current(), ['3']);
  assert.equal(hidden('welcome-btn-start'), false);
  assert.equal(hidden('welcome-btn-next'), true);

  for (const id of ['welcome-lang-select', 'welcome-master-toggle', 'welcome-silent-update-toggle'])
    assert.ok(h.get(id), id);
  const automation = h.get('welcome-master-toggle');
  automation.checked = false;
  automation.dispatchEvent(event('change'));
  assert.equal(h.settings.masterAutomationEnabled, false);
  assert.equal(h.saves(), 0, 'preferences are still in the debounce window');
  h.click('welcome-btn-back');
  assert.deepEqual(current(), ['2']);
  h.dots.at(-1).dispatchEvent(event('click'));
  assert.deepEqual(current(), ['3']);
  h.click('welcome-btn-start');
  assert.equal(h.settings.welcomeCompleted, true);
  assert.equal(h.saves(), 1); // The explicit save includes the pending preference change.
  assert.equal(isWelcomeOpen(), true);
  await settle();
  assert.equal(isWelcomeOpen(), false);
  h.completeTourHandoff();
  assert.deepEqual(h.notifications, ['welcomeclosed']);
});

test('welcome remains open until the host acknowledges completion', async (t) => {
  let reply;
  const h = await openWelcome(t, { onSave: () => new Promise(resolve => { reply = resolve; }) });
  for (let i = 0; i < 3; i++) h.click('welcome-btn-next');
  h.click('welcome-btn-start');
  assert.equal(isWelcomeOpen(), true);
  h.click('welcome-btn-start');
  assert.equal(h.saves(), 1);
  reply({ success: true });
  await settle();
  assert.equal(isWelcomeOpen(), false);
});

test('first-run, preview and Skip do not request LAN services', async (t) => {
  const h = await openWelcome(t);
  h.click('welcome-btn-skip');
  assert.equal(h.settings.welcomeCompleted, true);
  assert.equal(h.saves(), 1);
  await settle();
  assert.equal(isWelcomeOpen(), false);
  assert.ok(h.hostCalls.every(([method]) => ['getSettings', 'getSystemInfo', 'saveSettings'].includes(method)));

  const preview = await openWelcome(t, { welcomeCompleted: true });
  assert.equal(isWelcomeOpen(), false);
  preview.click('btn-show-welcome');
  assert.equal(isWelcomeOpen(), true);
  assert.equal(preview.settings.welcomeCompleted, true);
  assert.ok(preview.hostCalls.every(([method]) => ['getSettings', 'getSystemInfo'].includes(method)));
});

test('welcome recovery is reachable even if the first settings read failed', async (t) => {
  const h = await openWelcome(t, { failFirstRead: true });
  h.click('btn-show-welcome');
  h.click('welcome-btn-skip');
  assert.equal(isWelcomeOpen(), true);
  assert.equal(h.get('welcome-settings-feedback').hidden, false);
  assert.equal(h.get('welcome-settings-retry').hidden, false);
  assert.equal(h.saves(), 0);

  h.click('welcome-settings-retry');
  await settle();
  assert.equal(h.reads(), 2);
  assert.equal(h.saves(), 0);
  assert.equal(h.get('welcome-settings-feedback').hidden, true);
  assert.equal(isWelcomeOpen(), true);
  h.click('welcome-btn-skip');
  await settle();
  assert.equal(h.saves(), 1);
  assert.equal(isWelcomeOpen(), false);
});

test('debounced preference failure inside a completed welcome preview has its own recovery', async (t) => {
  const h = await openWelcome(t, { welcomeCompleted: true, onSave: () => ({ success: false }) });
  h.click('btn-show-welcome');
  for (let i = 0; i < 3; i++) h.click('welcome-btn-next');
  const automation = h.get('welcome-master-toggle');
  automation.checked = false;
  h.document.activeElement = automation;
  automation.dispatchEvent(event('change'));
  h.flushPreference();
  await settle();
  assert.equal(isWelcomeOpen(), true);
  assert.equal(h.get('welcome-settings-feedback').hidden, false);
  assert.equal(h.get('welcome-settings-retry').hidden, false);
  assert.equal(h.get('welcome-settings-retry').focused, true);

  h.click('welcome-settings-retry');
  await settle();
  assert.equal(h.saves(), 1);
  assert.equal(h.reads(), 2);
  assert.equal(isWelcomeOpen(), true, 'the persisted initial completion is not an ACK for this preview');
  assert.equal(h.get('welcome-btn-start').classList.contains('hidden'), false);
  assert.equal(automation.checked, true);
});

for (const persisted of [false, true]) {
  test(`welcome failed acknowledgement reads authoritative completion without a replay (${persisted})`, async (t) => {
    let replies = 0;
    const h = await openWelcome(t, { onSave: () => {
      if (replies++ === 0) throw new Error('Synthetic lost acknowledgement.');
      return { success: true };
    } });
    for (let i = 0; i < 3; i++) h.click('welcome-btn-next');
    h.setNativeWelcomeState(persisted);
    h.click('welcome-btn-start');
    await settle();
    assert.equal(isWelcomeOpen(), true);
    assert.equal(h.settings.welcomeCompleted, false);
    assert.equal(h.get('welcome-settings-feedback').hidden, false);
    assert.equal(h.get('welcome-settings-retry').hidden, false);
    h.click('welcome-settings-retry');
    await settle();
    assert.equal(h.saves(), 1);
    assert.equal(h.reads(), 2);
    assert.equal(isWelcomeOpen(), !persisted);
    if (!persisted) {
      assert.equal(h.get('welcome-btn-start').classList.contains('hidden'), false, 'retry does not restart the carousel');
      h.click('welcome-btn-start');
      await settle();
      assert.equal(h.saves(), 2);
      assert.equal(isWelcomeOpen(), false);
    }
  });
}

test('the bundled web root contains no remote client assets and boot loads no LAN panel', () => {
  for (const file of ['remote', 'js/lan-remote-control.js', 'css/lan-remote-control.css'])
    assert.equal(existsSync(new URL(file, root)), false, file);
  assert.doesNotMatch(html, /\b(?:href|src)="[^"]*(?:lan-remote-control|\/remote\/)/);
});

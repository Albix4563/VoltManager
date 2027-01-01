import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { event, FakeNode } from './helpers/dom-harness.mjs';
import { installBridge, Host } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initSettingsStore } from '../src/VoltManager/wwwroot/js/sections/settings/settings-recovery.js';
import { loadSettings } from '../src/VoltManager/wwwroot/js/shared/settings-store.js';
import { initWelcome, isWelcomeOpen } from '../src/VoltManager/wwwroot/js/core/overlays/welcome.js';

const root = new URL('../src/VoltManager/wwwroot/', import.meta.url);
const read = file => readFileSync(new URL(file, root), 'utf8');
const html = read('index.html');
const markup = html.slice(html.indexOf('id="welcome-overlay"'), html.indexOf('<!-- ============ SETUP MODAL'));

const settle = () => new Promise(resolve => setImmediate(resolve));

async function openWelcome(t, { welcomeCompleted = false, onSave, onRead, failFirstRead = false } = {}) {
  const env = installBrowser({ timers: true });
  t.after(env.restore);
  const { document, window } = env;
  const ids = [...markup.matchAll(/\bid="([^"]+)"/g)].map(match => match[1]);
  for (const id of ['welcome-overlay', 'btn-show-welcome', 'vm-settings-recovery',
    'vm-settings-recovery-message', 'vm-settings-retry', ...ids]) {
    const classes = id === 'welcome-overlay' ? ['hidden'] : [];
    document.registerId(new FakeNode({ id, classes }));
  }
  const get = id => document.getElementById(id);
  // The actual overlay and recovery banner are body siblings; native inert
  // is a boolean and the modal scope restores this state on close.
  for (const id of ['welcome-overlay', 'vm-settings-recovery']) {
    const node = get(id);
    node.inert = false;
    document.body.appendChild(node);
  }
  get('welcome-overlay').ownerDocument = document;
  const nav = document.registerId(new FakeNode({ id: 'nav-current' }));
  document.registerSelector('#nav-list [aria-current="page"]', [nav]);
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
      reads++;
      if (reads === 1 && failFirstRead) throw new Error('Synthetic initial read failure.');
      const result = { settings: structuredClone(persisted), startWithWindows: false };
      return onRead ? onRead(reads, result) : result;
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
  assert.equal(h.get('welcome-settings-error').hidden, true);
  assert.equal(h.get('welcome-settings-continue').hidden, false);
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

test('persistent save failure can be dismissed for this session without claiming completion', async (t) => {
  const h = await openWelcome(t, { onSave: () => ({ success: false }) });
  h.click('welcome-btn-skip');
  await settle();
  assert.equal(isWelcomeOpen(), true);
  assert.equal(h.get('welcome-settings-continue')?.hidden, false, 'a visible session-only exit is required');
  assert.equal(h.settings.welcomeCompleted, false);

  h.click('welcome-settings-continue');
  assert.equal(isWelcomeOpen(), false);
  assert.equal(h.settings.welcomeCompleted, false);
  assert.equal(h.saves(), 1);
  assert.equal(h.reads(), 1);
  assert.deepEqual(h.notifications, ['welcomeclosed']);
  assert.equal(h.get('vm-settings-recovery').inert, false);
  assert.equal(h.get('vm-settings-recovery').getAttribute('aria-hidden'), null);
  assert.equal(h.get('vm-settings-recovery').hidden, false);
  assert.equal(h.get('vm-settings-retry').focused, true);

  h.click('vm-settings-retry');
  await settle();
  assert.equal(h.reads(), 2);
  assert.equal(h.saves(), 1);
  assert.equal(h.settings.welcomeCompleted, false);
  assert.equal(isWelcomeOpen(), false, 'a later settingsloaded must not auto-open in this session');
  h.click('btn-show-welcome');
  assert.equal(isWelcomeOpen(), true, 'explicit preview remains possible');
});

test('persistent read failure in Welcome can be dismissed without settings or writes', async (t) => {
  const h = await openWelcome(t, { onRead: () => { throw new Error('Synthetic persistent read failure.'); } });
  h.click('btn-show-welcome');
  h.click('welcome-btn-skip');
  h.click('welcome-settings-retry');
  await settle();
  h.click('welcome-settings-retry');
  await settle();
  assert.equal(h.reads(), 3);
  assert.equal(isWelcomeOpen(), true);
  assert.equal(h.get('welcome-settings-continue')?.hidden, false);

  h.click('welcome-settings-continue');
  assert.equal(isWelcomeOpen(), false);
  assert.equal(h.settings, undefined);
  assert.equal(h.reads(), 3);
  assert.equal(h.saves(), 0);
  assert.equal(h.get('vm-settings-recovery').hidden, false);
  assert.equal(h.get('vm-settings-retry').focused, true);
});

for (const late of [false, true]) {
  test(`session-only exit remains available around a successful read (late=${late})`, async (t) => {
    let reply;
    const h = await openWelcome(t, { onSave: () => ({ success: false }), onRead: (num, result) =>
      num === 1 ? result : new Promise(resolve => { reply = () => resolve(result); }),
    });
    h.click('welcome-btn-skip');
    await settle();
    h.click('welcome-settings-retry');
    await settle();
    if (!late) {
      reply();
      await settle();
      assert.equal(h.get('welcome-settings-error').textContent, '', 'do not keep a false error after a good read');
    }
    assert.equal(h.get('welcome-settings-continue')?.hidden, false);
    assert.equal(h.get('welcome-settings-continue')?.disabled, false);
    h.click('welcome-settings-continue');
    assert.equal(h.get('nav-current').focused, true);
    if (late) {
      reply();
      await settle();
    }

    assert.equal(isWelcomeOpen(), false);
    assert.equal(h.settings.welcomeCompleted, false);
    assert.equal(h.saves(), 1);
    assert.equal(h.reads(), 2);
    assert.equal(h.get('vm-settings-recovery').hidden, true);
    assert.deepEqual(h.notifications, ['welcomeclosed']);
  });
}

test('the bundled web root contains no remote client assets and boot loads no LAN panel', () => {
  for (const file of ['remote', 'js/lan-remote-control.js', 'css/lan-remote-control.css'])
    assert.equal(existsSync(new URL(file, root)), false, file);
  assert.doesNotMatch(html, /\b(?:href|src)="[^"]*(?:lan-remote-control|\/remote\/)/);
});

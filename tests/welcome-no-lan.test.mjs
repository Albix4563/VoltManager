import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { event, FakeNode } from './helpers/dom-harness.mjs';
import { installBridge, Host } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initWelcome } from '../src/VoltManager/wwwroot/js/core/overlays/welcome.js';

const root = new URL('../src/VoltManager/wwwroot/', import.meta.url);
const read = file => readFileSync(new URL(file, root), 'utf8');
const html = read('index.html');
const markup = html.slice(html.indexOf('id="welcome-overlay"'), html.indexOf('<!-- ============ SETUP MODAL'));

function openWelcome(t, welcomeCompleted = false) {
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

  const settings = { welcomeCompleted, masterAutomationEnabled: true,
    autoUpdates: { silentInstallEnabled: true }, widgets: { enabled: false } };
  const hostCalls = [];
  const notifications = [];
  let saves = 0;

  installBridge();
  Host.available = true;
  Host.call = async (method, payload) => { hostCalls.push([method, payload]); };
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({}), storage: env.localStorage, warn() {} });
  i18n.ready.catch(() => {});

  window.__voltSettings = {
    get: () => settings,
    save: () => { saves++; },
    saveNow: async () => { saves++; },
  };
  for (const eventName of ['welcomeclosed', 'welcomecompleted'])
    document.addEventListener(eventName, () => notifications.push(eventName));

  initWelcome();
  document.dispatchEvent(event('settingsloaded'));
  return {
    document, window, get, steps, dots, settings, hostCalls, notifications,
    click: id => get(id).dispatchEvent(event('click')),
    saves: () => saves,
    completeTourHandoff: () => {
      for (const id of [...env.timers.keys()]) env.fireTimer(id);
    },
  };
}

test('first-run preferences are the last of four navigable steps and Start persists completion', (t) => {
  const h = openWelcome(t);
  assert.equal(h.window.__welcome.isOpen(), true);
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

  for (const id of ['welcome-lang-select', 'welcome-master-toggle', 'welcome-silent-update-toggle', 'welcome-widgets-toggle'])
    assert.ok(h.get(id), id);
  const automation = h.get('welcome-master-toggle');
  automation.checked = false;
  automation.dispatchEvent(event('change'));
  assert.equal(h.settings.masterAutomationEnabled, false);
  assert.equal(h.saves(), 1);
  h.click('welcome-btn-back');
  assert.deepEqual(current(), ['2']);
  h.dots.at(-1).dispatchEvent(event('click'));
  assert.deepEqual(current(), ['3']);
  h.click('welcome-btn-start');
  assert.equal(h.settings.welcomeCompleted, true);
  assert.equal(h.saves(), 2);
  assert.equal(h.window.__welcome.isOpen(), false);
  h.completeTourHandoff();
  assert.deepEqual(h.notifications, ['welcomeclosed']);
});

test('first-run, preview and Skip do not request LAN services', (t) => {
  const h = openWelcome(t);
  h.click('welcome-btn-skip');
  assert.equal(h.settings.welcomeCompleted, true);
  assert.equal(h.saves(), 1);
  assert.equal(h.window.__welcome.isOpen(), false);
  assert.deepEqual(h.hostCalls, []);

  const preview = openWelcome(t, true);
  assert.equal(preview.window.__welcome.isOpen(), false);
  preview.click('btn-show-welcome');
  assert.equal(preview.window.__welcome.isOpen(), true);
  assert.equal(preview.settings.welcomeCompleted, true);
  assert.deepEqual(preview.hostCalls, []);
});

test('the bundled web root contains no remote client assets and boot loads no LAN panel', () => {
  for (const file of ['remote', 'js/lan-remote-control.js', 'css/lan-remote-control.css'])
    assert.equal(existsSync(new URL(file, root)), false, file);
  assert.doesNotMatch(html, /\b(?:href|src)="[^"]*(?:lan-remote-control|\/remote\/)/);
});

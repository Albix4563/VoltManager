import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { installBridge, Host } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initSetup, getSetupReady } from '../src/VoltManager/wwwroot/js/core/overlays/setup.js';
import { initSetupExtraPlans } from '../src/VoltManager/wwwroot/js/core/overlays/setup-extra-plans.js';

const html = readFileSync(new URL('../src/VoltManager/wwwroot/index.html', import.meta.url), 'utf8');
const css = [
  readFileSync(new URL('../src/VoltManager/wwwroot/css/components.css', import.meta.url), 'utf8'),
  readFileSync(new URL('../src/VoltManager/wwwroot/css/sections/power-plans.css', import.meta.url), 'utf8'),
].join('\n');

class FakeClassList {
  constructor(initial = []) { this.values = new Set(initial); }
  add(...names) { names.forEach(name => this.values.add(name)); }
  remove(...names) { names.forEach(name => this.values.delete(name)); }
  contains(name) { return this.values.has(name); }
  toggle(name, force) {
    if (force === undefined) force = !this.values.has(name);
    if (force) this.values.add(name); else this.values.delete(name);
    return force;
  }
}

class FakeElement {
  constructor(document, tag = 'div', id = '') {
    this.ownerDocument = document;
    this.tagName = tag.toUpperCase();
    this.id = id;
    this.children = [];
    this.parentElement = null;
    this.classList = new FakeClassList();
    this.dataset = {};
    this.attributes = new Map();
    this.listeners = new Map();
    this.disabled = false;
    this.checked = false;
    this.value = '';
    this.textContent = '';
    this.style = {};
    this.offsetParent = {};
    this.inert = false;
  }
  appendChild(child) { child.parentElement = this; this.children.push(child); return child; }
  append(...children) { children.forEach(child => this.appendChild(child)); }
  replaceChildren(...children) { this.children = []; children.forEach(child => this.appendChild(child)); }
  addEventListener(type, handler) {
    if (!this.listeners.has(type)) this.listeners.set(type, []);
    this.listeners.get(type).push(handler);
  }
  dispatch(type) { for (const handler of this.listeners.get(type) || []) handler({ target: this }); }
  click() { this.dispatch('click'); }
  focus() { this.ownerDocument.activeElement = this; }
  get isConnected() { return this.ownerDocument.body.contains(this); }
  get tabIndex() { return Number(this.getAttribute('tabindex') ?? (['BUTTON', 'SELECT', 'INPUT'].includes(this.tagName) ? 0 : -1)); }
  contains(node) { return this === node || this.descendants().includes(node); }
  matches(selector) { return selector === ':disabled' && this.disabled; }
  closest() {
    for (let node = this; node; node = node.parentElement) {
      if (node.inert || node.classList.contains('hidden')) return node;
    }
    return null;
  }
  setAttribute(name, value) { this.attributes.set(name, String(value)); }
  getAttribute(name) { return this.attributes.get(name) ?? null; }
  descendants() { return this.children.flatMap(child => [child, ...child.descendants()]); }
  querySelectorAll(selector) {
    const nodes = this.descendants();
    if (selector === '[role="dialog"]')
      return nodes.filter(node => node.getAttribute('role') === 'dialog');
    if (selector.includes('[tabindex]'))
      return nodes.filter(node => node.tabIndex >= 0);
    if (selector === 'select[data-plan-id]')
      return nodes.filter(node => node.tagName === 'SELECT' && node.dataset.planId);
    if (selector.includes('input[type="checkbox"]:checked'))
      return nodes.filter(node => node.tagName === 'INPUT' && node.checked);
    if (selector.includes('input[type="checkbox"]'))
      return nodes.filter(node => node.tagName === 'INPUT');
    if (selector.includes('button:not([disabled])') || selector.includes('select:not([disabled])'))
      return nodes.filter(node => ['BUTTON', 'SELECT', 'INPUT'].includes(node.tagName) && !node.disabled && !node.classList.contains('hidden'));
    return [];
  }
  querySelector(selector) {
    if (selector.includes('option:checked:not([value=""])'))
      return this.querySelectorAll('select[data-plan-id]').find(select => select.value) || null;
    return this.querySelectorAll(selector)[0] || null;
  }
}

function createSetupHarness(t, checkResponses) {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  const { window } = env;
  const elements = new Map();
  const document = {
    activeElement: null,
    listeners: new Map(),
    getElementById(id) { return elements.get(id) || null; },
    querySelector() { return null; },
    createElement(tag) { return new FakeElement(document, tag); },
    addEventListener(type, handler) {
      if (!this.listeners.has(type)) this.listeners.set(type, []);
      this.listeners.get(type).push(handler);
    },
  };
  document.body = new FakeElement(document, 'body');
  Object.defineProperty(globalThis, 'document', { value: document, writable: true, configurable: true });
  const prevError = console.error;
  window.setTimeout = cb => { queueMicrotask(cb); return 1; };
  console.error = () => {};
  t.after(() => {
    console.error = prevError;
  });

  const add = (id, tag = 'div', hidden = false) => {
    const node = new FakeElement(document, tag, id);
    if (hidden) node.classList.add('hidden');
    elements.set(id, node);
    return node;
  };

  const overlay = add('setup-overlay', 'div', true);
  const modal = add('setup-modal', 'main');
  const status = add('setup-status', 'p', true);
  const association = add('setup-association', 'section', true);
  const associationList = add('setup-association-list');
  const btnAssociate = add('btn-setup-associate', 'button');
  const btnInstall = add('btn-setup-install', 'button');
  const btnRetry = add('btn-setup-retry', 'button', true);
  const btnExit = add('btn-setup-exit', 'button');
  association.append(associationList, btnAssociate);
  modal.append(status, association, btnExit, btnRetry, btnInstall);
  modal.setAttribute('role', 'dialog');
  modal.setAttribute('tabindex', -1);
  overlay.appendChild(modal);
  document.body.append(new FakeElement(document, 'button', 'before-setup'), overlay);
  document.body.children[0].focus();

  const calls = [];
  const queue = [...checkResponses];
  installBridge();
  Host.available = true;
  Host.call = async (method, payload) => {
    calls.push({ method, payload });
    if (method === 'checkDefaultPlans') {
      const next = queue.shift();
      if (next instanceof Error) throw next;
      return next;
    }
    if (method === 'associateDefaultPlans') return { success: true };
    if (method === 'restoreDefaultPlans') return { success: true };
    if (method === 'exitApp') return { success: true };
    throw new Error(`Unexpected Host.call(${method})`);
  };
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({}), storage: env.localStorage, warn() {} });
  i18n.t = key => key;
  i18n.ready.catch(() => {});

  initSetup();
  return { window, document, elements, calls };
}

async function settle() {
  await new Promise(resolve => setImmediate(resolve));
  await new Promise(resolve => setImmediate(resolve));
}

test('setup readiness resolves immediately after a successful all-present check', async (t) => {
  const harness = createSetupHarness(t, [{ allPresent: true, missing: [], installed: [] }]);
  await getSetupReady();
  assert.deepEqual(harness.calls.map(call => call.method), ['checkDefaultPlans']);
  assert.equal(harness.elements.get('setup-overlay').classList.contains('hidden'), true);
});

test('setup read errors expose retry and never expose restore until a successful check', async (t) => {
  const harness = createSetupHarness(t, [
    new Error('read failed'),
    new Error('read failed again'),
    { allPresent: true, missing: [], installed: [] },
  ]);
  await settle();
  assert.equal(harness.elements.get('btn-setup-retry').classList.contains('hidden'), false);
  assert.equal(harness.elements.get('btn-setup-install').classList.contains('hidden'), true);
  assert.equal(harness.elements.get('setup-status').textContent, 'setup_check_error');
  assert.equal(harness.document.activeElement.id, 'btn-setup-retry');

  harness.elements.get('btn-setup-retry').click();
  await getSetupReady();
  assert.equal(harness.calls.filter(call => call.method === 'checkDefaultPlans').length, 3);
});

test('setup is already hidden when association releases the next dialog', async (t) => {
  const guid = '11111111-1111-4111-8111-111111111111';
  const harness = createSetupHarness(t, [
    { allPresent: false, missing: ['PowerSaver'], installed: [{ planId: null, guid, name: 'Existing copy' }] },
    { allPresent: true, missing: [], installed: [] },
  ]);
  await settle();
  harness.window.setTimeout = () => 1;
  const select = harness.elements.get('setup-association-list').querySelectorAll('select[data-plan-id]')[0];
  select.value = guid;
  select.dispatch('change');
  harness.elements.get('btn-setup-associate').click();
  await getSetupReady();
  assert.equal(harness.elements.get('setup-overlay').classList.contains('hidden'), true);
});

test('a later successful recheck also closes an already completed setup', async (t) => {
  const harness = createSetupHarness(t, [
    { allPresent: true, missing: [], installed: [] },
    { allPresent: false, missing: ['PowerSaver'], installed: [] },
    { allPresent: true, missing: [], installed: [] },
  ]);
  await getSetupReady();
  await harness.window.VoltSetup.recheck();
  assert.equal(harness.elements.get('setup-overlay').classList.contains('hidden'), false);
  await harness.window.VoltSetup.recheck();
  assert.equal(harness.elements.get('setup-overlay').classList.contains('hidden'), true);
});

test('selecting an existing plan blocks restore until the selection is applied or cleared', async (t) => {
  const guid = '11111111-1111-4111-8111-111111111111';
  const harness = createSetupHarness(t, [
    { allPresent: false, missing: ['PowerSaver'], installed: [{ planId: null, guid, name: 'Existing copy' }] },
  ]);
  await settle();
  const select = harness.elements.get('setup-association-list').querySelectorAll('select[data-plan-id]')[0];
  select.value = guid;
  select.dispatch('change');
  assert.equal(harness.elements.get('btn-setup-install').disabled, true);
  harness.elements.get('btn-setup-install').click();
  await settle();
  assert.equal(harness.calls.some(call => call.method === 'restoreDefaultPlans'), false);
  select.value = '';
  select.dispatch('change');
  assert.equal(harness.elements.get('btn-setup-install').disabled, false);
});

test('setup can associate an explicit installed plan and readiness resolves only after recheck', async (t) => {
  const copyGuid = '11111111-1111-4111-8111-111111111111';
  const harness = createSetupHarness(t, [
    {
      allPresent: false,
      missing: ['PowerSaver'],
      installed: [{ planId: null, guid: copyGuid, name: 'Existing saver copy' }],
    },
    { allPresent: true, missing: [], installed: [] },
  ]);
  await settle();

  const select = harness.elements.get('setup-association-list').querySelectorAll('select[data-plan-id]')[0];
  assert.ok(select, 'missing plan should get a native select');
  select.value = copyGuid;
  select.dispatch('change');
  harness.elements.get('btn-setup-associate').click();
  await getSetupReady();

  const associationCall = harness.calls.find(call => call.method === 'associateDefaultPlans');
  assert.deepEqual(JSON.parse(JSON.stringify(associationCall.payload)), {
    associations: [{ planId: 'PowerSaver', guid: copyGuid }],
  });
  assert.equal(harness.calls.filter(call => call.method === 'checkDefaultPlans').length, 2);
});

test('restore success is followed by an authoritative default-plan recheck', async (t) => {
  const harness = createSetupHarness(t, [
    { allPresent: false, missing: ['Performance'], installed: [] },
    { allPresent: true, missing: [], installed: [] },
  ]);
  await settle();

  harness.elements.get('btn-setup-install').click();
  await getSetupReady();

  assert.deepEqual(harness.calls.map(call => call.method), [
    'checkDefaultPlans',
    'restoreDefaultPlans',
    'checkDefaultPlans',
  ]);
});

test('setup keeps focus in its panel when the active Restore control becomes disabled', async (t) => {
  const h = createSetupHarness(t, [
    { allPresent: false, missing: ['Balanced'], installed: [] },
    { allPresent: true, missing: [], installed: [] },
  ]);
  await settle();
  const original = Host.call;
  let settleRestore;
  Host.call = (method, payload) => method === 'restoreDefaultPlans'
    ? new Promise(resolve => { settleRestore = resolve; })
    : original(method, payload);
  const restore = h.elements.get('btn-setup-install');
  restore.focus();
  restore.click();
  assert.equal(restore.disabled, true);
  assert.equal(h.document.activeElement, h.elements.get('setup-modal'));
  settleRestore({ success: true });
  await getSetupReady();
  assert.equal(h.elements.get('setup-overlay').classList.contains('hidden'), true);
});


function createExtraPlansHarness(t, { holdCheck = false } = {}) {
  let releaseCheck;
  const checkResponses = holdCheck
    ? [new Promise(resolve => { releaseCheck = () => resolve({ allPresent: true, missing: [], installed: [] }); })]
    : [{ allPresent: true, missing: [], installed: [] }];
  const harness = createSetupHarness(t, checkResponses);
  if (holdCheck) {
    const origCheck = Host.call;
    Host.call = async (method, payload) => {
      if (method === 'checkDefaultPlans') {
        harness.calls.push({ method, payload });
        return checkResponses[0];
      }
      return origCheck(method, payload);
    };
  }
  const { document, elements, calls } = harness;
  const add = (id, tag = 'div', hidden = false) => {
    const node = new FakeElement(document, tag, id);
    if (hidden) node.classList.add('hidden');
    elements.set(id, node);
    return node;
  };
  const overlay = add('extra-plans-overlay', 'div', true);
  const modal = add('extra-plans-modal', 'div');
  const list = add('extra-plans-list', 'div');
  add('extra-plans-description', 'p');
  add('extra-plans-count', 'span');
  add('extra-plans-retained', 'p');
  add('extra-plans-selected-count', 'span');
  add('extra-plans-status', 'p', true);
  const btnDelete = add('btn-extra-plans-delete', 'button');
  const btnLater = add('btn-extra-plans-later', 'button');
  const btnDismiss = add('btn-extra-plans-dismiss', 'button');
  const welcomeOverlay = add('welcome-overlay', 'div', true);
  modal.append(list, btnDelete, btnLater, btnDismiss);
  modal.setAttribute('role', 'dialog');
  modal.setAttribute('tabindex', -1);
  overlay.appendChild(modal);
  const trigger = new FakeElement(document, 'button', 'trigger');
  document.body.append(trigger, welcomeOverlay, overlay);
  trigger.focus();

  const origCall = Host.call;
  const report = {
    shouldPrompt: true,
    keep: [{ planId: 'Balanced', name: 'Balanced' }],
    extras: [{ guid: '22222222-2222-4222-8222-222222222222', name: 'Extra 1', isDuplicate: true, duplicateOf: 'Balanced' }],
  };
  Host.call = async (method, payload) => {
    if (method === 'findExtraPlans') { calls.push({ method, payload }); return report; }
    return origCall(method, payload);
  };
  initSetupExtraPlans();
  return { ...harness, overlay, list, btnDelete, btnLater, btnDismiss, welcomeOverlay, releaseCheck };
}

test('extra-plan startup consumes the single setup readiness promise instead of running a second default check', async (t) => {
  const h = createExtraPlansHarness(t, { holdCheck: true });
  for (const fn of h.document.listeners.get('settingsloaded') || []) fn({});
  await settle();
  assert.equal(h.calls.filter(c => c.method === 'findExtraPlans').length, 0,
    'findExtraPlans must wait for setup readiness before running');
  h.releaseCheck();
  await getSetupReady();
  await settle();
  assert.equal(h.calls.filter(c => c.method === 'checkDefaultPlans').length, 1);
  assert.equal(h.calls.filter(c => c.method === 'findExtraPlans').length, 1);
  assert.equal(h.overlay.classList.contains('hidden'), false);
});

test('cleanup action lives directly inside the Advanced cleanup panel as one node', () => {
  assert.equal((html.match(/id="btn-clean-extra-plans"/g) || []).length, 1);
  assert.match(html, /id="vm-power-advanced-actions"[^>]*>[\s\S]*?id="btn-clean-extra-plans"/);
});

test('duplicate reminder owns selection state, focus restoration, focus trap and a scrollable dialog body', async (t) => {
  assert.match(html, /id="btn-extra-plans-delete"[^>]*disabled/);
  assert.match(html, /id="extra-plans-selected-count"/);
  assert.match(css, /\.vm-dialog-shell\s*\{[\s\S]*max-height:\s*calc\(100dvh - 32px\)/);
  assert.match(css, /\.vm-dialog-body\s*\{[\s\S]*overflow-y:\s*auto/);
  assert.match(css, /\.vm-setup-association\.hidden[\s\S]*display:\s*none/);

  const h = createExtraPlansHarness(t);
  const trigger = h.document.activeElement;
  await getSetupReady();
  for (const fn of h.document.listeners.get('settingsloaded') || []) fn({});
  await settle();

  const checkbox = h.list.children[0].children[0];
  assert.equal(h.btnDelete.disabled, false);
  checkbox.checked = false;
  checkbox.dispatch('change');
  assert.equal(h.btnDelete.disabled, true);
  checkbox.checked = true;
  checkbox.dispatch('change');
  assert.equal(h.btnDelete.disabled, false);

  h.btnDismiss.focus();
  let prevented = false;
  for (const fn of h.document.listeners.get('keydown') || []) {
    fn({ key: 'Tab', shiftKey: false, preventDefault() { prevented = true; } });
  }
  assert.equal(prevented, true);
  assert.equal(h.document.activeElement, checkbox, 'Tab on last control wraps to first');

  h.btnLater.click();
  assert.equal(h.overlay.classList.contains('hidden'), true);
  assert.equal(h.document.activeElement, trigger, 'closing restores previous focus');
});

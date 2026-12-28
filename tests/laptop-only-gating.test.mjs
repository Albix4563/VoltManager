import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';
import { createDocumentHarness, event, FakeNode } from './helpers/dom-harness.mjs';
import { createRouter } from '../src/VoltManager/wwwroot/js/core/router.js';

const assetPath = name => fileURLToPath(new URL(`../src/VoltManager/wwwroot/js/${name}`, import.meta.url));
const read = name => readFileSync(assetPath(name), 'utf8');
const run = (name, context) => vm.runInContext(read(name), context, { filename: assetPath(name) });

function contextFor(document) {
  const window = { document, addEventListener() {}, removeEventListener() {}, innerWidth: 1200, innerHeight: 800 };
  const context = vm.createContext({ window, document, Host: { available: true },
    CustomEvent: class { constructor(type, options) { this.type = type; this.detail = options?.detail; } },
    setTimeout: () => 1, clearTimeout() {}, requestAnimationFrame() {}, cancelAnimationFrame() {},
    console, Math });
  window.Host = context.Host;
  window.I18n = { t: key => key };
  context.I18n = window.I18n;
  return context;
}

test('central capability state hides laptop and brightness nodes until supported', () => {
  const document = createDocumentHarness();
  const laptop = new FakeNode();
  const brightness = new FakeNode();
  const shared = new FakeNode();
  shared.setAttribute('data-vm-laptop-only', '');
  document.registerSelector('[data-vm-laptop-only]', [laptop, shared]);
  document.registerSelector('[data-vm-brightness-only]', [brightness, shared]);
  const context = contextFor(document);
  const { api } = createRouter({ win: context.window, doc: document, Host: context.Host });

  api.syncLaptopOnly();
  assert.equal(document.documentElement.dataset.vmHasBattery, 'unknown');
  assert.equal(laptop.style.display, 'none');
  assert.equal(laptop.getAttribute('aria-hidden'), 'true');
  api.state.hasBattery = false;
  api.setBrightnessSupport(false);
  assert.equal(document.documentElement.dataset.vmHasBattery, 'false');
  assert.equal(document.documentElement.dataset.vmBrightness, 'unsupported');
  assert.equal(brightness.style.display, 'none');
  assert.equal(brightness.classList.contains('hidden'), true);

  api.setBrightnessSupport(true);
  assert.equal(shared.style.display, 'none');
  assert.equal(shared.getAttribute('aria-hidden'), 'true');

  api.state.hasBattery = true;
  api.syncLaptopOnly();
  assert.equal(laptop.style.display, '');
  assert.equal(brightness.style.display, '');
});

test('brightness buttons step by ten and show the real host value', async () => {
  const document = createDocumentHarness();
  const slider = document.registerId(new FakeNode({ id: 'vm-brightness-range' }));
  const output = document.registerId(new FakeNode({ id: 'vm-brightness-value' }));
  const increase = document.registerId(new FakeNode({ id: 'vm-brightness-increase' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-decrease' }));
  const context = contextFor(document);
  const calls = [];
  let timer;
  context.setTimeout = callback => { timer = callback; return 1; };
  context.Host.call = async (name, payload) => {
    calls.push({ name, payload });
    return name === 'getDisplayBrightness' ? { supported: true, percent: 37 } : { supported: true, percent: 45 };
  };
  run('sections/overview/brightness.js', context);
  document.dispatchEvent(event('voltuiready'));
  document.dispatchEvent(event('DOMContentLoaded'));
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(output.textContent, '37%');
  increase.dispatchEvent(event('click'));
  assert.equal(output.textContent, '47%');
  await timer();
  assert.equal(output.textContent, '45%');
  assert.equal(calls.at(-1).name, 'setDisplayBrightness');
  assert.equal(calls.at(-1).payload.percent, 47);
  assert.equal(slider.value, '45');
});

test('brightness applies a value fetched before the overview card is rendered', async () => {
  const document = createDocumentHarness();
  const context = contextFor(document);
  context.Host.call = async name => {
    assert.equal(name, 'getDisplayBrightness');
    return { supported: true, percent: 37 };
  };
  run('sections/overview/brightness.js', context);
  document.dispatchEvent(event('DOMContentLoaded'));
  await new Promise(resolve => setImmediate(resolve));

  const slider = document.registerId(new FakeNode({ id: 'vm-brightness-range' }));
  const output = document.registerId(new FakeNode({ id: 'vm-brightness-value' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-increase' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-decrease' }));
  document.dispatchEvent(event('voltuiready'));

  assert.equal(slider.value, '37');
  assert.equal(output.textContent, '37%');

  const rerenderedSlider = document.registerId(new FakeNode({ id: 'vm-brightness-range' }));
  const rerenderedOutput = document.registerId(new FakeNode({ id: 'vm-brightness-value' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-increase' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-decrease' }));
  document.dispatchEvent(event('voltuiready'));
  assert.equal(rerenderedSlider.value, '37');
  assert.equal(rerenderedOutput.textContent, '37%');
  assert.equal(rerenderedSlider.listenerCount('input'), 1);
});

test('brightness refresh does not override a pending or in-flight set', async () => {
  const document = createDocumentHarness();
  const slider = document.registerId(new FakeNode({ id: 'vm-brightness-range' }));
  const output = document.registerId(new FakeNode({ id: 'vm-brightness-value' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-increase' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-decrease' }));
  const context = contextFor(document);
  const windowEvents = new Map();
  context.window.addEventListener = (name, handler) => windowEvents.set(name, handler);
  let timer;
  let resolveSet;
  let getCalls = 0;
  context.setTimeout = callback => { timer = callback; return 1; };
  context.Host.call = async (name) => {
    if (name === 'getDisplayBrightness') {
      getCalls++;
      return { supported: true, percent: 37 };
    }
    return new Promise(resolve => { resolveSet = resolve; });
  };
  run('sections/overview/brightness.js', context);
  document.dispatchEvent(event('voltuiready'));
  await new Promise(resolve => setImmediate(resolve));
  const initialGets = getCalls;

  slider.value = '70';
  slider.dispatchEvent(event('input'));
  windowEvents.get('focus')();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(getCalls, initialGets);
  assert.equal(output.textContent, '70%');

  const setPromise = timer();
  windowEvents.get('focus')();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(getCalls, initialGets);
  assert.equal(output.textContent, '70%');
  resolveSet({ supported: true, percent: 68 });
  await setPromise;
  assert.equal(output.textContent, '68%');
});

test('brightness handles rejected setDisplayBrightness and fallback refresh without unhandled rejections', async () => {
  const document = createDocumentHarness();
  const slider = document.registerId(new FakeNode({ id: 'vm-brightness-range' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-value' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-increase' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-decrease' }));
  const context = contextFor(document);
  const errors = [];
  let timer;
  context.console = { error: (...args) => errors.push(args[0]) };
  context.setTimeout = callback => { timer = callback; return 1; };
  context.Host.call = async () => { throw new Error('rpc_failed'); };

  run('sections/overview/brightness.js', context);
  document.dispatchEvent(event('voltuiready'));
  await new Promise(resolve => setImmediate(resolve));
  slider.value = '55';
  slider.dispatchEvent(event('input'));
  await timer();
  await new Promise(resolve => setImmediate(resolve));

  assert.equal(document.documentElement.dataset.vmBrightness, 'unknown');
  assert.ok(errors.includes('getDisplayBrightness failed'));
  assert.ok(errors.includes('setDisplayBrightness failed'));
});

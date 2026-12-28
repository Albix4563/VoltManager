import test from 'node:test';
import assert from 'node:assert/strict';
import { installBrowser } from './helpers/browser-env.mjs';
import { event, FakeNode } from './helpers/dom-harness.mjs';
import { createRouter } from '../src/VoltManager/wwwroot/js/core/router.js';
import { installBridge, Host } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { ui } from '../src/VoltManager/wwwroot/js/core/ui.js';
import { initBrightness } from '../src/VoltManager/wwwroot/js/sections/overview/brightness.js';

function setupBrightness(t, { timers = true } = {}) {
  const env = installBrowser({ timers });
  t.after(env.restore);
  for (const key of Object.keys(ui)) delete ui[key];
  installBridge();
  Host.available = true;
  const i18n = createI18n({ surface: 'dashboard', load: async () => ({}), storage: env.localStorage, warn() {} });
  i18n.t = key => key;
  i18n.feature = (_ns, key) => key;
  i18n.ready.catch(() => {});
  return env;
}

test('central capability state hides laptop and brightness nodes until supported', (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  const { document } = env;
  const laptop = new FakeNode();
  const brightness = new FakeNode();
  const shared = new FakeNode();
  shared.setAttribute('data-vm-laptop-only', '');
  document.registerSelector('[data-vm-laptop-only]', [laptop, shared]);
  document.registerSelector('[data-vm-brightness-only]', [brightness, shared]);
  const { api } = createRouter({ win: env.window, doc: document, Host: { available: true } });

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

test('brightness buttons step by ten and show the real host value', async (t) => {
  const env = setupBrightness(t, { timers: true });
  const { document } = env;
  const slider = document.registerId(new FakeNode({ id: 'vm-brightness-range', value: '30' }));
  const output = document.registerId(new FakeNode({ id: 'vm-brightness-value' }));
  const increase = document.registerId(new FakeNode({ id: 'vm-brightness-increase' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-decrease' }));
  const calls = [];
  Host.call = async (name, payload) => {
    calls.push({ name, payload });
    return name === 'getDisplayBrightness' ? { supported: true, percent: 37 } : { supported: true, percent: 45 };
  };
  initBrightness();
  document.dispatchEvent(event('voltuiready'));
  document.dispatchEvent(event('DOMContentLoaded'));
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(output.textContent, '37%');
  increase.dispatchEvent(event('click'));
  assert.equal(output.textContent, '47%');
  env.fireFirstDelay(150);
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(output.textContent, '45%');
  assert.equal(calls.at(-1).name, 'setDisplayBrightness');
  assert.equal(calls.at(-1).payload.percent, 47);
  assert.equal(slider.value, '45');
});

test('brightness applies a value fetched before the overview card is rendered', async (t) => {
  const env = setupBrightness(t, { timers: false });
  const { document } = env;
  Host.call = async name => {
    assert.equal(name, 'getDisplayBrightness');
    return { supported: true, percent: 37 };
  };
  initBrightness();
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

test('brightness refresh does not override a pending or in-flight set', async (t) => {
  const env = setupBrightness(t, { timers: true });
  const { document } = env;
  const slider = document.registerId(new FakeNode({ id: 'vm-brightness-range' }));
  const output = document.registerId(new FakeNode({ id: 'vm-brightness-value' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-increase' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-decrease' }));
  let resolveSet;
  let getCalls = 0;
  Host.call = async (name) => {
    if (name === 'getDisplayBrightness') {
      getCalls++;
      return { supported: true, percent: 37 };
    }
    return new Promise(resolve => { resolveSet = resolve; });
  };
  initBrightness();
  document.dispatchEvent(event('voltuiready'));
  await new Promise(resolve => setImmediate(resolve));
  const initialGets = getCalls;

  slider.value = '70';
  slider.dispatchEvent(event('input'));
  env.emitWindow('focus');
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(getCalls, initialGets);
  assert.equal(output.textContent, '70%');

  env.fireFirstDelay(150);
  await new Promise(resolve => setImmediate(resolve));
  env.emitWindow('focus');
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(getCalls, initialGets);
  assert.equal(output.textContent, '70%');
  resolveSet({ supported: true, percent: 68 });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(output.textContent, '68%');
});

test('brightness handles rejected setDisplayBrightness and fallback refresh without unhandled rejections', async (t) => {
  const env = setupBrightness(t, { timers: true });
  const { document } = env;
  const slider = document.registerId(new FakeNode({ id: 'vm-brightness-range' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-value' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-increase' }));
  document.registerId(new FakeNode({ id: 'vm-brightness-decrease' }));
  const errors = [];
  const origError = console.error;
  console.error = (...args) => errors.push(args[0]);
  t.after(() => { console.error = origError; });
  Host.call = async () => { throw new Error('rpc_failed'); };

  initBrightness();
  document.dispatchEvent(event('voltuiready'));
  await new Promise(resolve => setImmediate(resolve));
  slider.value = '55';
  slider.dispatchEvent(event('input'));
  env.fireFirstDelay(150);
  await new Promise(resolve => setImmediate(resolve));
  await new Promise(resolve => setImmediate(resolve));

  assert.equal(document.documentElement.dataset.vmBrightness, 'unknown');
  assert.ok(errors.includes('getDisplayBrightness failed'));
});

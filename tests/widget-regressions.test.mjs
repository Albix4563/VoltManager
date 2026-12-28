import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { startWidgetRuntime } from '../src/VoltManager/wwwroot/js/widgets-runtime/main.js';
import { createActionsWidget } from '../src/VoltManager/wwwroot/js/widgets-runtime/renderers/actions.js';
import { parseScheduleState } from '../src/VoltManager/wwwroot/js/sections/automations/scheduled.js';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';

const root = new URL('../', import.meta.url);
const read = path => readFileSync(new URL(path, root), 'utf8');

const widgetHtml = read('src/VoltManager/wwwroot/widgets.html');
const widgetManager = read('src/VoltManager/Features/Widgets/WidgetBroadcaster.cs');
const bridgeEvents = read('src/VoltManager/WebView/BridgeEventNames.cs');

test('scheduled power UI normalizes bridge enum casing', (t) => {
  const futureUtc = new Date(Date.now() + 60000).toISOString();
  const rel = parseScheduleState({ enabled: true, mode: 'Relative', action: 'Sleep', executeAtUtc: futureUtc, delayMinutes: 1 });
  assert.equal(rel?.mode, 'relative');
  assert.equal(rel?.action, 'sleep');
  const daily = parseScheduleState({ enabled: true, mode: 'Daily', action: 'Restart', dailyTime: '08:30' });
  assert.deepEqual(daily, { enabled: true, mode: 'daily', action: 'restart', dailyTime: '08:30' });

  const env = installBrowser({ timers: false });
  t.after(env.restore);
  const timerBox = env.document.registerId(new FakeNode({ id: 'action-timer' }));
  const timerLabel = env.document.registerId(new FakeNode({ id: 'action-timer-label' }));
  const timerControls = env.document.registerId(new FakeNode({ id: 'action-timer-controls' }));
  env.document.registerId(new FakeNode({ id: 'action-grid' }));
  const handlers = new Map();
  const widget = createActionsWidget({
    doc: env.document, win: env.window, size: 'medium',
    state: { keepAwake: false, settingKeepAwake: false },
    Host: {
      available: false,
      on(name, fn) { (handlers.get(name) || handlers.set(name, []).get(name)).push(fn); },
      call: () => Promise.resolve({}),
    },
    mount() {},
    timers: { setInterval: () => 1, clearInterval() {}, setTimeout: () => 1 },
  });
  widget.start();
  t.after(() => widget.dispose());

  for (const fn of handlers.get('scheduledPowerActionChanged') || []) {
    fn({ enabled: true, mode: 'Daily', action: 'Restart', dailyTime: '09:15' });
  }
  assert.equal(timerBox.dataset.on, 'true');
  assert.equal(timerLabel.textContent, 'Restart in');
  assert.match(timerControls.innerHTML, /09:15/);

  for (const fn of handlers.get('scheduledPowerActionChanged') || []) {
    fn({ enabled: true, mode: 'Relative', action: 'Sleep', executeAtUtc: futureUtc });
  }
  assert.equal(timerLabel.textContent, 'Sleep in');
});

test('widgets resolve auto animation level and receive live setting changes', async (t) => {
  assert.match(widgetHtml, /type="module" src="js\/widgets-runtime\/main\.js/);
  const env = installBrowser({ url: 'https://app.local/widgets.html?w=actions&s=medium', timers: false });
  t.after(env.restore);
  const widgetRoot = new FakeNode({ id: 'widget-root' });
  env.document.registerId(widgetRoot);

  const handlers = new Map();
  const Host = {
    available: true,
    on(name, fn) {
      if (!handlers.has(name)) handlers.set(name, []);
      handlers.get(name).push(fn);
    },
    call(method) {
      if (method === 'getSystemInfo') return Promise.resolve({ ramTotalGb: 4, logicalCores: 2 });
      if (method === 'getSettings') return Promise.resolve({ settings: { animationLevel: 'auto', font: 'inter' } });
      return Promise.resolve({});
    },
  };
  const i18n = { getLocale: () => 'en-GB', t: k => k, apply() {}, initFromSettings: async () => {} };

  const runtime = await startWidgetRuntime({
    win: env.window,
    doc: env.document,
    Host,
    i18n,
    loadRenderer: async () => () => ({ start() {}, dispose() {} }),
  });
  t.after(() => runtime.dispose());

  // Flush getSystemInfo and getSettings promise chains.
  await new Promise(resolve => setImmediate(resolve));

  assert.equal(env.document.documentElement.dataset.hwTier, 'lite');
  assert.equal(env.document.documentElement.dataset.anim, 'low');
  assert.equal(env.document.documentElement.dataset.animationLevel, 'low');

  for (const fn of handlers.get('animationLevelChanged') || []) fn({ level: 'high' });
  assert.equal(env.document.documentElement.dataset.anim, 'high');
  assert.equal(env.document.documentElement.dataset.animationLevel, 'high');

  assert.match(widgetManager, /PushEvent\(BridgeEventNames\.AnimationLevelChanged, data\)/);
  assert.match(bridgeEvents, /AnimationLevelChanged = "animationLevelChanged"/);
});

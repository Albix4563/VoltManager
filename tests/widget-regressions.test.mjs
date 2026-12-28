import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { startWidgetRuntime } from '../src/VoltManager/wwwroot/js/widgets-runtime/main.js';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';

const root = new URL('../', import.meta.url);
const read = path => readFileSync(new URL(path, root), 'utf8');

const app = read('src/VoltManager/wwwroot/js/sections/automations/scheduled.js');
const widgetHtml = read('src/VoltManager/wwwroot/widgets.html');
const actionsRenderer = read('src/VoltManager/wwwroot/js/widgets-runtime/renderers/actions.js');
const widgetManager = read('src/VoltManager/Features/Widgets/WidgetBroadcaster.cs');
const bridgeEvents = read('src/VoltManager/WebView/BridgeEventNames.cs');

test('scheduled power UI normalizes bridge enum casing', () => {
  assert.match(app, /String\(state\.action \|\| ''\)\.toLowerCase\(\)/);
  assert.match(app, /String\(state\.mode \|\| ''\)\.toLowerCase\(\)/);
  assert.doesNotMatch(app, /state\.(?:action|mode) === '(?:Sleep|Restart|Relative|Daily)'/);
  assert.match(actionsRenderer, /String\(action \|\| ''\)\.toLowerCase\(\)/);
  assert.match(actionsRenderer, /String\(scheduleState\.mode \|\| ''\)\.toLowerCase\(\) === 'daily'/);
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

import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const root = new URL('../', import.meta.url);
const read = path => readFileSync(new URL(path, root), 'utf8');

const app = read('src/VoltManager/wwwroot/js/sections/automations/scheduled.js');
const widgetHtml = read('src/VoltManager/wwwroot/widgets.html');
const widgetEntry = read('src/VoltManager/wwwroot/js/widgets-runtime/main.js');
const actionsRenderer = read('src/VoltManager/wwwroot/js/widgets-runtime/renderers/actions.js');
const launcherRenderer = read('src/VoltManager/wwwroot/js/widgets-runtime/renderers/launcher.js');
const widgetManager = read('src/VoltManager/Features/Widgets/WidgetBroadcaster.cs');
const bridgeEvents = read('src/VoltManager/WebView/BridgeEventNames.cs');

test('scheduled power UI normalizes bridge enum casing', () => {
  assert.match(app, /String\(state\.action \|\| ''\)\.toLowerCase\(\)/);
  assert.match(app, /String\(state\.mode \|\| ''\)\.toLowerCase\(\)/);
  assert.doesNotMatch(app, /state\.(?:action|mode) === '(?:Sleep|Restart|Relative|Daily)'/);
  assert.match(actionsRenderer, /String\(action \|\| ''\)\.toLowerCase\(\)/);
  assert.match(actionsRenderer, /String\(scheduleState\.mode \|\| ''\)\.toLowerCase\(\) === 'daily'/);
});

test('launcher toast cancels a pending fade hide before showing a new result', () => {
  assert.match(launcherRenderer, /timers\.clearTimeout\(toastHideTimer\)/);
  assert.match(launcherRenderer, /toastHideTimer = timers\.setTimeout\(\(\) => \{/);
});

test('widgets resolve auto animation level and receive live setting changes', () => {
  assert.match(widgetHtml, /type="module" src="js\/widgets-runtime\/main\.js/);
  const helperIndex = widgetEntry.indexOf("import('../core/animation-level.js')");
  const runtimeStartIndex = widgetEntry.indexOf('await startWidgetRuntime()');
  assert.ok(helperIndex >= 0 && helperIndex < runtimeStartIndex);
  assert.match(widgetEntry, /win\.VoltAnimationLevel\.classifyHardwareTier\(info\.ramTotalGb, info\.logicalCores\)/);
  assert.match(widgetEntry, /win\.VoltAnimationLevel\.resolveLevel\(state\.animationSetting, state\.animationHardwareTier\)/);
  assert.match(widgetEntry, /Host\.call\('getSystemInfo'\)\.then\(applyAnimationHardware\)/);
  assert.match(widgetEntry, /Host\.on\('animationLevelChanged'/);
  assert.match(widgetEntry, /dataset\.anim = resolved/);
  assert.match(widgetEntry, /dataset\.animationLevel = resolved/);
  assert.match(widgetManager, /PushEvent\(BridgeEventNames\.AnimationLevelChanged, data\)/);
  assert.match(bridgeEvents, /AnimationLevelChanged = "animationLevelChanged"/);
});

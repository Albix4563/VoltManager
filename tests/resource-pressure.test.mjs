import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const perfGuard = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/perf-guard.js', import.meta.url),
  'utf8'
);
const bridge = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/bridge.js', import.meta.url),
  'utf8'
);
const effectsJs = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/effects.js', import.meta.url),
  'utf8'
);
const effectsCss = readFileSync(
  new URL('../src/VoltManager/wwwroot/css/plancia.css', import.meta.url),
  'utf8'
);
const mainWindowHost = readFileSync(
  new URL('../src/VoltManager/MainWindow.xaml.cs', import.meta.url),
  'utf8'
);
const webViewTrayCoordinator = readFileSync(
  new URL('../src/VoltManager/Services/WebViewTrayCoordinator.cs', import.meta.url),
  'utf8'
);

test('same profile updates polling on focus and visibility changes without duplicate events', () => {
  const handlers = new Map();
  const events = [];
  const document = {
    documentElement: { dataset: {} },
    addEventListener() {},
    dispatchEvent(event) { events.push(event); },
  };
  const Host = { on(name, callback) { handlers.set(name, callback); } };
  const window = { Host };
  runInNewContext(perfGuard, {
    window, document, Host, console,
    CustomEvent: class { constructor(type, options) { this.type = type; this.detail = options.detail; } },
  });
  const emit = handlers.get('resourceProfileChanged');
  const active = { profile: 'full', uiActive: true, uiVisible: true, allowProcessPolling: true,
    processPollingIntervalMs: 3000, metricsIntervalMs: 1000, reducedEffects: false };
  emit(active);
  emit({ ...active });
  emit({ ...active, uiActive: false, processPollingIntervalMs: 10000, reducedEffects: true });
  assert.equal(document.documentElement.dataset.perf, 'lite');
  emit({ ...active, uiVisible: false, allowProcessPolling: false, processPollingIntervalMs: 0 });
  emit(active);
  assert.equal(document.documentElement.dataset.perf, '');
  const changes = events.filter(event => event.type === 'resourceprofilechange');
  assert.deepEqual(changes.map(event => event.detail.processPollingIntervalMs), [3000, 10000, 0, 3000]);
});

test('frontend consumes one host resource profile signal', () => {
  assert.match(perfGuard, /Host\.on\(['"]resourceProfileChanged['"]/);
  assert.match(perfGuard, /dataset\.resourceProfile/);
  assert.match(perfGuard, /resourceprofilechange/);
});

test('gaming workload and critical profiles reuse the proven lite rendering path', () => {
  assert.match(perfGuard, /state\.reducedEffects/);
  assert.match(perfGuard, /profile === 'gaming' \|\| profile === 'workload' \|\| profile === 'critical'/);
  assert.match(perfGuard, /dataset\.perf\s*=\s*effectiveLite \? 'lite'/);
  assert.doesNotMatch(effectsJs,/requestAnimationFrame|setInterval|dataset\.perf/);
  assert.match(effectsCss,/transition:\s*none\s*!important/);
});

test('top-process RPC is elastic while safety RPCs remain ungated', () => {
  assert.match(bridge, /method === 'getTopProcesses'/);
  assert.match(bridge, /allowProcessPolling === false/);
  assert.match(bridge, /processPollingIntervalMs/);
  assert.match(bridge, /return rawCall\(method, payload(?:, options && options\.timeoutMs)?\)/);
});

test('WebView lifecycle combines suspend-resume with adaptive memory target levels', () => {
  assert.match(mainWindowHost, /private void UpdateWebViewVisibility\(\)[\s\S]*?_webViewTray\.SetVisible\(false\);[\s\S]*?ShowFromTrayWithFeedbackAsync\(activateWindow: false\);/);
  assert.match(webViewTrayCoordinator, /await _surface\.SuspendAsync\(epoch\)/);
  assert.match(webViewTrayCoordinator, /_surface\.Resume\(\)/);
  assert.match(mainWindowHost, /core\.MemoryUsageTargetLevel = target;/);
  assert.match(mainWindowHost, /CoreWebView2MemoryUsageTargetLevel\.Low[\s\S]*?CoreWebView2MemoryUsageTargetLevel\.Normal/);
  assert.doesNotMatch(webViewTrayCoordinator, /MemoryUsageTargetLevel/);
  assert.doesNotMatch(mainWindowHost + webViewTrayCoordinator, /SetWebViewMemoryLevel/);
});

test('tray lifecycle does not trim the host or WebView working sets', () => {
  assert.doesNotMatch(mainWindowHost, /ScheduleWorkingSetTrim|TrimParkedWorkingSets/);
});

test('tray lifecycle keeps the dashboard loaded and restores WebView before showing it', () => {
  assert.match(mainWindowHost, /private void UpdateWebViewVisibility\(\)[\s\S]*?_webViewTray\.SetVisible\(false\);[\s\S]*?ShowFromTrayWithFeedbackAsync\(activateWindow: false\);/);
  assert.match(mainWindowHost, /private void HideToTray\(\)\s*=> _webViewTray\.HideToTray\(\);/);
  assert.match(mainWindowHost, /WebView\.Visibility = visible \? Visibility\.Visible : Visibility\.Hidden;/);
  assert.match(mainWindowHost, /bool suspended = await core\.TrySuspendAsync\(\);/);
  assert.match(webViewTrayCoordinator, /HideToTray\(\)[\s\S]*?_surface\.SetWebViewVisible\(false\);[\s\S]*?StartSuspend\(epoch\);/);
  assert.match(webViewTrayCoordinator, /RestoreVisibleAsync[\s\S]*?_surface\.Resume\(\);[\s\S]*?_surface\.SetWebViewVisible\(true\);[\s\S]*?_surface\.ShowAndActivateWindow\(\);/);
  assert.doesNotMatch(webViewTrayCoordinator, /NavigateBlank|ScheduleTrayTeardown|about:blank/);
});

test('idle views do not animate and async native work retains a readable progress status', () => {
  assert.match(effectsCss,/body \*::after\s*\{[^}]*animation:\s*none\s*!important/);
  const advanced = readFileSync(new URL('../src/VoltManager/wwwroot/js/advanced.js',import.meta.url),'utf8');
  assert.match(advanced,/id="adv-loading" role="status"/);
  assert.match(advanced,/plancia_loading/);
});

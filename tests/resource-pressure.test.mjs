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
const effectsCss = readFileSync(
  new URL('../src/VoltManager/wwwroot/css/effects.css', import.meta.url),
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
  assert.match(effectsCss, /data-perf="lite"/);
});

test('top-process RPC is elastic while safety RPCs remain ungated', () => {
  assert.match(bridge, /method === 'getTopProcesses'/);
  assert.match(bridge, /allowProcessPolling === false/);
  assert.match(bridge, /processPollingIntervalMs/);
  assert.match(bridge, /return rawCall\(method, payload(?:, options && options\.timeoutMs)?\)/);
});

test('ordinary visibility still uses soft suspend-resume and adaptive memory target levels', () => {
  assert.match(mainWindowHost, /private void UpdateWebViewVisibility\(\)[\s\S]*?_webViewTray\.SetVisible\(visible\);/);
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

test('mounted tray hide parks the dashboard; cold retirement disposes only its owned control', () => {
  const xaml = readFileSync(new URL('../src/VoltManager/MainWindow.xaml', import.meta.url), 'utf8');
  assert.doesNotMatch(xaml, /<[^>]*WebView2\b/);
  const hide = webViewTrayCoordinator.match(/public void HideToTray\([^)]*\)[\s\S]*?\n    }/)[0];
  const retire = hide.indexOf('EndDashboardGeneration();');
  assert.ok(retire > 0, 'unmounted, failed or interrupted controllers must still retire');
  const warm = hide.slice(0, retire);
  assert.match(warm, /_surface\.MountedDashboard[\s\S]*?_surface\.SetWebViewVisible\(false\)[\s\S]*?_surface\.HideWindow\(\)[\s\S]*?return;/);
  assert.doesNotMatch(warm, /ReleaseDashboard|\.Dispose\(\)/);
  const release = mainWindowHost.match(/private void ReleaseDashboardControl\(\)[\s\S]*?\n    }/)[0];
  assert.match(release, /WebView = null/);
  assert.match(release, /RetireDashboardCore\(\);/);
  assert.match(release, /RootGrid\.Children\.Remove\(retired\);[\s\S]+retired\.Dispose\(\);/);
  assert.doesNotMatch(release, /_app\.(Widgets|RecoverWebViewEnvironment)|\.Kill\(/);
  // A soft hide retains that very same control; no discard timer on either path.
  assert.match(mainWindowHost, /await core\.TrySuspendAsync\(\)/);
  assert.doesNotMatch(webViewTrayCoordinator, /NavigateBlank|ScheduleTrayTeardown|about:blank/);
});

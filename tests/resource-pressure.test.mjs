import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { readMainWindow } from './backend-source.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { initPerfGuard } from '../src/VoltManager/wwwroot/js/core/perf-guard.js';
import { getResourceProfile } from '../src/VoltManager/wwwroot/js/core/state.js';
import { installBrowser } from './helpers/browser-env.mjs';

const effectsCss = readFileSync(
  new URL('../src/VoltManager/wwwroot/css/theme.css', import.meta.url),
  'utf8'
);
const mainWindowHost = readMainWindow();
const webViewTrayCoordinator = readFileSync(
  new URL('../src/VoltManager/WebView/WebViewTrayCoordinator.cs', import.meta.url),
  'utf8'
);

test('same profile updates polling on focus and visibility changes without duplicate events', (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  const { document } = env;
  installBridge();
  initPerfGuard();
  const emit = data => env.respond({ event: 'resourceProfileChanged', data });
  const active = { profile: 'full', uiActive: true, uiVisible: true, allowProcessPolling: true,
    processPollingIntervalMs: 3000, metricsIntervalMs: 1000, reducedEffects: false };
  emit(active);
  emit({ ...active });
  emit({ ...active, uiActive: false, processPollingIntervalMs: 10000, reducedEffects: true });
  assert.equal(document.documentElement.dataset.perf, 'lite');
  emit({ ...active, uiVisible: false, allowProcessPolling: false, processPollingIntervalMs: 0 });
  emit(active);
  assert.equal(document.documentElement.dataset.perf, '');
  const changes = env.documentEvents.filter(event => event.type === 'resourceprofilechange');
  assert.deepEqual(changes.map(event => event.detail.processPollingIntervalMs), [3000, 10000, 0, 3000]);
});

test('frontend consumes one host resource profile signal', (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  installBridge();
  initPerfGuard();
  const payload = {
    profile: 'gaming',
    uiActive: true,
    uiVisible: true,
    reducedEffects: true,
    allowProcessPolling: false,
    processPollingIntervalMs: 0,
    metricsIntervalMs: 2000,
  };
  env.respond({ event: 'resourceProfileChanged', data: payload });
  assert.equal(env.document.documentElement.dataset.resourceProfile, 'gaming');
  assert.equal(env.document.documentElement.dataset.perf, 'lite');
  assert.deepEqual(getResourceProfile(), payload);
  const events = env.documentEvents.filter(e => e.type === 'resourceprofilechange');
  assert.equal(events.length, 1);
  assert.deepEqual(events[0].detail, payload);
});

test('gaming workload and critical profiles reuse the proven lite rendering path', (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  installBridge();
  initPerfGuard();
  for (const profile of ['gaming', 'workload', 'critical']) {
    env.respond({ event: 'resourceProfileChanged', data: { profile, reducedEffects: false } });
    assert.equal(env.document.documentElement.dataset.resourceProfile, profile);
    assert.equal(env.document.documentElement.dataset.perf, 'lite');
  }
  env.respond({ event: 'resourceProfileChanged', data: { profile: 'full', reducedEffects: false } });
  assert.equal(env.document.documentElement.dataset.perf, '');
  assert.match(effectsCss, /data-perf="lite"/);
});

test('top-process RPC is elastic while safety RPCs remain ungated', async (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  installBridge();
  initPerfGuard();
  env.respond({
    event: 'resourceProfileChanged',
    data: { profile: 'gaming', allowProcessPolling: false, processPollingIntervalMs: 0 },
  });
  const cached = await env.window.Host.call('getTopProcesses', { count: 8 });
  assert.deepEqual(cached, []);
  assert.equal(env.sent.length, 0);

  const safety = env.window.Host.call('setKeepAwake', { enabled: true });
  assert.equal(env.sent.length, 1);
  assert.equal(env.sent[0].method, 'setKeepAwake');
  env.respond({ id: env.sent[0].id, ok: true, result: { enabled: true } });
  assert.deepEqual(await safety, { enabled: true });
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
  const xaml = readFileSync(new URL('../src/VoltManager/Shell/MainWindow.xaml', import.meta.url), 'utf8');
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

test('motion stops under real load, not on a PC that always runs the balanced profile', (t) => {
  const env = installBrowser({ hasWebView: true });
  t.after(env.restore);
  installBridge();
  initPerfGuard();
  const { dataset } = env.document.documentElement;
  const emit = data => env.respond({ event: 'resourceProfileChanged', data });

  emit({ profile: 'balanced', reducedEffects: true, uiActive: true });
  assert.equal(dataset.perf, 'lite');
  assert.equal(dataset.motion, undefined);
  emit({ profile: 'balanced', reducedEffects: true, uiActive: false });
  assert.equal(dataset.motion, 'idle');
  for (const profile of ['gaming', 'workload', 'critical']) {
    emit({ profile, reducedEffects: true, uiActive: true });
    assert.equal(dataset.motion, 'still');
  }
  emit({ profile: 'balanced', reducedEffects: true, uiActive: true });
  env.respond({ event: 'metrics', data: { ramPct: 90 } });
  assert.equal(dataset.motion, 'still');
  env.respond({ event: 'metrics', data: { ramPct: 60 } });
  assert.equal(dataset.motion, undefined);
});

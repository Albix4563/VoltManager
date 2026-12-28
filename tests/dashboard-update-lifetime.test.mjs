import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { readMainWindow } from './backend-source.mjs';

const read = file => readFileSync(new URL('../src/VoltManager/' + file, import.meta.url), 'utf8');

// Managed RPC tests exercise two dispatchers. These production wiring checks keep
// that scenario representative of the WPF entry points that create and retire them.
test('dashboard bridges reuse the window handler and only real shutdown ends its lifetime', () => {
  const main = readMainWindow();
  const owner = read('Features/Updates/MainWindow.ManualUpdates.cs');
  assert.match(main, /new HostBridge\([\s\S]*?dashboardUpdates:\s*DashboardManualUpdates\)/);
  assert.match(owner, /DashboardManualUpdates\s*=>\s*_dashboardManualUpdates\s*\?\?=[\s\S]*?RequestExitFromBridge,\s*_dashboardUpdateShutdown\.Token/);
  assert.equal(main.match(/StopDashboardManualUpdates\(\);/g)?.length, 1);
  assert.match(main, /internal void StopRuntime\(\)\s*\{[^}]*StopDashboardManualUpdates\(\);/);
  assert.match(read('WebView/BridgeHandlerFactory.cs'), /dashboardUpdates\s*\?\?\s*CreateUpdateHandler/);
});

test('download progress follows current subscribers, including queued posts after retirement', () => {
  const host = read('WebView/HostBridge.cs');
  const publisher = read('WebView/DashboardStatePublisher.cs');
  assert.match(read('Features/Updates/UpdateService.cs'), /progress\s*=>\s*DownloadProgress\?\.Invoke\(progress\)/);
  assert.match(publisher, /_updates\.DownloadProgress\s*\+=\s*OnDownloadProgress;\s*_lifetime\.RegisterDetach\(\(\)\s*=>\s*_updates\.DownloadProgress\s*-=\s*OnDownloadProgress\)/);
  assert.match(host, /_disposed\s*=\s*true;\s*_lifetime\.Dispose\(\);/);
  assert.match(publisher, /void Post\(\)\s*\{\s*if\s*\(IsStopped\s*\|\|\s*!ShouldDispatchEvent\(name, IsSurfaceVisible\)\)\s*return;\s*try\s*\{\s*_webView\.CoreWebView2\?\.PostWebMessageAsJson\(payload\)/);
});

test('Setup readiness becomes terminal only on a successful signal, before a reopened dashboard can launch another probe', () => {
  const owner = read('Features/Updates/MainWindow.UpdateReady.cs');
  const check = owner.slice(owner.indexOf('private async Task NotifyUpdateNavigationCompleted'), owner.indexOf('internal static bool IsConfirmedEvaluation'));
  assert.match(check.split('CallDevToolsProtocolMethodAsync')[0], /if\s*\([^)]*\b_updateReadySignaled\b[^)]*\|\|/);
  assert.match(check, /if\s*\(UpdateSessionProtocol\.TrySignalReady\(sessionId\)\)\s*\{\s*_updateReadySignaled\s*=\s*true;/);
  assert.equal(readMainWindow().match(/_updateReadySignaled\s*=/g)?.length, 1);
});

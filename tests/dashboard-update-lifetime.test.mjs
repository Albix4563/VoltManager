import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { readMainWindow } from './backend-source.mjs';

const read = file => readFileSync(new URL('../src/VoltManager/' + file, import.meta.url), 'utf8');

// Managed RPC tests exercise two dispatchers. These production wiring checks keep
// that scenario representative of the WPF entry points that create and retire them.
test('dashboard bridges reuse the window handler and only real shutdown ends its lifetime', () => {
  const main = readMainWindow();
  assert.match(main, /new HostBridge\([\s\S]*?dashboardUpdates:\s*_manualUpdates\.Handler\)/);
  assert.equal(main.match(/_manualUpdates\.Dispose\(\);/g)?.length, 1);
  assert.match(main, /internal void StopRuntime\(\)\s*\{[^}]*_manualUpdates\.Dispose\(\);/);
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

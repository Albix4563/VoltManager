import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { readMainWindow } from './backend-source.mjs';

const read = name => readFileSync(new URL('../src/VoltManager/' + name, import.meta.url), 'utf8');
const main = readMainWindow();
const theme = read('Shell/MainWindow.ThemeBootstrap.cs');
const method = (source, signature) => {
  const start = source.indexOf(signature);
  assert.notEqual(start, -1, signature);
  return source.slice(start, source.indexOf('\n    }', start));
};

// The native WPF control getter can throw after BrowserProcessExited. The recovery
// guard, teardown and pending layout cannot use it to discover who owns the event.
for (const [label, source, handler, init] of [
  ['dashboard', main, 'private void OnWebViewProcessFailed', 'private async Task<bool> WireWebViewCoreAsync'],
]) {
  test(label + ' binds and filters the managed sender before dispatching failures', () => {
    const failure = method(source, handler);
    assert.doesNotMatch(failure, /\.CoreWebView2\b/);
    assert.match(failure, /_webViewLifecycleBinding\.IsCurrent\(sender\)[^\n]*return;/);
    assert.match(failure, /case WebViewProcessFailureAction\.RecoverBrowser:/);
    assert.match(method(source, init), /_webViewLifecycleBinding\.Attach\(core\);[\s\S]+_navigationReady\.WaitAsync\(core,/);
  });
}

test('retiring the dashboard never needs a live WPF core getter', () => {
  for (const [source, sig] of [
    [main, 'private async Task RecoverWebViewBrowserAsync'], [main, 'internal void StopRuntime'],
    [theme, 'private async Task ResumeAppNavigationAfterThemeBootstrapAsync'],
  ]) assert.doesNotMatch(method(source, sig), /\.CoreWebView2\b/, sig);
  assert.match(method(main, 'private void RetireDashboardCore'), /_webViewLifecycleBinding\.Detach\(\);/);
  assert.match(method(main, 'private void OnWebViewProcessFailed'),
    /case WebViewProcessFailureAction\.RecoverBrowser:[\s\S]+RetireDashboardCore\(\);[\s\S]+HandleProcessFailureAsync/);
  assert.match(method(main, 'internal void StopRuntime'), /_webViewLifecycleBinding\.Dispose\(\)/);
});

test('every dashboard reveal changes the native bounds, then restores them', () => {
  assert.match(method(main, 'private WebView2 CreateDashboardControl'),
    /IsVisibleChanged \+=[\s\S]+if \(!control\.IsVisible\) return;[\s\S]+control\.Margin = new Thickness\(0, 0, 0, 1\);[\s\S]+control\.Margin = default;[\s\S]+RootGrid\.Children\.Insert/);
});

test('theme replay keeps the cache and retired-core guards', () => {
  const replay = method(theme, 'private async Task ResumeAppNavigationAfterThemeBootstrapAsync');
  assert.match(replay, /ReferenceEquals\(_themeBootstrapCore, core\)/);
  assert.match(replay, /_navigationReady\.CanNavigate\(core\)[\s\S]+core\.Navigate\(uri\)/);
});

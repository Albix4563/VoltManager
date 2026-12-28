import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { readMainWindow, readWidgetWindow } from './backend-source.mjs';

const read = name => readFileSync(new URL('../src/VoltManager/' + name, import.meta.url), 'utf8');
const main = readMainWindow(), widget = readWidgetWindow();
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
  ['widget', widget, 'private void OnWidgetProcessFailed', 'private async Task InitializeWebViewControlAsync'],
]) {
  test(label + ' binds and filters the managed sender before dispatching failures', () => {
    const failure = method(source, handler);
    assert.doesNotMatch(failure, /\.CoreWebView2\b/);
    assert.match(failure, /_webViewLifecycleBinding\.IsCurrent\(sender\)[^\n]*return;/);
    assert.match(failure, /case WebViewProcessFailureAction\.RecoverBrowser:/);
    assert.match(method(source, init), /_webViewLifecycleBinding\.Attach\(core\);[\s\S]+_navigationReady\.WaitAsync\(core,/);
  });
}

test('retiring a widget or dashboard never needs a live WPF core getter', () => {
  for (const [source, sig] of [
    [widget, 'private void StartWidgetBrowserRecovery'], [widget, 'private async Task ReplaceWidgetWebViewAsync'],
    [widget, 'protected override void OnClosed'], [widget, 'public void ApplyPlacement'],
    [main, 'private async Task RecoverWebViewBrowserAsync'], [main, 'internal void StopRuntime'],
    [theme, 'private async Task ResumeAppNavigationAfterThemeBootstrapAsync'],
  ]) assert.doesNotMatch(method(source, sig), /\.CoreWebView2\b/, sig);
  for (const [source, sig] of [
    [main, 'private void RetireDashboardCore'], [widget, 'private void StartWidgetBrowserRecovery'],
  ]) assert.match(method(source, sig), /_webViewLifecycleBinding\.Detach\(\);/);
  assert.match(method(main, 'private void OnWebViewProcessFailed'),
    /case WebViewProcessFailureAction\.RecoverBrowser:[\s\S]+RetireDashboardCore\(\);[\s\S]+HandleProcessFailureAsync/);
  assert.match(method(widget, 'protected override void OnClosed'), /_webViewLifecycleBinding\.Dispose\(\)/);
  assert.match(method(main, 'internal void StopRuntime'), /_webViewLifecycleBinding\.Dispose\(\)/);
});

test('theme replay keeps the cache and retired-core guards', () => {
  const replay = method(theme, 'private async Task ResumeAppNavigationAfterThemeBootstrapAsync');
  assert.match(replay, /ReferenceEquals\(_themeBootstrapCore, core\)/);
  assert.match(replay, /_navigationReady\.CanNavigate\(core\)[\s\S]+core\.Navigate\(uri\)/);
});

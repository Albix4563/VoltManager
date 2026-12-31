import assert from 'node:assert/strict';
import test from 'node:test';
import { readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode, event } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createRouterFeedback } from '../src/VoltManager/wwwroot/js/core/router-feedback.js';
import { initShell } from '../src/VoltManager/wwwroot/js/sections/overview/shell.js';

const html = readFileSync(new URL('../src/VoltManager/wwwroot/index.html', import.meta.url), 'utf8');

test('shell initialization leaves navigation click ownership to the router', (t) => {
  const env = installBrowser({ hasWebView: false });
  t.after(env.restore);
  installBridge();
  const nav = new FakeNode({ id: 'nav-list' });
  env.document.registerId(nav);

  initShell();

  assert.equal(nav.listenerCount('click'), 0, 'shell must not register a second nav-list click handler');
});

test('shell clicks do not inspect selectors belonging to the missing old power view', (t) => {
  const env = installBrowser({ hasWebView: false });
  t.after(env.restore);
  installBridge();
  initShell();
  const queries = [];
  env.document.dispatchEvent(event('click', {
    target: { closest(selector) { queries.push(selector); return null; } },
  }));
  assert.ok(!queries.some(selector => selector.startsWith('#view-power ')), queries.join(', '));
});

test('horizontal navigation uses its visible underline without a separate indicator node', () => {
  assert.equal(/\bid=["']nav-indicator["']/.test(html), false, 'must not render the retired indicator');
});

test('route feedback animates the visible heading only, even when supplied stale indicator geometry', () => {
  const animations = [];
  const node = (name, style) => ({ style,
    animate() { animations.push(name); return { cancel() {} }; },
  });
  const heading = node('heading');
  const removedIndicator = node('old indicator', { top: '9px' });
  const feedback = createRouterFeedback({
    win: {}, doc: {}, state: { view: 'monitoring' },
  });

  feedback.animateRoute({ querySelector: () => heading }, removedIndicator, 20);

  assert.deepEqual(animations, ['heading']);
});

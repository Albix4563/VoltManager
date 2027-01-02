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

function slideHarness(dataset, view, tab) {
  const played = [];
  const node = (name, left) => ({
    animate(frames, options) { played.push([name, frames[0].transform, options.pseudoElement]); return { cancel() {} }; },
    getBoundingClientRect: () => ({ left, top: 0, width: 116 }),
  });
  const heading = node('heading');
  const feedback = createRouterFeedback({
    win: { KeyframeEffect: class { get pseudoElement() { return null; } } },
    doc: { documentElement: { dataset } }, state: { view, subviews: { [view]: tab } },
  });
  return { played, feedback, node, target: { ...node('view'), querySelector: () => heading } };
}

test('a route change slides the underline and the view from the side of the chosen item', () => {
  const { played, feedback, node, target } = slideHarness({ anim: 'medium' }, 'settings', 'general');
  feedback.animateRoute(target, { left: 0, top: 0, width: 216 }, node('b', 200));
  feedback.animateRoute(target, { left: 200, top: 0, width: 116 }, node('a', 0));
  assert.deepEqual(played, [
    ['b', 'translateX(-200px) scaleX(2)', '::after'], ['view', 'translateX(12px)', undefined],
    ['a', 'translateX(200px) scaleX(1)', '::after'], ['view', 'translateX(-12px)', undefined],
  ]);
});

test('low animations, lite mode and the live process list move the heading only', () => {
  for (const [dataset, tab] of [[{ anim: 'low' }, 'hardware'], [{ perf: 'lite' }, 'hardware'], [{}, 'processes']]) {
    const { played, feedback, target } = slideHarness(dataset, 'monitoring', tab);
    feedback.animateRoute(target);
    feedback.slideIn(target);
    assert.deepEqual(played, [['heading', 'translateY(5px)', undefined]]);
  }
});

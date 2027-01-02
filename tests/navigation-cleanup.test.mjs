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
  const node = (name, left, labelWidth) => ({
    left,
    label: { offsetWidth: labelWidth, getBoundingClientRect() { return { left: 40, top: 10, width: this.offsetWidth, height: this.offsetWidth > 1 ? 20 : 1 }; }, animate(frames) { played.push([name + ' label', frames, undefined]); return { cancel() {} }; } },
    animate(frames, options) { played.push([name, frames[0].transform, options.pseudoElement]); return { cancel() {} }; },
    getBoundingClientRect() { return { left: this.left, top: 0, width: 100 }; },
    querySelector() { return this.label; },
  });
  const nav = { parts: [], current: null };
  const heading = node('heading');
  const feedback = createRouterFeedback({
    win: { KeyframeEffect: class { get pseudoElement() { return null; } } },
    doc: {
      hidden: false, documentElement: { dataset },
      querySelector: () => nav.current, querySelectorAll: () => nav.parts,
    },
    state: { view, subviews: { [view]: tab } },
    getComputedStyleFn: () => ({ left: '8px', width: '84px' }),
  });
  return { played, feedback, node, nav, target: { ...node('view'), querySelector: () => heading } };
}

test('a route change moves the top bar parts, opens the new label and slides the view', () => {
  const { played, feedback, node, nav, target } = slideHarness({ anim: 'medium' }, 'settings', 'general');
  const a = node('a', 0, 60);
  const b = node('b', 200, 1);
  Object.assign(nav, { parts: [a, b], current: a });

  const before = feedback.snapshotNav({ isTrusted: true });
  Object.assign(nav, { current: b });
  a.label.offsetWidth = 1;
  b.label.offsetWidth = 60;
  b.left = 140; // the previous label closed, so b moved left
  feedback.animateRoute(target, before);

  assert.deepEqual(played, [
    ['view', 'translateX(12px)', undefined],
    ['a label', [
      { width: '60px', height: '20px', clip: 'auto', transform: 'translate(29.5px, 9.5px)', clipPath: 'inset(0)', opacity: 1 },
      { width: '60px', height: '20px', clip: 'auto', transform: 'translate(29.5px, 9.5px)', clipPath: 'inset(0 100% 0 0)', opacity: 0 },
    ], undefined],
    ['b', 'translateX(60px)', undefined],
    ['b label', [{ clipPath: 'inset(0 100% 0 0)', opacity: 0 }, { clipPath: 'inset(0)', opacity: 1 }], undefined],
    // b itself starts at 200, so the line covers 200px to start under a.
    ['b', 'translateX(-200px) scaleX(1)', '::after'],
  ]);
});

test('low animations, real load and the live process list move the heading only', () => {
  for (const [dataset, tab] of [[{ anim: 'low' }, 'hardware'], [{ motion: 'still' }, 'hardware'], [{}, 'processes']]) {
    const { played, feedback, target } = slideHarness(dataset, 'monitoring', tab);
    if (tab === 'hardware') assert.equal(feedback.snapshotNav({ isTrusted: true }), null);
    feedback.animateRoute(target, null);
    feedback.slideIn(target);
    assert.deepEqual(played, [['heading', 'translateY(5px)', undefined]]);
  }
});

test('live meters glide outside real load and low level, never through layout properties', () => {
  const css = readFileSync(new URL('../src/VoltManager/wwwroot/css/components.css', import.meta.url), 'utf8');
  const rules = [...css.matchAll(/(html:not\(\[data-motion\], \[data-anim="low"\]\)[^{]*)\{([^}]*)\}/g)];
  assert.equal(rules.length, 3);
  for (const id of ['#ram-bar', '#disk-bar', '.vm-meter > span', '#cpu-ring', '#gpu-ring', '#plan-pill']) {
    assert.ok(rules.some(([, selector]) => selector.includes(id)), id);
  }
  for (const [, , body] of rules) assert.doesNotMatch(body, /\b(?:all|width|height|left|top)\b/);
});

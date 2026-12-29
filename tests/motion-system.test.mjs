import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as fx from '../src/VoltManager/wwwroot/js/core/effects.js';
import { initPerfGuard, effective } from '../src/VoltManager/wwwroot/js/core/perf-guard.js';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { wireThemeChooser, initThemeChooser } from '../src/VoltManager/wwwroot/js/sections/settings/theme-chooser.js';
import { installBrowser } from './helpers/browser-env.mjs';

const read = (path) => readFileSync(new URL(path, import.meta.url), 'utf8');

const motion = read('../src/VoltManager/wwwroot/css/tokens.css');
const redesign = read('../src/VoltManager/wwwroot/css/layout.css');
const polish = [
  read('../src/VoltManager/wwwroot/css/layout.css'),
  read('../src/VoltManager/wwwroot/css/components.css'),
].join('\n');
const indexHtml = read('../src/VoltManager/wwwroot/index.html');

test('shared motion tokens are loaded by the app surface', () => {
  for (const html of [indexHtml]) {
    assert.match(html, /css\/tokens\.css/);
  }

  const tokens = {
    '--vm-motion-fast': '120ms',
    '--vm-motion-base': '180ms',
    '--vm-motion-sidebar': '240ms',
    '--vm-motion-slow': '220ms',
    '--vm-motion-enter': '200ms',
    '--vm-motion-exit': '140ms',
    '--vm-motion-stagger': '30ms',
    '--vm-ease-standard': 'cubic-bezier(.25,.9,.3,1)',
    '--vm-ease-emphasized': 'cubic-bezier(.22,1,.36,1)',
    '--vm-ease-exit': 'cubic-bezier(.35,0,.25,1)',
  };

  for (const [name, value] of Object.entries(tokens)) {
    assert.ok(motion.includes(`${name}: ${value}`), `${name} should be ${value}`);
  }
});

function boot(t, ramTotalGb, logicalCores, animationLevel, reduced) {
  const work = { frames: 0, layouts: 0, timers: 0, styleReads: 0 };
  const env = installBrowser({ hasWebView: false, timers: false });
  t.after(env.restore);
  const { window: ctx, document: doc } = env;
  ctx.VoltSystemInfo = { ramTotalGb, logicalCores };
  ctx.__voltSettings = { animationLevel };
  ctx.matchMedia = () => ({ matches: reduced, addEventListener() {} });
  ctx.getComputedStyle = () => { work.styleReads++; return { getPropertyValue: () => '#3b82f6' }; };
  initPerfGuard();
  return { ctx, doc, work, fx, effective };
}

for (const [hardware, ram, cores] of [['low', 4, 2], ['mid', 8, 4], ['high', 32, 8]]) {
  for (const saved of ['auto', 'low', 'medium', 'high']) {
    for (const reduced of [false, true]) {
      test(`main readings and pointer input stay immediate: ${hardware} PC, saved ${saved}, reduced=${reduced}`, (t) => {
        const { ctx, doc, work, fx } = boot(t, ram, cores, saved, reduced);
        const card = { dataset: {}, classList: { add() {}, remove() {}, contains: c => c === 'glass-card' },
          style: { setProperty() {} }, getBoundingClientRect() { work.layouts++; return { left: 0, top: 0, width: 200, height: 100 }; },
          addEventListener() {}, removeEventListener() {} };
        const target = { closest: s => s.includes('.glass-card') ? card : null };
        for (const x of [10, 70, 120]) doc.dispatchEvent({ type: 'pointermove', target, clientX: x, clientY: 20 });
        for (const type of ['pointerdown', 'scroll', 'wheel']) doc.dispatchEvent({ type, target, clientX: 4, clientY: 12 });

        const circle = { style: {}, dataset: {}, closest: s => s === '.glass-card' ? card : null };
        const bar = { style: {}, dataset: {} };
        const pct = { textContent: '' };
        const watts = { textContent: '' };
        for (const [sample, label, load, paint, fraction] of [
          [-14, '0%', 'low', 'var(--vm-accent)', 0],
          [71.9, '72%', 'low', 'var(--vm-accent)', .719],
          [72, '72%', 'mid', '#ffc14a', .72],
          [89.8, '90%', 'mid', '#ffc14a', .898],
          [90, '90%', 'high', '#ff5a6a', .90],
          [199, '100%', 'high', '#ff5a6a', 1],
        ]) {
          fx.animateRing(circle, pct, sample);
          fx.animateBar(bar, sample);
          assert.equal(pct.textContent, label);
          assert.equal(card.dataset.load, load);
          assert.equal(circle.style.stroke, paint, 'low ring must follow the live CSS palette without another metric');
          assert.ok(Math.abs(Number(circle.style.strokeDashoffset) - 251.2 * (1-fraction)) <= .051, 'use the unrounded reading for ring geometry');
          assert.ok(Math.abs(Number(bar.style.transform.match(/^scaleX\((.+)\)$/)[1]) - fraction) < .00005, 'use the unrounded reading for bar geometry');
        }
        for (const [sample, text] of [[12.25, '+12.3 W'], [-12.25, '-12.3 W'], [0, '0.0 W']]) {
          fx.animateNumber(watts, sample, { signed: true, decimals: 1, suffix: ' W' });
          assert.equal(watts.textContent, text);
        }
        doc.dispatchEvent({ type: 'viewchange', detail: { view: 'monitoring', reorganized: true } });
        assert.equal(pct.textContent, '100%', 'returning to a route must not replay data from zero');
        assert.equal(effective(), saved === 'auto' ? (ram === 4 ? 'low' : 'medium') : saved,
          'the saved animation level remains unchanged');
        assert.deepEqual(work, { frames: 0, layouts: 0, timers: 0, styleReads: 0 });
      });
    }
  }
}

test('repeating a metric does not touch the live label, color, card level, ring or bar', (t) => {
  const { fx } = boot(t, 32, 8, 'high', false);
  let writes = 0;
  const watched = obj => new Proxy(obj, { set(o, k, v) { writes++; o[k] = v; return true; } });
  const card = { dataset: watched({}) };
  const circle = { style: watched({}), dataset: watched({}), closest: s => s === '.glass-card' ? card : null };
  const label = watched({ textContent: '' });
  const bar = { style: watched({}), dataset: watched({}) };
  fx.animateRing(circle, label, 66.7); fx.animateBar(bar, 66.7);
  const initial = writes;
  assert.ok(initial > 0);
  fx.animateRing(circle, label, 66.7); fx.animateBar(bar, 66.7);
  assert.equal(writes, initial);
});

test('responsive sidebar retains both accessible glyphs and the collapsed label geometry', () => {
  const toggleMarkup = indexHtml.match(/<button[^>]*id="btn-sidebar-toggle"[^>]*>[\s\S]*?<\/button>/)?.[0] || '';
  assert.match(toggleMarkup, /aria-expanded="true"/);
  assert.match(toggleMarkup, /aria-controls="side-nav"/);
  assert.match(toggleMarkup, /side-nav__toggle-glyph--collapse[^>]*aria-hidden="true"[^>]*>left_panel_close/);
  assert.match(toggleMarkup, /side-nav__toggle-glyph--expand[^>]*aria-hidden="true"[^>]*>left_panel_open/);
  assert.match(redesign, /body\.sidebar-collapsed\s+\.side-nav__toggle-glyph--collapse\s*\{[^}]*opacity:\s*0;/);
  assert.match(redesign, /body\.sidebar-collapsed\s+\.side-nav__toggle-glyph--expand\s*\{[^}]*opacity:\s*1;/);
  assert.match(polish, /scrollbar-gutter:\s*stable\s+both-edges/);
});

test('inline theme selector updates aria-checked, applies immediately, supports arrow keys, and syncs host events', async (t) => {
  const env = installBrowser({ timers: false });
  t.after(env.restore);
  const { window, document, localStorage, CustomEvent } = env;
  installBridge();
  const i18n = createI18n({
    surface: 'dashboard',
    load: loadSurfaceCatalogs,
    view: window,
    doc: document,
    storage: localStorage,
    Event: CustomEvent,
  });
  await i18n.ready;

  const makeButton = (choice) => {
    const attrs = { 'aria-checked': choice === 'blue' ? 'true' : 'false' };
    const listeners = new Map();
    return {
      dataset: { themeChoice: choice },
      tabIndex: choice === 'blue' ? 0 : -1,
      setAttribute(name, value) { attrs[name] = value; },
      getAttribute(name) { return attrs[name]; },
      addEventListener(type, fn) { listeners.set(type, fn); },
      click() { listeners.get('click')?.(); },
      focus() { document.activeElement = this; },
    };
  };

  const buttons = [makeButton('blue'), makeButton('black'), makeButton('white')];
  const selectorListeners = new Map();
  const selector = {
    id: 'theme-selector',
    dataset: {},
    querySelectorAll: () => buttons,
    addEventListener(type, fn) { selectorListeners.set(type, fn); },
  };
  document.registerId(selector);
  const origQueryAll = document.querySelectorAll;
  document.querySelectorAll = (sel) => sel === '[data-theme-choice]' ? buttons : origQueryAll.call(document, sel);
  t.after(() => { document.querySelectorAll = origQueryAll; });

  const applied = [];
  window.__voltThemeCatalog = {
    blue: { primary: '#2563EB' },
    black: { primary: '#2563EB' },
    white: { primary: '#2563EB' },
  };
  window.__voltThemeState = { themeColor: 'blue', palette: { primary: '#2563EB' } };
  window.VoltTheme = {
    normalize: v => (['blue', 'black', 'white'].includes(v) ? v : 'blue'),
    apply: (themeColor) => { applied.push(themeColor); return ['blue', 'black', 'white'].includes(themeColor) ? themeColor : 'blue'; },
  };

  const settings = { themeColor: 'blue' };
  initThemeChooser();
  wireThemeChooser(settings);
  assert.equal(buttons[0].getAttribute('aria-checked'), 'true');
  assert.equal(buttons[1].getAttribute('aria-checked'), 'false');

  buttons[2].click();
  assert.equal(settings.themeColor, 'white');
  assert.equal(buttons[2].getAttribute('aria-checked'), 'true');
  assert.equal(buttons[2].tabIndex, 0);
  assert.equal(buttons[0].tabIndex, -1);
  assert.equal(env.sent.at(-1).method, 'setThemeColor');
  assert.deepEqual(env.sent.at(-1).payload, { themeColor: 'white' });
  env.respond({ id: env.sent.at(-1).id, ok: true, result: { themeColor: 'white', palette: { primary: '#2563EB' } } });

  selectorListeners.get('keydown')({ key: 'ArrowLeft', target: buttons[2], preventDefault() {} });
  assert.equal(document.activeElement, buttons[1]);
  assert.equal(settings.themeColor, 'black');
  assert.equal(buttons[1].getAttribute('aria-checked'), 'true');

  env.respond({ event: 'themeChanged', data: { themeColor: 'blue', palette: { primary: '#2563EB' } } });
  assert.equal(buttons[0].getAttribute('aria-checked'), 'true');
  assert.ok(applied.includes('white') && applied.includes('black') && applied.includes('blue'));
});

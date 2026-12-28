import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { readWidgetWindow } from './backend-source.mjs';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const read = relative => fs.readFileSync(path.join(root, relative), 'utf8');

test('widget frontend supports solid, acrylic and transparent appearances', async (t) => {
  const css = read('src/VoltManager/wwwroot/css/widgets-runtime.css');
  const { APPEARANCE_MATERIALS, applyWidgetAppearance } = await import('../src/VoltManager/wwwroot/js/widgets-runtime/chrome.js');
  const { startWidgetRuntime } = await import('../src/VoltManager/wwwroot/js/widgets-runtime/main.js');

  assert.deepEqual(APPEARANCE_MATERIALS, ['solid', 'acrylic', 'transparent']);
  const env = installBrowser({ url: 'https://app.local/widgets.html?w=actions&s=medium', timers: false });
  t.after(env.restore);
  const root = new FakeNode({ id: 'widget-root' });
  const props = {};
  root.style.setProperty = (k, v) => { props[k] = v; };
  env.document.registerId(root);
  applyWidgetAppearance(env.document, root, { material: 'acrylic', tint: 'theme', gradient: 'vertical', intensity: 50 });
  assert.equal(root.dataset.material, 'acrylic');
  assert.equal(props['--vm-widget-intensity'], '0.5');
  assert.equal(props['--vm-widget-acrylic-alpha'], String(0.06 + 0.5 * 0.40));

  for (const material of ['solid', 'acrylic', 'transparent']) {
    assert.match(css, new RegExp(`data-material=["']${material}["']`));
  }
  assert.match(css, /data-gradient="vertical"/);
  assert.match(css, /data-gradient="diagonal"/);
  assert.match(css, /data-gradient="radial"/);
  assert.match(css, /data-gradient="flat"/);
  assert.match(css, /--widget-tint:\s*color-mix\(in srgb, var\(--vm-accent[^;]*26%[^;]*var\(--vm-surface-high/);
  assert.match(css, /--widget-tint-2:\s*var\(--vm-bg/);
  assert.match(css, /rgb\(from var\(--widget-tint\) r g b \/ var\(--vm-widget-solid-alpha\)\)/);
  assert.doesNotMatch(css, /--widget-tint(?:-2)?-rgb/);
  assert.doesNotMatch(css, /rgba\(34\s*,\s*50\s*,\s*86/);

  const appliedThemes = [];
  env.window.VoltTheme = { apply: (color, palette) => appliedThemes.push({ color, palette }) };
  const handlers = new Map();
  const runtime = await startWidgetRuntime({
    win: env.window,
    doc: env.document,
    Host: {
      available: true,
      on(name, fn) { (handlers.get(name) || handlers.set(name, []).get(name)).push(fn); },
      call: () => Promise.resolve({}),
    },
    i18n: { getLocale: () => 'en-GB', t: k => k, apply() {}, initFromSettings: async () => {} },
    loadRenderer: async () => () => ({ start() {}, dispose() {} }),
  });
  t.after(() => runtime.dispose());
  const palette = { accent: '#123456' };
  for (const fn of handlers.get('themeChanged') || []) fn({ themeColor: 'ocean', palette });
  assert.deepEqual(appliedThemes, [{ color: 'ocean', palette }]);
});

test('widget appearance preview mirrors theme tint and acrylic opacity', async () => {
  const css = read('src/VoltManager/wwwroot/css/sections/widgets-catalog.css');
  const { applyWidgetAppearancePreview } = await import('../src/VoltManager/wwwroot/js/sections/widgets/appearance.js');

  assert.match(css, /--preview-tint:\s*color-mix\(in srgb,\s*var\(--vm-accent\) 26%,\s*var\(--vm-surface-high\)\)/);
  assert.match(css, /--preview-tint-2:\s*var\(--vm-bg\)/);
  assert.match(css, /--vm-widget-acrylic-alpha:\s*\.30/);
  assert.match(css, /rgb\(from var\(--preview-tint\) r g b\s*\/\s*var\(--vm-widget-acrylic-alpha\)\)/);

  const el = new FakeNode({ id: 'widget-appearance-preview' });
  const props = {};
  el.style.setProperty = (k, v) => { props[k] = v; };
  applyWidgetAppearancePreview(el, { material: 'acrylic', tint: 'theme', gradient: 'vertical', intensity: 50 });
  assert.equal(props['--vm-widget-acrylic-alpha'], String(0.06 + 0.5 * 0.40));
});

test('widget appearance persistence ignores stale responses and sends latest local state', async (t) => {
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

  const card = new FakeNode({ id: 'widget-appearance-card' });
  const solidBtn = new FakeNode({ dataset: { widgetMaterial: 'solid' } });
  const acrylicBtn = new FakeNode({ dataset: { widgetMaterial: 'acrylic' } });
  const transparentBtn = new FakeNode({ dataset: { widgetMaterial: 'transparent' } });
  const preview = new FakeNode({ id: 'widget-appearance-preview' });
  preview.style.setProperty = (k, v) => { preview.style[k] = v; };
  const slider = new FakeNode({ id: 'widget-appearance-intensity' });
  const readout = new FakeNode({ id: 'widget-appearance-intensity-value' });
  const hint = new FakeNode({ id: 'widget-material-hint' });
  const status = new FakeNode({ id: 'widget-appearance-global-status' });
  card.querySelectorAll = (sel) => sel === '[data-widget-material]' ? [solidBtn, acrylicBtn, transparentBtn] : [];
  card.querySelector = () => null;
  document.registerId(card);
  document.registerId(preview);
  document.registerId(slider);
  document.registerId(readout);
  document.registerId(hint);
  document.registerId(status);
  document.registerSelector('[data-widget-material]', [solidBtn, acrylicBtn, transparentBtn]);
  document.registerSelector('[data-widget-tint]', []);
  document.registerSelector('[data-widget-gradient]', []);

  const deferred = [];
  const sentPayloads = [];
  window.Host.call = (method, payload) => {
    if (method === 'setWidgetAppearance') {
      sentPayloads.push(payload);
      return new Promise((resolve) => deferred.push(resolve));
    }
    return Promise.resolve({ enabled: true, appearance: { material: 'solid', tint: 'theme', gradient: 'vertical', intensity: 60 }, items: [], monitors: [] });
  };
  window.__voltSettings = { get: () => ({ widgets: { enabled: true, items: [] } }) };

  const { initWidgetsCatalog } = await import('../src/VoltManager/wwwroot/js/sections/widgets/catalog.js');
  const { mountWidgetAppearanceUi, getDesiredAppearance } = await import('../src/VoltManager/wwwroot/js/sections/widgets/appearance.js');
  initWidgetsCatalog();
  mountWidgetAppearanceUi();

  acrylicBtn.dispatchEvent({ type: 'click', target: acrylicBtn });
  transparentBtn.dispatchEvent({ type: 'click', target: transparentBtn });

  assert.deepEqual(sentPayloads.map(p => p.material), ['acrylic', 'transparent']);
  assert.equal(getDesiredAppearance().material, 'transparent');

  // Resolve the newer transparent response first, then the stale acrylic response.
  deferred[1]({
    enabled: true,
    appearance: { material: 'transparent', tint: 'theme', gradient: 'vertical', intensity: 60 },
    items: [],
    monitors: [],
  });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(preview.dataset.material, 'transparent');

  deferred[0]({
    enabled: true,
    appearance: { material: 'acrylic', tint: 'theme', gradient: 'vertical', intensity: 60 },
    items: [],
    monitors: [],
  });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(preview.dataset.material, 'transparent', 'stale response must not overwrite latest local material');
});

test('widget native fallback remembers the requested appearance per hwnd', () => {
  const cs = readWidgetWindow();
  const manager = read('src/VoltManager/Features/Widgets/WidgetLayoutCoordinator.cs');

  assert.match(cs, /WidgetAppearance _requestedAppearance = new\(\)/);
  assert.match(cs, /IntPtr _requestedAppearanceHwnd/);
  assert.match(cs, /MatchesAppearance\(WidgetAppearance appearance\)[\s\S]*?_requestedAppearance\.ValueEquals\(appearance\)/);
  assert.match(cs, /_requestedAppearanceHwnd == source\.Handle/);
  assert.match(cs, /var requested = _requestedAppearance\.CloneNormalized\(\)/);
  assert.match(cs, /appearance '\{requested\.Material\}' failed; using solid/);
  assert.match(manager, /if \(!existing\.MatchesAppearance\(appearance\)\)\s*existing\.ApplyAppearance\(appearance\)/);
});

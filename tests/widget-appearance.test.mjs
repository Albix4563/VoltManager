import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { readWidgetWindow } from './backend-source.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const read = relative => fs.readFileSync(path.join(root, relative), 'utf8');

test('widget frontend supports solid, acrylic and transparent appearances', () => {
  const chromeJs = read('src/VoltManager/wwwroot/js/widgets-runtime/chrome.js');
  const mainJs = read('src/VoltManager/wwwroot/js/widgets-runtime/main.js');
  const css = read('src/VoltManager/wwwroot/css/widgets-runtime.css');

  assert.match(chromeJs, /APPEARANCE_MATERIALS\s*=\s*\['solid',\s*'acrylic',\s*'transparent'\]/);
  assert.match(chromeJs, /dataset\.material\s*=\s*normalized\.material/);
  assert.match(chromeJs, /--vm-widget-intensity/);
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
  assert.match(chromeJs, /--vm-widget-acrylic-alpha',\s*String\(0\.06 \+ level \* 0\.40\)/);
  assert.match(mainJs, /Host\.on\('themeChanged',[\s\S]*?VoltTheme\.apply\(data\.themeColor, data\.palette\)/);
});

test('widget appearance preview mirrors theme tint and acrylic opacity', () => {
  const css = read('src/VoltManager/wwwroot/css/sections/widgets-catalog.css');
  const js = read('src/VoltManager/wwwroot/js/sections/widgets/appearance.js');

  assert.match(css, /--preview-tint:\s*color-mix\(in srgb,\s*var\(--vm-accent\) 26%,\s*var\(--vm-surface-high\)\)/);
  assert.match(css, /--preview-tint-2:\s*var\(--vm-bg\)/);
  assert.match(css, /--vm-widget-acrylic-alpha:\s*\.30/);
  assert.match(css, /rgb\(from var\(--preview-tint\) r g b\s*\/\s*var\(--vm-widget-acrylic-alpha\)\)/);
  assert.match(js, /--vm-widget-acrylic-alpha',\s*String\(0\.06 \+ level \* 0\.40\)/);
});

test('widget appearance persistence ignores stale responses and sends latest local state', () => {
  const js = read('src/VoltManager/wwwroot/js/sections/widgets/appearance.js') + '\n' +
    read('src/VoltManager/wwwroot/js/sections/widgets/catalog.js');

  assert.match(js, /desiredWidgetAppearance\s*=\s*currentWidgetAppearance/);
  assert.match(js, /widgetAppearanceRequestSequence\s*=\s*0/);
  assert.match(js, /widgetAppearanceRequestsPending\s*=\s*0/);
  assert.match(js, /requestSequence\s*=\s*\+\+widgetAppearanceRequestSequence/);
  assert.match(js, /payload\s*=\s*normalizeWidgetAppearance\(next\)/);
  assert.match(js, /widgetAppearanceSliderTimer\s*=\s*0;\s*\n\s*widgetAppearanceRequestsPending\+\+/);
  assert.match(js, /requestSequence\s*===\s*widgetAppearanceRequestSequence/);
  assert.match(js, /acceptWidgetsState\(state,\s*requestSequence,\s*order,\s*reconcile\)/);
  assert.match(js, /!sequencedAppearance\s*&&\s*!appearanceRequestPending/);
  assert.match(js, /state\.appearance\s*=\s*normalizeWidgetAppearance\((?:desiredWidgetAppearance|shared\.getDesiredAppearance\(\))\)/);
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

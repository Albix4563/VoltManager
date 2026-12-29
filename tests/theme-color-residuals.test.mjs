import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const themeCss = readFileSync(
  new URL('../src/VoltManager/wwwroot/css/theme.css', import.meta.url),
  'utf8'
);
const tokensCss = readFileSync(
  new URL('../src/VoltManager/wwwroot/css/tokens.css', import.meta.url),
  'utf8'
);
const polishCss = readFileSync(
  new URL('../src/VoltManager/wwwroot/css/components.css', import.meta.url),
  'utf8'
);
const baseCss = readFileSync(
  new URL('../src/VoltManager/wwwroot/css/base.css', import.meta.url),
  'utf8'
);
const themeScript = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/theme.js', import.meta.url),
  'utf8'
);

function expectThemeOwned(selector, requiredTokens) {
  const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const match = themeCss.match(new RegExp(`${escaped}\\s*\\{([^}]*)\\}`, 's'));
  assert.ok(match, `${selector} must be explicitly owned by theme.css`);
  for (const token of requiredTokens) {
    assert.match(match[1], token, `${selector} must resolve through ${token}`);
  }
}

test('reported plan selector and process surfaces follow the active theme', () => {
  expectThemeOwned('.segmented-control-bg', [/--vm-surface/, /--vm-border/]);
  expectThemeOwned('.processes-card', [/--vm-surface-high/, /--vm-surface/]);
  expectThemeOwned('.process-row', [/--vm-surface-high/, /--vm-border/]);
  expectThemeOwned('.process-rank', [/--vm-accent-rgb/]);
  expectThemeOwned('.process-meter', [/--vm-bg/, /--vm-border/]);
});

test('legacy neutral controls no longer keep fixed navy fills', () => {
  expectThemeOwned('.toggle-label-large', [/--vm-surface-high/, /--vm-border/]);
  expectThemeOwned('.mini-toggle', [/--vm-surface-high/, /--vm-border/]);
});

test('successful update state uses the selected accent instead of prototype cyan', () => {
  expectThemeOwned('#update-status.ok', [/--vm-accent/]);
});

test('shared modal glow and changelog scrollbar follow the selected accent', () => {
  assert.match(polishCss, /\.glass-modal\s*\{[^}]*--vm-accent-rgb/s);
  assert.match(baseCss, /\.changelog-scroll::\-webkit-scrollbar-thumb\s*\{[^}]*--vm-border/s);
});

test('light mode and inline theme switcher rules exist without custom chooser leftovers', () => {
  assert.match(tokensCss, /html\[data-theme-color="white"\]\s*\{[^}]*color-scheme:\s*light/s);
  assert.doesNotMatch(tokensCss, /#1c1d20/i);
  assert.match(themeCss, /\.theme-segmented\s*\{/);
  assert.match(themeCss, /\.theme-segmented__option\[aria-checked="true"\]\s*\{/);
  assert.doesNotMatch(themeCss, /#theme-chooser-overlay|\.theme-custom-|data-theme-color="custom"/);
});

test('applying black and white themes updates the document state, colorScheme, and live CSS variables', () => {
  const properties = new Map();
  const document = {
    documentElement: {
      dataset: { themeColor: 'blue' },
      style: { colorScheme: '', setProperty: (name, value) => properties.set(name, value) },
    },
  };
  const window = {};
  vm.runInContext(themeScript, vm.createContext({ window, document }));
  const whitePalette = {
    background: '#F4F6F9', surface: '#FFFFFF', surfaceElevated: '#EBF0F6', border: '#CBD5E1',
    text: '#0F172A', mutedText: '#475569', primary: '#2563EB', secondary: '#1D4ED8',
    hover: '#1D4ED8', onPrimary: '#FFFFFF',
  };

  const applied = window.VoltTheme.apply(' WHITE ', whitePalette);

  assert.equal(applied, 'white');
  assert.equal(document.documentElement.dataset.themeColor, 'white');
  assert.equal(document.documentElement.style.colorScheme, 'light');
  assert.equal(properties.get('--vm-accent'), '#2563EB');
  assert.equal(properties.get('--vm-bg'), '#F4F6F9');
  assert.equal(properties.get('--md-sys-color-secondary-container'), '#2563EB');
  assert.equal(properties.get('--vm-accent-rgb'), '37 99 235');
});

test('unsafe palette application rejects unsafe CSS values without mutating tokens', () => {
  const properties = new Map();
  const document = {
    documentElement: {
      dataset: { themeColor: 'blue' },
      style: { colorScheme: '', setProperty: (name, value) => properties.set(name, value) },
    },
  };
  const window = {};
  vm.runInContext(themeScript, vm.createContext({ window, document }));

  const unsafe = {
    background: '#0A0B0E', surface: '#121418', surfaceElevated: '#1B1E24', border: '#2A2E37',
    text: '#F4F5F7', mutedText: '#B0B6C2', primary: 'url(javascript:bad)', secondary: '#60A5FA',
    hover: '#1D4ED8', onPrimary: '#FFFFFF',
  };
  const applied = window.VoltTheme.apply('black', unsafe);

  assert.equal(applied, 'blue');
  assert.equal(properties.size, 0);
  assert.equal(document.documentElement.dataset.themeColor, 'blue');
});

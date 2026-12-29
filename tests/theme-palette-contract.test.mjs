import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const themePath = fileURLToPath(new URL('../src/VoltManager/wwwroot/js/theme.js', import.meta.url));
const themeSource = readFileSync(themePath, 'utf8');
const themeCss = [
  '../src/VoltManager/wwwroot/css/tokens.css',
  '../src/VoltManager/wwwroot/css/theme.css',
].map(file => readFileSync(new URL(file, import.meta.url), 'utf8')).join('\n');

const cssVariables = new Set(
  [...themeCss.matchAll(/(--[a-zA-Z0-9_-]+)\s*:/g)].map(match => match[1])
);

function palette(overrides = {}) {
  return {
    background: '#0B1220',
    surface: '#111B2E',
    surfaceElevated: '#1A2742',
    primary: '#2563EB',
    secondary: '#60A5FA',
    hover: '#1D4ED8',
    text: '#F2F5FA',
    mutedText: '#B0C0D8',
    border: '#253759',
    onPrimary: '#FFFFFF',
    ...overrides,
  };
}

function loadTheme(extraWindow = {}) {
  const properties = new Map();
  const document = {
    documentElement: {
      dataset: {},
      style: { colorScheme: '', setProperty: (name, value) => properties.set(name, value) },
    },
  };
  const window = { ...extraWindow };
  vm.runInNewContext(themeSource, { window, document }, { filename: themePath });
  return { api: window.VoltTheme, properties, document };
}

test('every CSS variable written by the frontend theme bridge is declared by tokens.css/theme.css', () => {
  const written = [...new Set(
    [...themeSource.matchAll(/setProperty\('(--[^']+)'/g)].map(match => match[1])
  )];
  assert.ok(written.length >= 30, `expected a complete palette bridge, got ${written.length} variables`);
  const missing = written.filter(name => !cssVariables.has(name));
  assert.deepEqual(missing, [], 'theme.js would write variables with no stylesheet contract');
});

test('legacy Material tokens stay synchronized with their semantic counterparts', () => {
  const pairs = [
    ['--vm-bg', '--md-sys-color-background'],
    ['--vm-surface', '--md-sys-color-surface'],
    ['--vm-surface-high', '--md-sys-color-surface-container-high'],
    ['--vm-text', '--md-sys-color-on-surface'],
    ['--vm-muted', '--md-sys-color-on-surface-variant'],
    ['--vm-border', '--md-sys-color-outline'],
    ['--vm-accent', '--md-sys-color-secondary-container'],
    ['--vm-accent-text', '--md-sys-color-on-secondary-container'],
  ];
  for (const [semantic, legacy] of pairs) {
    assert.ok(themeSource.includes(`setProperty('${semantic}'`), `${semantic} must be applied`);
    assert.ok(themeSource.includes(`setProperty('${legacy}'`), `${legacy} must be applied`);
    assert.ok(cssVariables.has(semantic), `${semantic} must be declared in tokens.css`);
    assert.ok(cssVariables.has(legacy), `${legacy} must be declared in tokens.css`);
  }
});

test('theme normalization accepts only blue, black, and white and defaults everything else to blue', () => {
  const { api } = loadTheme();
  assert.equal(api.normalizeCustomColor, undefined);
  for (const name of ['blue', 'black', 'white']) {
    assert.equal(api.normalize(name), name);
  }
  assert.equal(api.normalize(' BLACK '), 'black');
  assert.equal(api.normalize(' White '), 'white');
  for (const removed of ['red', 'green', 'orange', 'purple', 'pink', 'gray', 'custom', 'teal', null, 42]) {
    assert.equal(api.normalize(removed), 'blue');
  }
});

test('an injected native catalog drives first paint, colorScheme, and theme changes', () => {
  const { api, properties, document } = loadTheme({
    __voltThemeCatalog: {
      blue: palette(),
      black: palette({ background: '#0A0B0E', surface: '#121418', surfaceElevated: '#1B1E24', border: '#2A2E37' }),
      white: palette({
        background: '#F4F6F9',
        surface: '#FFFFFF',
        surfaceElevated: '#EBF0F6',
        secondary: '#1D4ED8',
        text: '#0F172A',
        mutedText: '#475569',
        border: '#CBD5E1',
      }),
    },
  });

  assert.equal(api.apply('black'), 'black');
  assert.equal(document.documentElement.dataset.themeColor, 'black');
  assert.equal(document.documentElement.style.colorScheme, 'dark');
  assert.equal(properties.get('--vm-bg'), '#0A0B0E');

  assert.equal(api.apply('white'), 'white');
  assert.equal(document.documentElement.dataset.themeColor, 'white');
  assert.equal(document.documentElement.style.colorScheme, 'light');
  assert.equal(properties.get('--vm-bg'), '#F4F6F9');
  assert.equal(properties.get('--vm-text'), '#0F172A');
  assert.equal(properties.get('--md-sys-color-secondary-container'), '#2563EB');

  assert.equal(api.apply('blue'), 'blue');
  assert.equal(document.documentElement.dataset.themeColor, 'blue');
  assert.equal(document.documentElement.style.colorScheme, 'dark');
  assert.equal(properties.get('--vm-bg'), '#0B1220');
});

test('removed theme names normalize to blue while preserving a valid caller palette', () => {
  const { api, document } = loadTheme();
  assert.equal(api.apply('red', palette()), 'blue');
  assert.equal(document.documentElement.dataset.themeColor, 'blue');
  assert.equal(api.apply('custom', palette()), 'blue');
  assert.equal(document.documentElement.dataset.themeColor, 'blue');
});

test('isSafePalette requires the full palette and six-digit hex colors', () => {
  const { api } = loadTheme();
  const complete = palette();
  assert.equal(api.isSafePalette(complete), true);
  assert.equal(api.isSafePalette({ ...complete, primary: '#f00' }), false);
  assert.equal(api.isSafePalette({ ...complete, primary: 'blue' }), false);
  assert.equal(api.isSafePalette({ ...complete, primary: null }), false);
  assert.equal(api.isSafePalette(palette({ text: '#FFFFFF' })), true);

  for (const key of Object.keys(complete)) {
    const partial = { ...complete };
    delete partial[key];
    assert.equal(api.isSafePalette(partial), false, `missing ${key} must be rejected`);
  }
  assert.equal(api.isSafePalette(null), false);
});

test('unsafe palette values are rejected before any CSS variable is written', () => {
  const { api, properties, document } = loadTheme();
  const unsafe = palette({ primary: 'url(javascript:bad)' });

  assert.equal(api.apply('white', unsafe), 'blue');
  assert.equal(properties.size, 0);
  assert.equal(document.documentElement.dataset.themeColor, undefined);
});

test('reapplying the same theme is idempotent', () => {
  const { api, properties } = loadTheme({ __voltThemeCatalog: { blue: palette() } });
  api.apply('blue');
  const snapshot = [...properties.entries()];
  api.apply('blue');
  assert.deepEqual([...properties.entries()], snapshot);
});

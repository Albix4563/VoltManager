import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { namespaces } from './i18n-catalogs.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const i18nDirectory = path.join(root, 'src/VoltManager/wwwroot/js/i18n');

// Values created across contexts compare cleanly as plain JSON data.
const plain = value => JSON.parse(JSON.stringify(value));
const flush = () => new Promise(resolve => setImmediate(resolve));

async function createHarness({ stored = null, host = null } = {}) {
  const store = new Map();
  if (stored) store.set('volt_lang', stored);

  const documentEvents = [];
  const documentListeners = new Map();
  const windowListeners = new Map();
  const warnings = [];
  const documentElement = { lang: '' };

  const doc = {
    documentElement,
    querySelectorAll: () => [],
    addEventListener(name, handler) {
      if (!documentListeners.has(name)) documentListeners.set(name, []);
      documentListeners.get(name).push(handler);
    },
    dispatchEvent(event) {
      documentEvents.push(event);
      for (const handler of documentListeners.get(event.type) || []) handler(event);
    },
  };
  const view = {
    addEventListener(name, handler) {
      if (!windowListeners.has(name)) windowListeners.set(name, []);
      windowListeners.get(name).push(handler);
    },
    dispatchEvent(event) {
      for (const handler of windowListeners.get(event.type) || []) handler(event);
    },
    Host: host || { available: false },
  };

  const api = createI18n({
    surface: 'dashboard',
    load: loadSurfaceCatalogs,
    view,
    doc,
    storage: {
      getItem: key => (store.has(key) ? store.get(key) : null),
      setItem: (key, value) => store.set(key, String(value)),
    },
    Event: class CustomEvent {
      constructor(type, options) {
        this.type = type;
        this.detail = options?.detail;
      }
    },
    warn: (...args) => warnings.push(args),
  });
  await api.ready;

  return {
    api,
    window: view,
    document: doc,
    documentElement,
    store,
    warnings,
    events: () => documentEvents.filter(event => event.type === 'langchanged'),
    emitDocument(type, detail) {
      const event = { type, detail };
      for (const handler of documentListeners.get(type) || []) handler(event);
      documentEvents.push(event);
    },
  };
}

function collectJsFiles(directory, excludeDir = null) {
  const files = [];
  for (const entry of readdirSync(directory, { withFileTypes: true })) {
    const full = path.join(directory, entry.name);
    if (entry.isDirectory()) {
      if (excludeDir && full === excludeDir) continue;
      files.push(...collectJsFiles(full, excludeDir));
    } else if (entry.name.endsWith('.js')) {
      files.push(full);
    }
  }
  return files;
}

function catalogKeysByBlock() {
  const duplicates = [];
  const coreDir = path.join(i18nDirectory, 'core');
  for (const file of collectJsFiles(coreDir)) {
    const lang = path.basename(file, '.js');
    const seen = new Set();
    for (const line of readFileSync(file, 'utf8').split(/\r?\n/)) {
      const entry = line.match(/^ {2}"([^"]+)":/);
      if (!entry) continue;
      if (seen.has(entry[1])) duplicates.push(`core/${lang}.${entry[1]}`);
      seen.add(entry[1]);
    }
  }

  const sectionsDir = path.join(i18nDirectory, 'sections');
  for (const file of collectJsFiles(sectionsDir)) {
    const rel = path.relative(sectionsDir, file).replace(/\\/g, '/');
    let namespace = null;
    const seenByNs = new Map();
    for (const line of readFileSync(file, 'utf8').split(/\r?\n/)) {
      const nsMatch = line.match(/^ {2}"([^"]+)": \{$/);
      if (nsMatch) {
        namespace = nsMatch[1];
        if (!seenByNs.has(namespace)) seenByNs.set(namespace, new Set());
        continue;
      }
      if (/^ {2}\},?$/.test(line)) {
        namespace = null;
        continue;
      }
      if (namespace) {
        const entry = line.match(/^ {4}"([^"]+)":/);
        if (entry) {
          const seen = seenByNs.get(namespace);
          if (seen.has(entry[1])) duplicates.push(`${rel}:${namespace}.${entry[1]}`);
          seen.add(entry[1]);
        }
      }
    }
  }

  const blocks = new Map();
  for (const [namespace, byLang] of Object.entries(namespaces)) {
    for (const [language, dict] of Object.entries(byLang)) {
      blocks.set(`${namespace}/${language}`, new Set(Object.keys(dict)));
    }
  }
  return { blocks, duplicates };
}

test('initFromSettings prefers explicit settings over stored language and host OS', async () => {
  const harness = await createHarness({ stored: 'es' });

  await harness.api.initFromSettings({
    settings: { language: 'zh' },
    resolvedLanguage: 'en-GB',
  });

  assert.equal(harness.api.getLang(), 'zh');
  assert.equal(harness.store.get('volt_lang'), 'zh');
  assert.deepEqual(harness.events().map(event => event.detail), ['zh']);
});

test('stored language migrates to the host when settings language is empty', async () => {
  const calls = [];
  const harness = await createHarness({
    stored: 'es',
    host: {
      available: true,
      call(method, payload) {
        calls.push([method, payload]);
        return Promise.resolve({});
      },
    },
  });

  await harness.api.initFromSettings({
    settings: { language: '' },
    resolvedLanguage: 'en-GB',
  });
  await flush();

  assert.equal(harness.api.getLang(), 'es');
  assert.deepEqual(plain(calls), [['setLanguage', { language: 'es' }]]);
});

test('unsupported settings fall back to stored language and then host OS', async () => {
  const harness = await createHarness({ stored: '' });
  await harness.api.initFromSettings({
    settings: { language: 'de' },
    resolvedLanguage: 'en-US',
  });
  assert.equal(harness.api.getLang(), 'en');

  const unsupported = await createHarness({ stored: '' });
  await unsupported.api.initFromSettings({
    settings: { language: 'de' },
    resolvedLanguage: 'fr-FR',
  });
  assert.equal(unsupported.api.getLang(), 'it');
  assert.deepEqual(unsupported.events(), []);
});

test('host language changes normalize cultures, persist once and ignore unsupported values', async () => {
  const harness = await createHarness();

  await harness.api.onHostLanguageChanged({ language: 'es-ES' });
  assert.equal(harness.api.getLang(), 'es');
  assert.equal(harness.store.get('volt_lang'), 'es');
  assert.deepEqual(harness.events().map(event => event.detail), ['es']);

  await harness.api.onHostLanguageChanged({ language: 'es-MX' });
  await harness.api.onHostLanguageChanged({ language: 'de' });
  await harness.api.onHostLanguageChanged(null);
  assert.equal(harness.api.getLang(), 'es');
  assert.equal(harness.events().length, 1);
});

test('bridge languageChanged documents reach the runtime listener', async () => {
  const harness = await createHarness();
  harness.emitDocument('languageChanged', { language: 'zh-CN' });
  await flush();

  assert.equal(harness.api.getLang(), 'zh');
  assert.equal(harness.documentElement.lang, 'zh');
  assert.deepEqual(harness.events().map(event => event.detail), ['zh']);
});

test('setLang rejects unsupported codes without persisting or notifying', async () => {
  const harness = await createHarness({ stored: 'it' });

  await harness.api.setLang('de');

  assert.equal(harness.api.getLang(), 'it');
  assert.equal(harness.store.get('volt_lang'), 'it');
  assert.deepEqual(harness.events(), []);
  assert.equal(harness.warnings.length, 1);
});

test('setLang persists once, syncs the settings cache and is idempotent', async () => {
  const calls = [];
  const harness = await createHarness({
    stored: 'en',
    host: {
      available: true,
      call(method, payload) {
        calls.push([method, payload]);
        return Promise.resolve({});
      },
    },
  });
  const settings = { language: 'en' };
  harness.window.__voltSettings = { get: () => settings };

  await harness.api.setLang('es');
  await flush();
  assert.equal(harness.api.getLang(), 'es');
  assert.equal(harness.store.get('volt_lang'), 'es');
  assert.equal(settings.language, 'es');
  assert.deepEqual(plain(calls), [['setLanguage', { language: 'es' }]]);
  assert.equal(harness.events().length, 1);

  await harness.api.setLang('es');
  await flush();
  assert.deepEqual(plain(calls), [['setLanguage', { language: 'es' }]]);
  assert.equal(harness.events().length, 1);
});

test('locale lookup follows catalog metadata and falls back to English formatting', async () => {
  const harness = await createHarness({ stored: 'zh' });
  assert.equal(harness.api.getLocale(), 'zh-CN');

  await harness.api.onHostLanguageChanged({ language: 'es' });
  assert.equal(harness.api.getLocale(), 'es-ES');

  assert.equal(
    harness.api.number(1234.5, 'unsupported'),
    new Intl.NumberFormat('en-GB').format(1234.5)
  );
});

test('la scheda Mantieni PC attivo segue la lingua selezionata senza residui inglesi in italiano', async () => {
  const harness = await createHarness({ stored: 'it' });
  const label = () => harness.api.feature('uiReorganization', 'tab_keep_awake');

  assert.equal(label(), 'Mantieni PC attivo');
  await harness.api.setLang('en');
  assert.equal(label(), 'Keep Awake');
  await harness.api.setLang('it');
  assert.equal(label(), 'Mantieni PC attivo');
});

test('catalog blocks contain no duplicate keys in any language', () => {
  const { blocks, duplicates } = catalogKeysByBlock();

  assert.deepEqual(duplicates, []);
  assert.equal(blocks.size, 32, 'eight namespaces x four languages');
  for (const [block, keys] of blocks) {
    assert.ok(keys.size > 0, `${block}: empty catalog block`);
  }
  const total = [...blocks.values()].reduce((count, keys) => count + keys.size, 0);
  assert.ok(total > 2500, `expected full catalogs, got ${total} keys`);
});

test('literal I18n.t lookups resolve in the English core catalog', () => {
  const jsDirectory = path.join(root, 'src/VoltManager/wwwroot/js');
  const frontend = collectJsFiles(jsDirectory, i18nDirectory)
    .map(file => readFileSync(file, 'utf8'))
    .join('\n');

  const englishCore = namespaces.core.en;

  const literals = [...new Set(
    [...frontend.matchAll(/I18n\??\.t\(\s*['"]([^'"]+)['"]/g)].map(match => match[1])
  )];
  assert.ok(literals.length >= 9, `expected at least 9 literal I18n.t lookups, got ${literals.length}`);
  const missing = literals.filter(key => !key.endsWith('_') && !(key in englishCore));
  assert.deepEqual(missing, []);
});

test('literal feature lookups name an existing namespace and English key', () => {
  const jsDirectory = path.join(root, 'src/VoltManager/wwwroot/js');
  const frontend = collectJsFiles(jsDirectory, i18nDirectory)
    .map(file => readFileSync(file, 'utf8'))
    .join('\n');

  const lookups = [...frontend.matchAll(
    /I18n\.feature\(\s*['"]([^'"]+)['"]\s*,\s*['"]([^'"]+)['"]/g
  )].map(match => [match[1], match[2]]);

  for (const [namespace, key] of lookups) {
    assert.ok(namespaces[namespace], `unknown feature namespace: ${namespace}`);
    assert.ok(key in namespaces[namespace].en, `missing ${namespace}.${key}`);
  }
});

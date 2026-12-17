import assert from 'node:assert/strict';
import test from 'node:test';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const assetPath = file => fileURLToPath(new URL(`../src/VoltManager/wwwroot/js/${file}`, import.meta.url));
const read = file => readFileSync(assetPath(file), 'utf8');
const storagePath = assetPath('storage.js');
const source = read('storage.js');
const flush = () => new Promise(resolve => setImmediate(resolve));

function harness(call, { locale = 'it-IT' } = {}) {
  const document = {
    activeElement: null,
    body: {},
    contains: () => true,
    listeners: new Map(),
    getElementById(id) {
      if (!elements.has(id)) elements.set(id, node(id));
      return elements.get(id);
    },
    createElement: () => node(),
    addEventListener(name, handler) {
      if (!this.listeners.has(name)) this.listeners.set(name, []);
      this.listeners.get(name).push(handler);
    },
    removeEventListener(name, handler) {
      const list = this.listeners.get(name);
      if (list) this.listeners.set(name, list.filter(fn => fn !== handler));
    },
    emit(name, eventObj = {}) {
      for (const fn of [...(this.listeners.get(name) || [])]) fn(eventObj);
    },
  };
  function node(id = '') {
    const classes = new Set();
    const listeners = new Map();
    const attributes = new Map();
    const el = {
      id, children: [], value: '', textContent: '', disabled: false, handlers: {}, focused: false,
      classList: {
        add: (...names) => names.forEach(name => classes.add(name)),
        remove: (...names) => names.forEach(name => classes.delete(name)),
        contains: name => classes.has(name),
      },
      setAttribute: (name, value) => attributes.set(name, String(value)),
      getAttribute: name => attributes.get(name),
      focus() { this.focused = true; document.activeElement = this; },
      append(...children) {
        this.children.push(...children);
        if (!this.value && children[0]?.value) this.value = children[0].value;
      },
      replaceChildren() { this.children = []; this.value = ''; },
      addEventListener(name, handler) {
        this.handlers[name] = handler;
        if (!listeners.has(name)) listeners.set(name, []);
        listeners.get(name).push(handler);
      },
      removeEventListener(name, handler) {
        if (this.handlers[name] === handler) delete this.handlers[name];
        const list = listeners.get(name);
        if (list) listeners.set(name, list.filter(fn => fn !== handler));
      },
      dispatch(name, eventObj = {}) {
        for (const fn of [...(listeners.get(name) || [])]) fn(eventObj);
      },
    };
    return el;
  }
  const elements = new Map();
  const calls = [];
  const api = {
    state: { view: 'overview', subviews: { monitoring: 'hardware', 'system-tools': 'startup' } },
    t: (key, values) => key + (values ? JSON.stringify(values) : ''),
  };
  const Host = { available: true, call: async (...args) => { calls.push(args); return call(...args); } };
  const I18n = { getLocale: () => locale };
  const context = {
    window: { VoltUiReorg: api, Host, I18n }, Host, Intl, document,
  };
  vm.runInNewContext(source, context, { filename: storagePath });
  return {
    elements, calls, document, api,
    events: {
      langchanged(nextLocale) {
        if (nextLocale) locale = nextLocale;
        document.emit('langchanged');
      },
      voltuisubviewchanged: () => document.emit('voltuisubviewchanged'),
    },
    async activate() {
      api.state.view = 'system-tools'; api.state.subviews['system-tools'] = 'storage';
      document.emit('voltuisubviewchanged'); await flush();
    },
  };
}

test('monitoring does not load storage; system tools storage loads it on demand', async () => {
  const h = harness(() => []);
  h.api.state.view = 'monitoring';
  h.events.voltuisubviewchanged();
  await flush();
  assert.equal(h.calls.length, 0);
  await h.activate();
  assert.deepEqual(h.calls.map(call => call[0]), ['getStorageDrives']);
});

test('Ottimizza unità è l’unico strumento Windows disponibile e sblocca i controlli in caso di errore', async () => {
  for (const error of [false, true]) {
    const h = harness(method => {
      if (method === 'getStorageDrives') return [];
      if (error) throw new Error('missing');
      return { launched: true };
    });
    await h.activate();
    const tool = h.elements.get('storage-defrag');
    assert.equal(tool.disabled, false);
    await tool.handlers.click();
    assert.equal(h.calls.at(-1)[0], 'openStorageTool');
    assert.equal(h.calls.at(-1)[1].tool, 'dfrgui');
    assert.equal(h.elements.get('storage-status').textContent, error ? 'storage_tool_error' : 'storage_tool_opened');
    assert.equal(tool.disabled, false);
  }
});

const drive = { root: 'C:\\', label: 'System', format: 'NTFS', totalBytes: 1024 ** 3, usedBytes: 768 * 1024 ** 2, freeBytes: 256 * 1024 ** 2 };

test('Archiviazione carica le unità solo quando aperta, senza analisi automatica', async () => {
  const h = harness(() => [drive]);
  assert.equal(h.calls.length, 0);
  await h.activate();
  assert.equal(h.calls.length, 1);
  assert.equal(h.calls[0][0], 'getStorageDrives');
  assert.equal(h.elements.get('storage-summary').children.length, 4);
  assert.match(h.elements.get('storage-summary').children[0].children[1].textContent, /1 GiB/);
  assert.equal(h.elements.get('storage-analyze').disabled, false);
  await h.activate();
  assert.equal(h.calls.length, 1);
});

test('analisi su richiesta, ordinamento e nomi trattati come testo', async () => {
  const name = '<img src=x onerror=alert(1)>';
  const h = harness(method => method === 'getStorageDrives' ? [drive] : {
    entries: [{ name, bytes: 100 }, { name: 'Windows', bytes: 400 }, { name: 'invalid', bytes: NaN }],
    scannedBytes: 500, skippedCount: 2, partial: true,
  });
  await h.activate();
  await h.elements.get('storage-analyze').handlers.click();
  const rows = h.elements.get('storage-entries').children;
  assert.equal(h.calls[1][0], 'getStorageAnalysis');
  assert.equal(h.calls[1][1].root, drive.root);
  assert.equal(h.calls[1][2].timeoutMs, 35000);
  assert.equal(rows.length, 2);
  assert.equal(rows[0].children[0].textContent, 'Windows');
  assert.equal(rows[1].children[0].textContent, name);
  assert.match(h.elements.get('storage-status').textContent, /^storage_partial/);
  assert.equal(h.elements.get('storage-analyze').disabled, false);
  h.events.langchanged();
  assert.match(h.elements.get('storage-status').textContent, /^storage_partial/);
});

test('cambio lingua riformatta i byte del risultato e delle righe senza ripetere l’analisi', async () => {
  const scannedBytes = 1536;
  const h = harness(method => method === 'getStorageDrives' ? [drive] : {
    entries: [{ name: 'Dati', bytes: scannedBytes }],
    scannedBytes, skippedCount: 0, partial: false,
  });
  await h.activate();
  await h.elements.get('storage-analyze').handlers.click();
  const expected = locale => new Intl.NumberFormat(locale, { maximumFractionDigits: 1 }).format(1.5) + ' KiB';
  const statusSize = () => JSON.parse(h.elements.get('storage-status').textContent.slice('storage_complete'.length)).size;
  const rowSize = () => h.elements.get('storage-entries').children[0].children[1].textContent;
  assert.equal(statusSize(), expected('it-IT'));
  assert.equal(rowSize(), expected('it-IT'));
  h.events.langchanged('en-US');
  assert.equal(statusSize(), expected('en-US'));
  assert.equal(rowSize(), expected('en-US'));
  assert.equal(h.calls.length, 2);
  h.elements.get('storage-drive').dispatch('change');
  h.events.langchanged('it-IT');
  assert.equal(h.elements.get('storage-entries').children.length, 0);
});

test('dimensioni totali non valide restano indisponibili anche dopo un cambio lingua', async () => {
  for (const scannedBytes of [undefined, '1536', NaN, Infinity, -1]) {
    const h = harness(method => method === 'getStorageDrives' ? [drive] : {
      entries: [], scannedBytes, skippedCount: 0, partial: false,
    });
    await h.activate();
    await h.elements.get('storage-analyze').handlers.click();
    const statusSize = () => JSON.parse(h.elements.get('storage-status').textContent.slice('storage_complete'.length)).size;
    assert.equal(statusSize(), '—');
    h.events.langchanged('en-US');
    assert.equal(statusSize(), '—');
  }
});

test('scansioni non sovrapposte e controlli ripristinati dopo errore', async () => {
  let reject;
  const h = harness(method => method === 'getStorageDrives' ? [drive] : new Promise((_, fail) => { reject = fail; }));
  await h.activate();
  const analyze = h.elements.get('storage-analyze');
  const pending = analyze.handlers.click();
  assert.equal(analyze.disabled, true);
  assert.equal(h.elements.get('storage-drive').disabled, true);
  await analyze.handlers.click();
  assert.equal(h.calls.filter(call => call[0] === 'getStorageAnalysis').length, 1);
  reject(new Error('access denied'));
  await pending;
  assert.equal(analyze.disabled, false);
  assert.equal(h.elements.get('storage-refresh').disabled, false);
  assert.equal(h.elements.get('storage-status').textContent, 'storage_error');
});

test('unità assenti o errore non bloccano l’interfaccia', async () => {
  const h = harness(() => []);
  await h.activate();
  assert.equal(h.elements.get('storage-analyze').disabled, true);
  assert.equal(h.elements.get('storage-status').textContent, 'storage_empty');
  const failed = harness(() => { throw new Error('offline'); });
  await failed.activate();
  assert.equal(failed.elements.get('storage-refresh').disabled, false);
  assert.equal(failed.elements.get('storage-status').textContent, 'storage_error');
});

test('sezione integrata in Strumenti di sistema con tabella semantica e caricamento modulo', () => {
  const layout = read('ui-reorganization.layout.js');
  assert.match(layout, /id: 'storage', icon: 'hard_drive', label: 'tab_storage'/);
  assert.match(layout, /panel\('system-tools', 'storage'/);
  assert.match(layout, /<label for="storage-drive"/);
  assert.match(layout, /id="storage-status" role="status" aria-live="polite"/);
  assert.match(layout, /<th scope="col" data-vm-i18n="storage_name"/);
  assert.match(read('bootstrap-loader.js'), /'js\/storage.js'/);
  assert.doesNotMatch(source, /setInterval|setTimeout|innerHTML/);
});

test('restyling archiviazione integra pulsanti standard, selettore accessibile e gerarchia visiva', () => {
  const layout = read('ui-reorganization.layout.js');
  assert.match(layout, /<button type="button" class="btn-ghost vm-ui-control" id="storage-refresh"><span class="material-symbols-outlined" aria-hidden="true">refresh<\/span><span data-vm-i18n="storage_refresh"><\/span><\/button>/);
  assert.match(layout, /<div class="vm-storage-drive-picker">/);
  assert.match(layout, /<label for="storage-drive" class="vm-storage-drive-label" data-vm-i18n="storage_drive"><\/label>/);
  assert.match(layout, /<select id="storage-drive" class="vm-storage-drive-select"><\/select>/);
  assert.match(layout, /<dl id="storage-summary" class="vm-storage-summary"><\/dl>/);
  assert.match(layout, /<div class="vm-divider"><\/div>/);
  assert.match(layout, /<h4 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">folder_open<\/span><span data-vm-i18n="storage_details"><\/span><\/h4>/);
  assert.match(layout, /<button type="button" class="btn-primary vm-ui-control" id="storage-analyze" disabled><span class="material-symbols-outlined" aria-hidden="true">search<\/span><span data-vm-i18n="storage_analyze"><\/span><\/button>/);
  assert.match(layout, /<p class="vm-panel-hint text-on-surface-variant" data-vm-i18n="storage_hint"><\/p>/);
  assert.match(layout, /<p id="storage-status" role="status" aria-live="polite"><\/p>/);
  assert.match(layout, /<div class="vm-storage-table-wrap"><table class="vm-storage-table"><caption class="sr-only" data-vm-i18n="storage_details"><\/caption>/);
});

test('regole CSS archiviazione rispettano i token di tema e gestiscono stati vuoti/focus/disabled', () => {
  const css = readFileSync(new URL('../src/VoltManager/wwwroot/css/ui-reorganization.css', import.meta.url), 'utf8');
  assert.match(css, /\.vm-storage-table-wrap:has\(tbody:empty\)\s*\{\s*display:\s*none;\s*\}/);
  assert.match(css, /\.vm-storage-summary\s*\{[^}]*background:\s*var\(--vm-border\)/);
  assert.match(css, /\.vm-storage-summary dd\s*\{[^}]*font-variant-numeric:\s*tabular-nums/);
  assert.match(css, /\.vm-storage select:focus-visible[^}]*outline:\s*2px solid var\(--vm-accent\)/);
  assert.match(css, /\.vm-storage button:disabled\s*\{[^}]*opacity:\s*\.5/);
  assert.match(css, /#storage-status:empty\s*\{\s*display:\s*none;\s*\}/);
  assert.match(css, /#storage-status\s*\{[^}]*background:\s*var\(--vm-surface-high\)/);
  assert.match(css, /\.vm-storage-summary:empty,\s*\.vm-storage-table-wrap:has\(tbody:empty\)/);
  assert.match(css, /\.vm-storage button:focus-visible\s*\{[^}]*outline:\s*2px solid var\(--vm-accent\)/);
  assert.match(css, /\.vm-storage \.btn-primary\s*\{[^}]*white-space:\s*normal/);
  assert.match(css, /\.vm-storage-summary\s*\{[^}]*minmax\(min\(100%, 150px\), 1fr\)/);
  const storageRules = css.slice(css.indexOf('.vm-storage {'), css.indexOf('.vm-view-heading {'));
  assert.doesNotMatch(storageRules, /#[0-9a-f]{3,8}\b/i);
  assert.doesNotMatch(storageRules, /\b(?:animation|transition)\s*:/);
});

test('rendered Storage view keeps drive analysis and optimization without exposing cleanup controls', () => {
  const sections = [];
  const fragment = { appendChild: section => sections.push(section) };
  const main = { querySelector: () => null, appendChild() {}, querySelectorAll: () => [] };
  const window = {};
  vm.runInNewContext(read('ui-reorganization.layout.js'), {
    window,
    document: {
      getElementById: id => id === 'main-content' ? main : null,
      createElement: () => ({ dataset: {} }),
      createDocumentFragment: () => fragment,
    },
  });
  window.VoltUiReorg.installViews();
  const view = sections.find(section => section.dataset.vmView === 'system-tools').innerHTML;
  for (const id of ['storage-drive', 'storage-summary', 'storage-analyze', 'storage-defrag', 'vm-system-memory']) {
    assert.ok(view.includes('id="' + id + '"'), id + ' is missing');
  }
  assert.equal(/id="storage-(?:clean-temp|cleanmgr)"/.test(view), false, 'cleanup controls must not be rendered');
  const html = readFileSync(new URL('../src/VoltManager/wwwroot/index.html', import.meta.url), 'utf8');
  assert.equal(html.includes('id="storage-clean-overlay"'), false);
});

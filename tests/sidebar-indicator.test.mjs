import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import vm from 'node:vm';
import { createDocumentHarness, event, FakeNode } from './helpers/dom-harness.mjs';
import { createRouter } from '../src/VoltManager/wwwroot/js/core/router.js';
import { wireSidebarCollapse } from '../src/VoltManager/wwwroot/js/sections/overview/shell.js';
import { installBrowser } from './helpers/browser-env.mjs';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';

const indexHtml = readFileSync(
    new URL('../src/VoltManager/wwwroot/index.html', import.meta.url), 'utf8');
const sidebarCss = readFileSync(
    new URL('../src/VoltManager/wwwroot/css/layout.css', import.meta.url), 'utf8');
const reorgCss = sidebarCss;

const rule = (css, selector) => {
    const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&').replace(/\s+/g, '\\s+');
    const match = css.match(new RegExp(`${escaped}\\s*\\{[^}]*\\}`));
    assert.ok(match, `Regola mancante: ${selector}`);
    return match[0];
};

const topbarText = {
    it: ['Principale', 'Comprimi etichette navigazione', 'Espandi etichette navigazione', "Riduci nell'area di notifica"],
    en: ['Primary', 'Collapse navigation labels', 'Expand navigation labels', 'Minimize to notification area'],
    es: ['Principal', 'Contraer etiquetas de navegación', 'Expandir etiquetas de navegación', 'Minimizar al área de notificación'],
    zh: ['主要', '折叠导航标签', '展开导航标签', '最小化到通知区域'],
};

function topbarTag(id) {
    return indexHtml.match(new RegExp(`<[^>]+id="${id}"[^>]*>`))?.[0] ?? '';
}

function topbarAttributes(node) {
    const tag = topbarTag(node.id);
    for (const attr of ['aria-label', 'data-i18n-aria-label', 'title']) {
        const value = tag.match(new RegExp(String.raw`\s${attr}="([^"]*)"`))?.[1];
        if (value !== undefined) {
            node.setAttribute(attr, value);
            if (attr === 'title') node.title = value;
        }
    }
    node.dataset.expandLabel = tag.match(/data-expand-label="([^"]+)"/)?.[1];
    return node;
}

async function mountWireSidebarCollapse(t, { savedValue = null, isNarrow = false, throwStorage = false,
    language = 'it', load = loadSurfaceCatalogs } = {}) {
    const env = installBrowser({ timers: false, storage: { volt_lang: language } });
    t.after(env.restore);
    const { document, window } = env;
    const nav = topbarAttributes(new FakeNode({ id: 'side-nav', tagName: 'NAV', dataset: { collapsed: 'false' } }));
    const toggleBtn = topbarAttributes(new FakeNode({ id: 'btn-sidebar-toggle', tagName: 'BUTTON' }));
    const tray = topbarAttributes(new FakeNode({ id: 'btn-minimize-tray', tagName: 'BUTTON' }));
    toggleBtn.setAttribute('aria-expanded', 'true');
    toggleBtn.setAttribute('aria-controls', 'side-nav');
    for (const node of [nav, toggleBtn, tray]) document.registerId(node);
    document.registerSelector('[data-i18n-aria-label]',
        [nav, toggleBtn, tray].filter(node => node.getAttribute('data-i18n-aria-label')));
    const i18n = createI18n({ surface: 'dashboard', load, storage: env.localStorage, warn() {} });
    await i18n.ready;

    const store = new Map();
    if (savedValue !== null) store.set('volt.sidebarCollapsed', savedValue);
    let setCalls = 0;
    const localStorage = {
        getItem(key) {
            if (throwStorage) throw new Error('storage disabled');
            return store.has(key) ? store.get(key) : null;
        },
        setItem(key, value) {
            setCalls += 1;
            if (throwStorage) throw new Error('storage disabled');
            store.set(key, String(value));
        },
    };
    Object.defineProperty(globalThis, 'localStorage', { value: localStorage, writable: true, configurable: true });

    let narrow = isNarrow;
    let repositionCalls = 0;
    window.matchMedia = (query) => ({ matches: query === '(max-width: 560px)' ? narrow : false });

    wireSidebarCollapse(() => { repositionCalls += 1; });

    return {
        document,
        nav,
        toggleBtn,
        tray,
        i18n,
        store,
        getSetCalls: () => setCalls,
        getRepositionCalls: () => repositionCalls,
        setNarrow: (value) => { narrow = !!value; },
    };
}

test('la topbar orizzontale comprime etichette senza spazio laterale o pannelli sfocati', () => {
    const tokensCss = readFileSync(
        new URL('../src/VoltManager/wwwroot/css/tokens.css', import.meta.url), 'utf8');
    assert.match(tokensCss, /--vm-topbar-h:\s*44px;/);
    assert.match(tokensCss, /--vm-topbar-h-compact:\s*40px;/);
    for (const [role, size] of Object.entries({caption: 12, ui: 13, body: 14, subheading: 16, icon: 18, heading: 20})) {
        assert.ok(tokensCss.includes(`--vm-type-${role}: ${size}px;`), role);
    }
    assert.doesNotMatch(sidebarCss, /\b(?:gap|padding(?:-[\w-]+)?|margin(?:-[\w-]+)?):[^;{}]*\b\d+(?:\.\d+)?px/);
    assert.doesNotMatch(sidebarCss, /font-size:\s*[\d.]+px/);
    assert.match(tokensCss, /--vm-space-half:\s*2px;/);
    assert.match(tokensCss, /--vm-bg-neutral:\s*var\(--vm-bg\);/);
    const bar = rule(sidebarCss, '.side-nav');
    assert.match(bar, /width:\s*100%;/);
    assert.match(bar, /flex-direction:\s*row;/);
    assert.match(bar, /height:\s*var\(--vm-topbar-h\);/);
    assert.match(rule(sidebarCss, '.app-main'), /margin-left:\s*0;/);
    const collapsedLabel = rule(sidebarCss, 'body.sidebar-collapsed .side-nav .nav-item .nav-item__label');
    assert.match(collapsedLabel, /position:\s*absolute;/);
    assert.match(collapsedLabel, /overflow:\s*hidden;/);
    assert.doesNotMatch(sidebarCss, /backdrop-filter:\s*blur\(/);
    assert.match(sidebarCss, /@media \(max-width: 720px\)\s*\{[\s\S]*height:\s*var\(--vm-topbar-h-compact\);/);
    assert.doesNotMatch(sidebarCss, /\.nav-item[^{}]*\.material-symbols-outlined\s*\{[^}]*display:\s*none/);
    assert.match(sidebarCss, /@media \(max-width: 720px\)\s*\{[\s\S]*\.vm-dense-shell \.vm-subnav\s*\{[^}]*flex-wrap:\s*wrap;/);
});

test('header topbar, azioni tray/collapse e voci compatte restano raggiungibili', () => {
    const navHtml = indexHtml.match(/<nav id="side-nav"[^>]*>([\s\S]*?)<\/nav>/)?.[1];
    assert.match(navHtml, /id="btn-monitoring-toggle"[\s\S]*id="vm-top-plan"[\s\S]*id="nav-list"[\s\S]*id="vm-top-automation"/);
    assert.doesNotMatch(navHtml, /<h1|side-nav__brand/);
    assert.match(indexHtml, /id="btn-sidebar-toggle"/);
    assert.match(indexHtml, /id="btn-minimize-tray"/);
    assert.match(indexHtml, /id="btn-monitoring-toggle"/);
    assert.doesNotMatch(indexHtml, /id="btn-sidebar-expand"/);

    const navItem = rule(sidebarCss, '.nav-item');
    assert.match(navItem, /display:\s*inline-flex;/);
    assert.match(navItem, /white-space:\s*nowrap;/);

    const toggle = rule(sidebarCss, '.side-nav__toggle,\n.side-nav__tray');
    assert.match(toggle, /width:\s*30px;/);
    assert.match(toggle, /height:\s*30px;/);

    const activeUnderline = rule(sidebarCss, '.side-nav .nav-item.text-secondary-container::after');
    assert.match(activeUnderline, /height:\s*2px;/);
    assert.match(activeUnderline, /background:\s*var\(--vm-accent\);/);

    assert.doesNotMatch(reorgCss, /#side-nav\[data-collapsed="true"\] #nav-list\s*\{[^}]*padding/);
    assert.doesNotMatch(reorgCss, /#side-nav\[data-collapsed="true"\] #nav-list \.nav-item\s*\{[^}]*justify-content:\s*center/);
});

test('il titolo e i comandi finestra restano quelli nativi, senza una seconda caption HTML', () => {
    const xaml = readFileSync(new URL('../src/VoltManager/Shell/MainWindow.xaml', import.meta.url), 'utf8');
    assert.match(xaml, /<Window [^>]*Title="VoltManager"/s);
    assert.doesNotMatch(xaml, /WindowStyle="None"/);
    assert.doesNotMatch(indexHtml, /class="side-nav__title/);
    const active = rule(sidebarCss, '.side-nav .nav-item.text-secondary-container');
    assert.match(active, /background:\s*color-mix\(in srgb, var\(--vm-accent\)/);
});

test('wireSidebarCollapse ripristina stato salvato e alterna subito anche su click rapidi senza transitionend', async (t) => {
    const restored = await mountWireSidebarCollapse(t, { savedValue: '1' });
    assert.equal(restored.document.body.classList.contains('sidebar-collapsed'), true);
    assert.equal(restored.nav.dataset.collapsed, 'true');
    assert.equal(restored.toggleBtn.getAttribute('aria-expanded'), 'false');
    assert.equal(restored.toggleBtn.title, 'Espandi etichette navigazione');
    assert.equal(restored.toggleBtn.getAttribute('aria-label'), 'Espandi etichette navigazione');
    assert.equal(restored.getSetCalls(), 0, 'boot non deve riscrivere localStorage');
    assert.equal(restored.getRepositionCalls(), 1);
    assert.equal(restored.nav.listenerCount('transitionend'), 0);

    const fresh = await mountWireSidebarCollapse(t);
    assert.equal(fresh.document.body.classList.contains('sidebar-collapsed'), false);
    assert.equal(fresh.nav.dataset.collapsed, 'false');
    assert.equal(fresh.toggleBtn.getAttribute('aria-expanded'), 'true');
    assert.equal(fresh.toggleBtn.title, 'Comprimi etichette navigazione');
    assert.equal(fresh.toggleBtn.getAttribute('aria-label'), 'Comprimi etichette navigazione');
    assert.equal(fresh.nav.listenerCount('transitionend'), 0);

    // Rapid consecutive clicks with zero transitionend events must reverse immediately.
    const expectedStates = [true, false, true, false, true];
    for (let i = 0; i < expectedStates.length; i += 1) {
        const expected = expectedStates[i];
        fresh.toggleBtn.dispatchEvent(event('click'));
        assert.equal(fresh.document.body.classList.contains('sidebar-collapsed'), expected);
        assert.equal(fresh.document.body.classList.contains('sidebar-expanding'), false);
        assert.equal(fresh.document.body.classList.contains('sidebar-collapsing'), false);
        assert.equal(fresh.nav.dataset.collapsed, expected ? 'true' : 'false');
        assert.equal(fresh.toggleBtn.getAttribute('aria-expanded'), expected ? 'false' : 'true');
        assert.equal(fresh.toggleBtn.title, expected ? 'Espandi etichette navigazione' : 'Comprimi etichette navigazione');
        assert.equal(fresh.toggleBtn.getAttribute('aria-label'), expected ? 'Espandi etichette navigazione' : 'Comprimi etichette navigazione');
        assert.equal(fresh.store.get('volt.sidebarCollapsed'), expected ? '1' : '0');
    }
    assert.equal(fresh.getSetCalls(), expectedStates.length);
    assert.equal(fresh.getRepositionCalls(), 1 + expectedStates.length);
});

test('wireSidebarCollapse preserva la preferenza salvata sotto <=560px e tollera errori localStorage', async (t) => {
    const narrow = await mountWireSidebarCollapse(t, { savedValue: '0', isNarrow: true });
    assert.equal(narrow.document.body.classList.contains('sidebar-collapsed'), false);
    assert.equal(narrow.store.get('volt.sidebarCollapsed'), '0');
    assert.equal(narrow.getSetCalls(), 0);

    narrow.toggleBtn.dispatchEvent(event('click'));
    assert.equal(narrow.store.get('volt.sidebarCollapsed'), '0');
    assert.equal(narrow.getSetCalls(), 0);
    assert.equal(narrow.document.body.classList.contains('sidebar-collapsed'), false);

    narrow.setNarrow(false);
    narrow.toggleBtn.dispatchEvent(event('click'));
    assert.equal(narrow.store.get('volt.sidebarCollapsed'), '1');
    assert.equal(narrow.document.body.classList.contains('sidebar-collapsed'), true);

    const noStorage = await mountWireSidebarCollapse(t, { throwStorage: true });
    assert.equal(noStorage.document.body.classList.contains('sidebar-collapsed'), false);
    noStorage.toggleBtn.dispatchEvent(event('click'));
    assert.equal(noStorage.document.body.classList.contains('sidebar-collapsed'), true);
});

function assertTopbarLabels(h, language, collapsed) {
    const [main, compress, expand, tray] = topbarText[language];
    const label = collapsed ? expand : compress;
    assert.equal(h.nav.getAttribute('aria-label'), main);
    assert.equal(h.toggleBtn.title, label);
    assert.equal(h.toggleBtn.getAttribute('aria-label'), label);
    assert.equal(h.tray.title, tray);
    assert.equal(h.tray.getAttribute('aria-label'), tray);
    assert.equal(h.toggleBtn.getAttribute('aria-expanded'), collapsed ? 'false' : 'true');
}

test('before translation the controls are named without showing a stale static tooltip', () => {
    for (const id of ['btn-sidebar-toggle', 'btn-minimize-tray']) {
        assert.match(topbarTag(id), /\saria-label="[^"]+"/);
        assert.doesNotMatch(topbarTag(id), /\stitle=/);
    }
});

for (const language of Object.keys(topbarText)) {
    test('topbar labels use the selected language without changing state: ' + language, async (t) => {
        const h = await mountWireSidebarCollapse(t, { language, savedValue: '1' });
        assertTopbarLabels(h, language, true);
        h.toggleBtn.dispatchEvent(event('click'));
        assertTopbarLabels(h, language, false);
        h.document.activeElement = h.toggleBtn;
        const next = language === 'zh' ? 'es' : 'zh';
        const repositionCalls = h.getRepositionCalls();
        const storageCalls = h.getSetCalls();
        await h.i18n.setLang(next);
        assertTopbarLabels(h, next, false);
        assert.equal(h.getRepositionCalls(), repositionCalls);
        assert.equal(h.getSetCalls(), storageCalls);
        assert.equal(h.store.get('volt.sidebarCollapsed'), '0');
        assert.equal(h.document.activeElement, h.toggleBtn);
        h.toggleBtn.dispatchEvent(event('click'));
        assertTopbarLabels(h, next, true);
    });
}

test('topbar follows the existing fallback for an unrecognized locale', async (t) => {
    const h = await mountWireSidebarCollapse(t, { language: 'de-DE' });
    assert.equal(h.i18n.getLang(), 'it');
    assertTopbarLabels(h, 'it', false);
});

test('topbar uses English if loading a supported language fails', async (t) => {
    const h = await mountWireSidebarCollapse(t, {
        language: 'es',
        load: (language, surface) => language === 'es'
            ? Promise.reject(new Error('Synthetic missing Spanish catalog'))
            : loadSurfaceCatalogs(language, surface),
    });
    assert.equal(h.i18n.getLang(), 'en');
    assertTopbarLabels(h, 'en', false);
});

test('an incomplete catalog never shows internal translation keys', async (t) => {
    const h = await mountWireSidebarCollapse(t, { language: 'it', savedValue: '1', load: async () => ({}) });
    assertTopbarLabels(h, 'it', true);
});

test('settings separator and indicator position retain their layout contract', () => {
    const footer = rule(sidebarCss, '.side-nav .vm-nav-footer-item');
    assert.match(footer, /margin-left:\s*var\(--vm-space-half\);/);
    assert.match(footer, /border-left:\s*1px solid/);
    assert.doesNotMatch(sidebarCss, /#app-main:has\(#view-overview:not\(\.hidden\)\) \.vm-topbar\s*\{\s*display:\s*none;\s*\}/);

    const parent = { getBoundingClientRect: () => ({ top: 100 }) };
    const indicator = { offsetParent: parent, style: {} };
    const document = {
        documentElement: { dataset: {} },
        getElementById: id => ({ 'nav-indicator': indicator })[id] || null,
        querySelector: () => null,
        querySelectorAll: () => [],
        addEventListener() {},
        dispatchEvent() {},
    };
    const { api } = createRouter({ win: { document }, doc: document, api: {}, Host: null });
    assert.match(indexHtml, /<li class="vm-nav-footer-item"><a[^>]*data-view="settings"/);
    const settingsLink = { getBoundingClientRect: () => ({ top: 620, height: 48 }) };
    api.positionIndicator(settingsLink);
    assert.equal(indicator.style.top, '520px');
    assert.equal(indicator.style.height, '48px');
});

test('positions the sidebar indicator relative to its offset parent', () => {
    const parent = {
        getBoundingClientRect: () => ({ top: 100 })
    };
    const indicator = {
        offsetParent: parent,
        parentElement: parent,
        style: {}
    };
    const list = {
        getBoundingClientRect: () => ({ top: 124 })
    };
    const link = {
        getBoundingClientRect: () => ({ top: 188, height: 48 })
    };
    const elements = {
        'nav-indicator': indicator,
        'nav-list': list
    };
    const document = {
        documentElement: { dataset: {} },
        getElementById: id => elements[id] || null,
        querySelector: () => null,
        querySelectorAll: () => [],
        addEventListener() {},
        dispatchEvent() {},
    };

    const { api } = createRouter({ win: { document }, doc: document, api: {}, Host: null });
    api.positionIndicator(link);

    assert.equal(indicator.style.top, '88px');
    assert.equal(indicator.style.height, '48px');
});

test('layout compatto 664x420/680x460 fa wrapping subnav e mantiene motivo piano in Panoramica', () => {
    const overviewCss = readFileSync(
        new URL('../src/VoltManager/wwwroot/css/sections/overview.css', import.meta.url), 'utf8');
    const statusJs = readFileSync(
        new URL('../src/VoltManager/wwwroot/js/sections/overview/status.js', import.meta.url), 'utf8');
    const compact = sidebarCss.slice(sidebarCss.indexOf('@media (max-width: 720px)'));
    assert.match(compact, /\.vm-dense-shell \.vm-subnav\s*\{[^}]*flex-wrap:\s*wrap;[^}]*overflow-x:\s*visible;/s);
    assert.match(compact, /\.vm-dense-shell \.vm-subnav__item\s*\{[^}]*min-width:\s*0;[^}]*white-space:\s*normal;/s);
    assert.match(overviewCss, /@container vm-overview \(max-width:\s*660px\)/);
    assert.match(indexHtml, /<button[^>]*id="btn-monitoring-toggle"/);
    assert.match(indexHtml, /id="ov-plan-reason"/);
    assert.match(statusJs, /set\('ov-plan-reason'/);
    assert.equal([...indexHtml.matchAll(/data-theme-choice="([^"]+)"/g)].length, 3);
    assert.match(readFileSync(new URL('../src/VoltManager/wwwroot/js/core/router.js', import.meta.url), 'utf8'), /setAttribute\('aria-current',\s*'page'\)/);
});

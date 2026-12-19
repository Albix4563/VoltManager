import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import { createDocumentHarness, FakeNode } from './helpers/dom-harness.mjs';

const layout = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/ui-reorganization.layout.js', import.meta.url),
  'utf8'
);
const router = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/ui-reorganization.js', import.meta.url),
  'utf8'
);
const lifecycleSource = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/view-lifecycle.js', import.meta.url),
  'utf8'
);
const keepAwakeSource = readFileSync(
  new URL('../src/VoltManager/wwwroot/js/power-keep-awake.js', import.meta.url),
  'utf8'
);
const css = readFileSync(
  new URL('../src/VoltManager/wwwroot/css/ui-reorganization.css', import.meta.url),
  'utf8'
);
const indexHtml = readFileSync(
  new URL('../src/VoltManager/wwwroot/index.html', import.meta.url),
  'utf8'
);

test('dense views keep compact navigation horizontal at every viewport width', () => {
  for (const view of ['monitoring', 'power-plans', 'automations', 'system-tools', 'settings']) {
    assert.match(layout, new RegExp(`denseShell\\('${view}'`));
  }

  assert.match(css, /\.vm-dense-shell\s*\{[^}]*grid-template-columns\s*:\s*minmax\(0,\s*1fr\)/s);
  assert.doesNotMatch(css, /\.vm-dense-shell\s*\{[^}]*grid-template-columns\s*:\s*220px\s+minmax\(0,\s*1fr\)/s);
  assert.match(css, /\.vm-dense-shell\s+\.vm-subnav\s*\{[^}]*flex-direction\s*:\s*row[^}]*overflow-x\s*:\s*auto/s);
  assert.doesNotMatch(css, /\.vm-dense-shell\s+\.vm-subnav\s*\{[^}]*flex-direction\s*:\s*column/s);
});

test('sidebar has three groups and settings footer; views have at most four tabs', () => {
  const sidebar = layout.slice(layout.indexOf('api.installSidebar ='), layout.indexOf('api.installTopStatus ='));
  assert.deepEqual([...sidebar.matchAll(/data-vm-i18n="(nav_main|nav_energy|nav_tools)"/g)].map(m => m[1]), ['nav_main', 'nav_energy', 'nav_tools']);
  assert.match(sidebar, /item\('settings', 'settings', 'nav_settings', true\)/);
  assert.match(sidebar, /vm-nav-footer-item/);
  let total = 0;
  for (const view of ['monitoring', 'power-plans', 'automations', 'system-tools', 'widgets', 'settings']) {
    const items = layout.match(new RegExp(`denseShell\\('${view}', \\[([\\s\\S]*?)\\]`));
    assert.ok(items, view);
    const count = [...items[1].matchAll(/\{ id: '/g)].length;
    assert.ok(count <= 4, view);
    total += count;
  }
  assert.equal(total, 21);
});

test('tutte le viste condividono la stessa larghezza fluida e centrata', () => {
  assert.match(layout, /section\.className = 'view vm-reorg-view\b/);
  assert.match(css, /\.vm-reorg-view\s*\{[^}]*\bwidth:\s*100%;[^}]*max-width:\s*\d+px;[^}]*margin-inline:\s*auto;/);
  assert.doesNotMatch(css, /(?:\.vm-settings-list|#vm-power-active|#vm-power-source|#vm-system-memory\s+#ram-panel|#vm-settings-info\s*>\s*\.glass-panel)[^{}]*\{[^}]*max-width:\s*\d+px/);
  assert.match(css, /#vm-power-active\s*>\s*\*\s*,\s*#vm-power-source\s*>\s*\*\s*,\s*#vm-automation-gaming\s*>\s*\*\s*\{[^}]*max-width:\s*100%;/);
});

test('overview status uses unboxed rows instead of nested square tiles', () => {
  assert.match(css, /\.vm-status-card\s*\{[^}]*display\s*:\s*grid[^}]*border\s*:\s*0[^}]*background\s*:\s*transparent/s);
  assert.match(css, /\.vm-status-card__header\s*\{[^}]*display\s*:\s*contents/s);
  assert.match(css, /\.vm-status-card__header\s*>\s*\.material-symbols-outlined\s*\{[^}]*background\s*:\s*transparent/s);
});

test('top status stays readable without boxed rails, dividers or shortcut tiles', () => {
  assert.match(layout, /class="vm-status-rail"[\s\S]*id="vm-top-plan"[\s\S]*id="vm-top-battery"[\s\S]*id="vm-top-automation"/);
  assert.match(layout, /<\/div>\s*<button type="button" id="vm-global-search-button"/);
  assert.doesNotMatch(layout, /class="vm-top-chip"/);
  assert.doesNotMatch(layout, /<kbd[^>]*>Ctrl K<\/kbd>/);

  assert.match(css, /\.vm-status-rail\s*\{[^}]*display\s*:\s*inline-flex[^}]*border\s*:\s*0[^}]*background\s*:\s*transparent/s);
  assert.doesNotMatch(css, /\.vm-status-item\s*\+\s*\.vm-status-item\s*\{[^}]*border-inline-start\s*:/s);
  assert.match(css, /\.vm-status-item--plan\s+strong\s*\{[^}]*color\s*:\s*var\(--vm-accent\)/s);
  assert.match(css, /\.vm-search-trigger\s*\{[^}]*width\s*:\s*40px[^}]*height\s*:\s*40px[^}]*border\s*:\s*0[^}]*border-radius\s*:\s*50%[^}]*background\s*:\s*transparent/s);
  assert.doesNotMatch(css, /\.vm-status-item\s+strong\s*\{[^}]*max-width\s*:/s);
  assert.doesNotMatch(css, /\.vm-status-item\s+strong\s*\{[^}]*text-overflow\s*:\s*ellipsis/s);
  assert.match(css, /@media\s*\(max-width:\s*1280px\)[\s\S]*\.vm-status-item__label\s*\{[^}]*display\s*:\s*none/s);
  assert.match(css, /@media\s*\(max-width:\s*700px\)[\s\S]*\.vm-status-item--automation\s*\{[^}]*display\s*:\s*none/s);
});

test('Power Plans exposes Keep Awake as its own persisted subview', () => {
  assert.match(layout, /\{ id: 'keep-awake', icon: 'bedtime_off', label: 'tab_keep_awake' \}/);
  assert.match(layout, /panel\('power-plans', 'keep-awake',[\s\S]*id="vm-keep-awake"/);
  assert.doesNotMatch(router, /move\(\$\('keep-awake-mount'\), \$\('vm-keep-awake'\)\)/);
  assert.match(
    keepAwakeSource,
    /getElementById\('vm-keep-awake'\) \|\| document\.getElementById\('keep-awake-mount'\)/
  );
});

test('il pannello Mantieni PC attivo usa tutta la larghezza della scheda', () => {
  assert.match(css, /#vm-keep-awake\s*\{[^}]*width\s*:\s*100%\s*;/s);
  assert.doesNotMatch(css, /#vm-keep-awake\s*\{[^}]*(?:width|max-width)\s*:[^;}]*\dpx/s);
});

test('Settings exposes Maintenance and relocates backup and diagnostics into it', () => {
  assert.match(layout, /\{ id: 'maintenance', icon: 'build', label: 'tab_maintenance' \}/);
  assert.match(layout, /panel\('settings', 'maintenance',[\s\S]*id="vm-settings-maintenance"/);
  assert.match(router, /move\(\$\('pref-backup'\), \$\('vm-detail-panel-maintenance-backup'\)/);
  assert.match(router, /move\(\$\('pref-diagnostics'\), \$\('vm-detail-panel-maintenance-diagnostics'\)/);
  assert.match(router, /move\(\$\('vm-auto-update-preferences'\), \$\('vm-detail-panel-maintenance-auto'\)/);
  assert.match(indexHtml, /id="pref-diagnostics"[\s\S]*?id="btn-export-diagnostics"[\s\S]*?id="btn-open-logs"/);
});

test('ordinary view, panel and contents are never animated as a group', () => {
  assert.doesNotMatch(css, /animation:\s*vmReorg(?:View|Panel|Group)In/);
  assert.match(css, /\.vm-subview\.active\s*\{[^}]*display:\s*flex/);
  assert.match(css, /prefers-reduced-motion:\s*reduce/);
});

test('subviews expose accessible tab semantics', () => {
  assert.match(layout, /aria-controls="vm-panel-\$\{group\}-\$\{item\.id\}"/);
  assert.match(layout, /role="tabpanel"/);
  assert.match(layout, /aria-labelledby="vm-tab-\$\{group\}-\$\{id\}"/);
});

test('relocated UI keeps literal DOM ids unique', () => {
  const literalIds = [indexHtml, layout]
    .flatMap(source => [...source.matchAll(/\bid="([^"$]+)"/g)].map(match => match[1]));
  const duplicates = literalIds.filter((id, index) => literalIds.indexOf(id) !== index);
  assert.deepEqual([...new Set(duplicates)], []);
});

test('reorganized views avoid collisions with legacy view ids', () => {
  assert.ok(layout.includes("section.id = api.el('view-' + id) ? 'vm-view-' + id : 'view-' + id;"));
  assert.ok(router.includes('.vm-reorg-view[data-vm-view='));
});

function loadRouterHarness() {
  const document = createDocumentHarness();
  const location = { hash: '' };
  const windowEvents = new Map();
  const window = {
    VoltUiReorg: {},
    addEventListener(name, handler) { windowEvents.set(name, handler); },
  };
  const emitted = [];
  const originalDispatch = document.dispatchEvent.bind(document);
  document.dispatchEvent = evt => {
    emitted.push({ type: evt.type, detail: evt.detail });
    return originalDispatch(evt);
  };
  const context = vm.createContext({
    window,
    document,
    location,
    history: { replaceState(_state, _title, hash) { location.hash = hash; } },
    CustomEvent: class { constructor(type, options = {}) { this.type = type; this.detail = options.detail; } },
    MouseEvent: class { constructor(type, options = {}) { this.type = type; Object.assign(this, options); } },
    Event: class { constructor(type, options = {}) { this.type = type; Object.assign(this, options); } },
    MutationObserver: class { observe() {} },
    getComputedStyle: () => ({ display: 'block' }),
    setTimeout: handler => { handler(); return 1; },
    clearTimeout() {},
    console,
  });
  window.window = window;
  window.document = document;
  vm.runInContext(lifecycleSource, context);
  vm.runInContext(router, context);
  return { api: window.VoltUiReorg, lifecycle: window.VoltViewLifecycle, document, emitted, location };
}

test('legacy system link opens scheduled automations from overview and rules', () => {
  const h = loadRouterHarness();
  const nav = h.document.registerId(new FakeNode({ id: 'nav-list' }));
  const overview = new FakeNode({ dataset: { vmView: 'overview' }, classes: ['vm-reorg-view'] });
  const automations = new FakeNode({ dataset: { vmView: 'automations' }, classes: ['vm-reorg-view', 'hidden'] });
  h.document.registerSelector('.vm-reorg-view[data-vm-view="overview"]', overview);
  h.document.registerSelector('.vm-reorg-view[data-vm-view="automations"]', automations);
  h.document.registerSelector('.vm-reorg-view', [overview, automations]);
  h.document.dispatchEvent({ type: 'DOMContentLoaded' });
  const link = new FakeNode({ tagName: 'A', dataset: { view: 'system' } });
  link.closest = selector => selector === 'a[data-view]' ? link : null;

  for (const start of ['overview', 'automations']) {
    h.api.activateView(start, true);
    if (start === 'automations') h.api.activateSubview('automations', 'rules');
    let prevented = false;
    nav.dispatchEvent({ type: 'click', target: link, preventDefault() { prevented = true; }, stopImmediatePropagation() {} });
    assert.equal(prevented, true);
    assert.equal(h.api.state.view, 'automations');
    assert.equal(h.api.state.subviews.automations, 'scheduled');
    assert.equal(automations.classList.contains('hidden'), false);
  }
});

test('legacy subview aliases resolve and open their disclosures', () => {
  const h = loadRouterHarness();
  const history = h.document.registerId(new FakeNode({ id: 'vm-power-history-disclosure' }));
  const changelog = h.document.registerId(new FakeNode({ id: 'vm-changelog-disclosure' }));
  for (const [view, oldTab, targetView, targetTab] of [
    ['monitoring', 'temperatures', 'monitoring', 'hardware'],
    ['monitoring', 'storage', 'system-tools', 'storage'],
    ['power-plans', 'history', 'power-plans', 'active'],
    ['automations', 'protections', 'automations', 'gaming'],
    ['system-tools', 'scheduled', 'automations', 'scheduled'],
    ['settings', 'info', 'settings', 'updates'],
    ['settings', 'changelog', 'settings', 'updates'],
  ]) {
    h.api.activateSubview(view, oldTab);
    assert.equal(h.api.state.subviews[targetView], targetTab, `${view}/${oldTab}`);
  }
  assert.equal(history.open, true);
  assert.equal(changelog.open, true);
  const before = JSON.stringify(h.api.state.subviews);
  h.api.activateSubview('monitoring', 'not-a-tab');
  assert.equal(JSON.stringify(h.api.state.subviews), before);
});

test('activating a main view updates visible state, navigation state, hash and emitted events', () => {
  const h = loadRouterHarness();
  const overview = new FakeNode({ dataset: { vmView: 'overview' }, classes: ['vm-reorg-view', 'flex'] });
  const settings = new FakeNode({ dataset: { vmView: 'settings' }, classes: ['vm-reorg-view', 'hidden'] });
  const legacyView = new FakeNode({ classes: ['vm-legacy-view', 'flex'] });
  const overviewLink = new FakeNode({ dataset: { view: 'overview' } });
  const settingsLink = new FakeNode({ dataset: { view: 'settings' } });
  const main = h.document.registerId(new FakeNode({ id: 'main-content' }));

  h.document.registerSelector('.vm-reorg-view[data-vm-view="settings"]', settings);
  h.document.registerSelector('.vm-reorg-view', [overview, settings]);
  h.document.registerSelector('.vm-legacy-view', [legacyView]);
  h.document.registerSelector('#nav-list .nav-item[data-view]', [overviewLink, settingsLink]);

  h.api.activateView('settings', true);

  assert.equal(h.api.state.view, 'settings');
  assert.equal(settings.classList.contains('flex'), true);
  assert.equal(settings.classList.contains('hidden'), false);
  assert.equal(settings.getAttribute('aria-hidden'), 'false');
  assert.equal(overview.classList.contains('hidden'), true);
  assert.equal(legacyView.classList.contains('hidden'), true);
  assert.equal(settingsLink.classList.contains('font-bold'), true);
  assert.equal(overviewLink.classList.contains('font-bold'), false);
  assert.equal(main.scrollTop, 0);
  assert.equal(h.location.hash, '#settings');
  assert.equal(h.emitted.some(evt => evt.type === 'voltuiviewchanged' && evt.detail.view === 'settings'), true);
});

test('activating a subview updates tab/panel state and emits the resulting selection', () => {
  const h = loadRouterHarness();
  const generalTab = new FakeNode({ dataset: { vmSubnavTarget: 'general' }, classes: ['active'] });
  const appearanceTab = new FakeNode({ dataset: { vmSubnavTarget: 'appearance' } });
  const generalPanel = new FakeNode({ dataset: { vmPanel: 'general' }, classes: ['active'] });
  const appearancePanel = new FakeNode({ dataset: { vmPanel: 'appearance' }, classes: ['hidden'] });
  h.document.registerSelector('[data-vm-subnav-group="settings"]', [generalTab, appearanceTab]);
  h.document.registerSelector('[data-vm-panel-group="settings"]', [generalPanel, appearancePanel]);

  h.api.activateSubview('settings', 'appearance');

  assert.equal(h.api.state.subviews.settings, 'appearance');
  assert.equal(appearanceTab.classList.contains('active'), true);
  assert.equal(appearanceTab.getAttribute('aria-selected'), 'true');
  assert.equal(appearanceTab.tabIndex, 0);
  assert.equal(generalTab.getAttribute('aria-selected'), 'false');
  assert.equal(generalTab.tabIndex, -1);
  assert.equal(appearancePanel.classList.contains('active'), true);
  assert.equal(appearancePanel.classList.contains('hidden'), false);
  assert.equal(generalPanel.classList.contains('hidden'), true);
  assert.equal(h.emitted.some(evt => evt.type === 'voltuisubviewchanged'
    && evt.detail.group === 'settings' && evt.detail.view === 'appearance'), true);
});

test('reorganized routing drives one lifecycle activation per effective subview change', () => {
  const h = loadRouterHarness();
  const calls = [];
  h.lifecycle.register('settings-appearance', {
    matches: route => route.view === 'settings' && route.subviews.settings === 'appearance',
    init: () => calls.push('init'),
    activate: () => calls.push('activate'),
    deactivate: () => calls.push('deactivate'),
  });

  const settings = new FakeNode({ dataset: { vmView: 'settings' }, classes: ['vm-reorg-view', 'hidden'] });
  const main = h.document.registerId(new FakeNode({ id: 'main-content' }));
  const generalTab = new FakeNode({ dataset: { vmSubnavTarget: 'general' }, classes: ['active'] });
  const appearanceTab = new FakeNode({ dataset: { vmSubnavTarget: 'appearance' } });
  const generalPanel = new FakeNode({ dataset: { vmPanel: 'general' }, classes: ['active'] });
  const appearancePanel = new FakeNode({ dataset: { vmPanel: 'appearance' }, classes: ['hidden'] });
  h.document.registerSelector('.vm-reorg-view[data-vm-view="settings"]', settings);
  h.document.registerSelector('.vm-reorg-view', [settings]);
  h.document.registerSelector('.vm-legacy-view', []);
  h.document.registerSelector('#nav-list .nav-item[data-view]', []);
  h.document.registerSelector('[data-vm-subnav-group="settings"]', [generalTab, appearanceTab]);
  h.document.registerSelector('[data-vm-panel-group="settings"]', [generalPanel, appearancePanel]);

  h.api.activateView('settings', false);
  h.api.activateSubview('settings', 'appearance');
  h.api.activateSubview('settings', 'appearance');
  h.api.activateSubview('settings', 'general');

  assert.equal(main.scrollTop, 0);
  assert.deepEqual(calls, ['init', 'activate', 'deactivate']);
});
test('widgets are split into Widget, Appearance and Launcher subviews', () => {
  assert.match(layout, /denseShell\('widgets', \[/);
  for (const id of ['widget', 'appearance', 'launcher']) {
    assert.match(layout, new RegExp(`\\{ id: '${id}'`));
  }
  assert.match(layout, /panel\('widgets', 'widget',[\s\S]*id="vm-widgets-content"/);
  assert.match(layout, /panel\('widgets', 'appearance',[\s\S]*id="vm-widgets-appearance"/);
  assert.match(layout, /panel\('widgets', 'launcher',[\s\S]*id="vm-widgets-launcher"/);
  assert.match(router, /widgets: 'widget'/);
  assert.match(router, /vm-widget-filter-empty/);
});

test('overview keeps every live reading and action, with real metrics inside the suggestions mount', () => {
  const document = createDocumentHarness();
  const main = document.registerId(new FakeNode({ id: 'main-content' }));
  const window = {};
  vm.runInNewContext(layout, { document, window });
  window.VoltUiReorg.installViews();
  const overview = main.children[0].children.find(node => node.dataset.vmView === 'overview');
  assert.equal(overview.id, 'view-overview');
  const html = overview.innerHTML;
  const mount = '<div class="vm-overview-grid">';
  assert.equal(html.split(mount).length, 2, 'one anchor for the tour and suggestions module');

  // Inspect the mounted template rather than hashing its copy, spacing or button styles.
  const start = html.indexOf(mount) + mount.length;
  const elements = html.slice(start).matchAll(/<\/?div\b[^>]*>/g);
  let depth = 1, end = -1;
  for (const tag of elements) {
    depth += tag[0].startsWith('</') ? -1 : 1;
    if (depth === 0) { end = start + tag.index; break; }
  }
  assert.ok(end > start);
  const primary = html.slice(start, end);
  const ids = (source, prefix) => [...source.matchAll(new RegExp(`\\bid="${prefix}([^" ]+)"`, 'g'))].map(m => m[1]);
  assert.deepEqual(ids(primary, 'ov-status-'), ['plan','power','monitoring','override','automation']);
  assert.deepEqual([...primary.matchAll(/data-vm-action="([^"]+)"/g)].map(m => m[1]),
    ['saver','balanced','performance','automatic','gaming','keep-awake']);
  assert.deepEqual(ids(primary, 'ov-metric-'), ['cpu','gpu','ram','disk']);
  assert.deepEqual(ids(primary, 'ov-meter-'), ['cpu','gpu','ram','disk']);
  assert.match(primary, /data-vm-go="monitoring"/);
  const secondary = html.slice(end);
  assert.match(secondary, /id="vm-brightness-card"[^>]*data-vm-brightness-only[^>]*data-vm-laptop-only/);
  for (const control of ['decrease','range','increase','value']) assert.ok(secondary.includes(`id="vm-brightness-${control}"`));
  assert.deepEqual(ids(secondary, 'ov-auto-'), ['rules','profile','gaming','scheduled']);
  assert.match(secondary, /data-vm-go="automations"/);
});

test('power, automations and system panels separate primary tasks from advanced actions', () => {
  assert.match(layout, /id="vm-power-advanced"[\s\S]*vm-advanced-cleanup[\s\S]*id="vm-power-advanced-actions"/);
  assert.match(layout, /id="vm-automation-master"/);
  assert.match(layout, /id="vm-rules-sampling"[\s\S]*id="vm-automation-sampling"/);
  assert.match(layout, /id="vm-monitoring-hardware"/);
  assert.doesNotMatch(layout, /id="vm-sensors-empty"/);
  assert.match(layout, /id="vm-system-scheduled"/);
});

test('Aggiornamenti distribuisce testo e comandi su colonne fluide senza vuoti laterali', () => {
  assert.match(indexHtml, /class="vm-update-layout relative z-10"/);
  assert.match(indexHtml, /class="vm-update-controls flex flex-col gap-sm items-stretch"/);
  assert.match(css, /\.vm-update-layout\s*\{[^}]*display:\s*grid[^}]*grid-template-columns:\s*repeat\(auto-fit,\s*minmax\(min\(100%,\s*320px\),\s*1fr\)\)[^}]*align-items:\s*start/s);
  assert.match(css, /\.vm-update-layout\s*>\s*\*\s*\{[^}]*min-width:\s*0/s);
  assert.match(css, /\.vm-update-controls\s*>\s*button\s*\{[^}]*white-space:\s*normal/s);
  assert.doesNotMatch(css, /#vm-settings-updates\s*>\s*\.glass-panel\s*\{[^}]*max-width:\s*\d+px/s);
});

test('updates and info prioritize the primary action and compact history', () => {
  assert.match(layout, /panel\('settings', 'updates',[\s\S]*vm-changelog-disclosure/);
  assert.match(layout, /panel\('settings', 'updates',[\s\S]*vm-settings-info/);
  assert.match(router, /vm-info-card/);
  assert.match(css, /\.vm-disclosure/);
});

test('new empty and compact states are localized in every supported locale', () => {
  const catalogs = readFileSync(
    new URL('../src/VoltManager/wwwroot/js/i18n.catalogs.js', import.meta.url),
    'utf8'
  );
  const context = vm.createContext({ window: {} });
  vm.runInContext(catalogs, context);
  const namespace = context.window.VoltI18nCatalogs.namespaces.uiReorganization;
  const keys = [
    'tab_widgets_catalog', 'tab_widgets_appearance', 'tab_widgets_launcher',
    'widget_filter_empty', 'widget_filter_show_all',
    'advanced_cleanup_title', 'advanced_cleanup_hint', 'power_source_behavior_title',
    'rules_sampling_details', 'tab_protections',
    'tab_scheduled', 'memory_hint', 'settings_window_group', 'settings_controls_group',
    'changelog_compact_hint',
  ];
  for (const locale of ['it', 'en', 'es', 'zh']) {
    for (const key of keys) {
      assert.ok(namespace[locale][key], `missing uiReorganization.${locale}.${key}`);
    }
  }
});

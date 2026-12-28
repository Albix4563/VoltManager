import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createDocumentHarness, FakeNode } from './helpers/dom-harness.mjs';
import { namespaces } from './i18n-catalogs.mjs';
import { createLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';
import { createRouter, ROUTES, DETAIL_ROUTES } from '../src/VoltManager/wwwroot/js/core/router.js';
import { createRouterActions } from '../src/VoltManager/wwwroot/js/core/router-actions.js';
import { canonicalParts } from '../src/VoltManager/wwwroot/js/core/reveal.js';
import { installBrowser } from './helpers/browser-env.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createKeepAwake } from '../src/VoltManager/wwwroot/js/sections/power-plans/keep-awake.js';

const css = [
  '../src/VoltManager/wwwroot/css/layout.css',
  '../src/VoltManager/wwwroot/css/components.css',
  '../src/VoltManager/wwwroot/css/sections/overview.css',
  '../src/VoltManager/wwwroot/css/sections/monitoring.css',
  '../src/VoltManager/wwwroot/css/sections/power-plans.css',
  '../src/VoltManager/wwwroot/css/sections/automations.css',
  '../src/VoltManager/wwwroot/css/sections/widgets-catalog.css',
  '../src/VoltManager/wwwroot/css/sections/settings.css',
].map(file => readFileSync(new URL(file, import.meta.url), 'utf8')).join('\n');
const indexHtml = readFileSync(
  new URL('../src/VoltManager/wwwroot/index.html', import.meta.url),
  'utf8'
);

test('dense views keep compact navigation horizontal at every viewport width', () => {
  for (const view of ['monitoring', 'power-plans', 'automations', 'settings']) {
    assert.match(indexHtml, new RegExp(`data-vm-dense="${view}"`));
  }

  assert.match(css, /\.vm-dense-shell\s*\{[^}]*grid-template-columns\s*:\s*minmax\(0,\s*1fr\)/s);
  assert.doesNotMatch(css, /\.vm-dense-shell\s*\{[^}]*grid-template-columns\s*:\s*220px\s+minmax\(0,\s*1fr\)/s);
  assert.match(css, /\.vm-dense-shell\s+\.vm-subnav\s*\{[^}]*flex-direction\s*:\s*row[^}]*overflow-x\s*:\s*auto/s);
  assert.doesNotMatch(css, /\.vm-dense-shell\s+\.vm-subnav\s*\{[^}]*flex-direction\s*:\s*column/s);
});

test('sidebar has three groups and settings footer; views have at most four tabs', () => {
  const sidebarStart = indexHtml.indexOf('id="nav-list"');
  const sidebar = indexHtml.slice(sidebarStart, indexHtml.indexOf('</ul>', sidebarStart));
  assert.deepEqual([...sidebar.matchAll(/data-vm-i18n="(nav_main|nav_energy|nav_tools)"/g)].map(m => m[1]), ['nav_main', 'nav_energy', 'nav_tools']);
  assert.match(sidebar, /class="vm-nav-footer-item"[\s\S]*data-view="settings"/);
  let total = 0;
  for (const view of ['monitoring', 'power-plans', 'automations', 'widgets', 'settings']) {
    const count = ROUTES[view].length;
    assert.ok(count <= 4, view);
    for (const id of ROUTES[view]) {
      assert.match(indexHtml, new RegExp(`id="vm-tab-${view}-${id}"`));
    }
    total += count;
  }
  assert.equal(total, 17);
});

test('tutte le viste condividono la stessa larghezza fluida e centrata', () => {
  assert.match(indexHtml, /class="view vm-reorg-view\b/);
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
  assert.match(indexHtml, /class="vm-status-rail"[\s\S]*id="vm-top-plan"[\s\S]*id="vm-top-battery"[\s\S]*id="vm-top-automation"/);
  assert.doesNotMatch(indexHtml, /class="vm-top-chip"/);
  assert.doesNotMatch(indexHtml, /<kbd[^>]*>Ctrl K<\/kbd>/);

  assert.match(css, /\.vm-status-rail\s*\{[^}]*display\s*:\s*inline-flex[^}]*border\s*:\s*0[^}]*background\s*:\s*transparent/s);
  assert.doesNotMatch(css, /\.vm-status-item\s*\+\s*\.vm-status-item\s*\{[^}]*border-inline-start\s*:/s);
  assert.match(css, /\.vm-status-item--plan\s+strong\s*\{[^}]*color\s*:\s*var\(--vm-accent\)/s);
  assert.doesNotMatch(css, /\.vm-status-item\s+strong\s*\{[^}]*max-width\s*:/s);
  assert.doesNotMatch(css, /\.vm-status-item\s+strong\s*\{[^}]*text-overflow\s*:\s*ellipsis/s);
  assert.match(css, /@media\s*\(max-width:\s*1280px\)[\s\S]*\.vm-status-item__label\s*\{[^}]*display\s*:\s*none/s);
  assert.match(css, /@media\s*\(max-width:\s*700px\)[\s\S]*\.vm-status-item--automation\s*\{[^}]*display\s*:\s*none/s);
});

test('Power Plans exposes Keep Awake as its own persisted subview', (t) => {
  assert.match(indexHtml, /id="vm-tab-power-plans-keep-awake"[\s\S]*data-vm-i18n="tab_keep_awake"/);
  assert.match(indexHtml, /id="vm-panel-power-plans-keep-awake"[\s\S]*id="vm-keep-awake"/);

  for (const mountId of ['vm-keep-awake', 'keep-awake-mount']) {
    const env = installBrowser({ timers: false });
    t.after(env.restore);
    installBridge();
    const target = env.document.registerId(new FakeNode({ id: mountId }));
    let mounted = '';
    Object.defineProperty(target, 'innerHTML', {
      get: () => mounted,
      set: value => {
        mounted = value;
        for (const [, id] of value.matchAll(/\bid="([^"]+)"/g)) {
          env.document.registerId(new FakeNode({ id }));
        }
      },
    });
    const lifecycle = createLifecycle(env.window);
    const keepAwake = createKeepAwake({ tt: k => k, lifecycle, refreshPowerLabels() {}, checkBatteryPresence() {} });
    assert.equal(keepAwake.descriptor.matches({ view: 'power-plans', subviews: { 'power-plans': 'keep-awake' } }), true);
    keepAwake.descriptor.init();
    assert.match(mounted, /id="keep-awake-panel"/, `expected keep-awake panel mounted into #${mountId}`);
    keepAwake.descriptor.dispose();
  }
});

test('il pannello Mantieni PC attivo usa tutta la larghezza della scheda', () => {
  assert.match(css, /#vm-keep-awake\s*\{[^}]*width\s*:\s*100%\s*;/s);
  assert.doesNotMatch(css, /#vm-keep-awake\s*\{[^}]*(?:width|max-width)\s*:[^;}]*\dpx/s);
});

test('Settings exposes Maintenance and hosts backup, auto-update, and diagnostics natively', () => {
  assert.match(indexHtml, /id="vm-tab-settings-maintenance"[\s\S]*data-vm-i18n="tab_maintenance"/);
  assert.match(indexHtml, /id="vm-panel-settings-maintenance"[\s\S]*id="vm-settings-maintenance"/);
  assert.match(indexHtml, /id="vm-detail-panel-maintenance-backup"[\s\S]*id="pref-backup"/);
  assert.match(indexHtml, /id="vm-detail-panel-maintenance-auto"[\s\S]*id="vm-auto-update-preferences"/);
  assert.match(indexHtml, /id="vm-detail-panel-maintenance-diagnostics"[\s\S]*id="pref-diagnostics"[\s\S]*?id="btn-export-diagnostics"[\s\S]*?id="btn-open-logs"/);
});

test('ordinary view, panel and contents are never animated as a group', () => {
  assert.doesNotMatch(css, /animation:\s*vmReorg(?:View|Panel|Group)In/);
  assert.match(css, /\.vm-subview\.active\s*\{[^}]*display:\s*flex/);
  assert.match(css, /prefers-reduced-motion:\s*reduce/);
});

test('subviews expose accessible tab semantics', () => {
  assert.match(indexHtml, /aria-controls="vm-panel-settings-general"/);
  assert.match(indexHtml, /role="tabpanel"/);
  assert.match(indexHtml, /aria-labelledby="vm-tab-settings-general"/);
});

test('native UI keeps literal DOM ids unique and routes without legacy view collisions', () => {
  const literalIds = [...indexHtml.matchAll(/\bid="([^"$]+)"/g)].map(match => match[1]);
  const duplicates = literalIds.filter((id, index) => literalIds.indexOf(id) !== index);
  assert.deepEqual([...new Set(duplicates)], []);
});

function loadRouterHarness(setup) {
  const document = createDocumentHarness();
  const location = { hash: '' };
  const window = {
    document,
    VoltUiReorg: {},
    addEventListener() {},
    history: { replaceState(_state, _title, hash) { location.hash = hash; } },
    location,
    CustomEvent: class { constructor(type, options = {}) { this.type = type; this.detail = options.detail; } },
    MouseEvent: class { constructor(type, options = {}) { this.type = type; Object.assign(this, options); } },
    Event: class { constructor(type, options = {}) { this.type = type; Object.assign(this, options); } },
    MutationObserver: class { observe() {} },
    getComputedStyle: () => ({ display: 'block' }),
  };
  const emitted = [];
  const originalDispatch = document.dispatchEvent.bind(document);
  document.dispatchEvent = evt => {
    emitted.push({ type: evt.type, detail: evt.detail });
    return originalDispatch(evt);
  };
  const lifecycle = createLifecycle(window);
  window.VoltViewLifecycle = lifecycle;
  setup?.(document);
  const { api, boot } = createRouter({
    win: window,
    doc: document,
    api: window.VoltUiReorg,
    Host: null,
    timers: { setTimeout: handler => { handler(); return 1; }, requestAnimationFrame: () => 1 },
    getComputedStyleFn: () => ({ display: 'block' }),
  });
  boot();
  return { api, lifecycle, document, emitted, location };
}

test('legacy system link opens scheduled automations from overview and rules', () => {
  let nav;
  let automations;
  const h = loadRouterHarness((document) => {
    nav = document.registerId(new FakeNode({ id: 'nav-list' }));
    const overview = new FakeNode({ dataset: { vmView: 'overview' }, classes: ['vm-reorg-view'] });
    automations = new FakeNode({ dataset: { vmView: 'automations' }, classes: ['vm-reorg-view', 'hidden'] });
    document.registerSelector('.vm-reorg-view[data-vm-view="overview"]', overview);
    document.registerSelector('.vm-reorg-view[data-vm-view="automations"]', automations);
    document.registerSelector('.vm-reorg-view', [overview, automations]);
  });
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

test('dashboardOpenScheduler event opens automations/scheduled', () => {
  let automations;
  const h = loadRouterHarness((document) => {
    const overview = new FakeNode({ dataset: { vmView: 'overview' }, classes: ['vm-reorg-view'] });
    automations = new FakeNode({ dataset: { vmView: 'automations' }, classes: ['vm-reorg-view', 'hidden'] });
    document.registerSelector('.vm-reorg-view[data-vm-view="overview"]', overview);
    document.registerSelector('.vm-reorg-view[data-vm-view="automations"]', automations);
    document.registerSelector('.vm-reorg-view', [overview, automations]);
  });

  h.api.activateView('overview', true);
  h.document.dispatchEvent({ type: 'dashboardOpenScheduler' });

  assert.equal(h.api.state.view, 'automations');
  assert.equal(h.api.state.subviews.automations, 'scheduled');
  assert.equal(automations.classList.contains('hidden'), false);
});

test('legacy subview aliases resolve and open their disclosures', () => {
  const h = loadRouterHarness();
  const history = h.document.registerId(new FakeNode({ id: 'vm-power-history-disclosure' }));
  const changelog = h.document.registerId(new FakeNode({ id: 'vm-changelog-disclosure' }));
  for (const [view, oldTab, targetView, targetTab] of [
    ['monitoring', 'temperatures', 'monitoring', 'hardware'],
    ['monitoring', 'storage', 'monitoring', 'hardware'],
    ['system-tools', 'storage', 'monitoring', 'hardware'],
    ['system-tools', 'startup', 'monitoring', 'hardware'],
    ['system-tools', 'memory', 'monitoring', 'hardware'],
    ['system-tools', 'unknown', 'monitoring', 'hardware'],
    ['power-plans', 'history', 'power-plans', 'active'],
    ['power', 'idle', 'automations', 'gaming'],
    ['automations', 'protections', 'automations', 'gaming'],
    ['system-tools', 'scheduled', 'automations', 'scheduled'],
    ['widgets', 'launcher', 'widgets', 'widget'],
    ['settings', 'info', 'settings', 'updates'],
    ['settings', 'changelog', 'settings', 'updates'],
  ]) {
    h.api.activateSubview(view, oldTab);
    assert.equal(h.api.state.subviews[targetView], targetTab, `${view}/${oldTab}`);
  }
  assert.equal(history.open, true);
  assert.equal(changelog.open, true);
  assert.deepEqual(canonicalParts('automations/gaming/idle', ROUTES, DETAIL_ROUTES), ['automations', 'gaming']);
  const before = JSON.stringify(h.api.state.subviews);
  h.api.activateSubview('monitoring', 'not-a-tab');
  assert.equal(JSON.stringify(h.api.state.subviews), before);
});

test('activating a main view updates visible state, navigation state, hash and emitted events', () => {
  const h = loadRouterHarness();
  const overview = new FakeNode({ dataset: { vmView: 'overview' }, classes: ['vm-reorg-view'] });
  const settings = new FakeNode({ dataset: { vmView: 'settings' }, classes: ['vm-reorg-view', 'hidden'] });
  const overviewLink = new FakeNode({ dataset: { view: 'overview' } });
  const settingsLink = new FakeNode({ dataset: { view: 'settings' } });
  const main = h.document.registerId(new FakeNode({ id: 'main-content' }));

  h.document.registerSelector('.vm-reorg-view[data-vm-view="settings"]', settings);
  h.document.registerSelector('.vm-reorg-view', [overview, settings]);
  h.document.registerSelector('#nav-list .nav-item[data-view]', [overviewLink, settingsLink]);

  h.api.activateView('settings', true);

  assert.equal(h.api.state.view, 'settings');
  assert.equal(settings.classList.contains('flex'), true);
  assert.equal(settings.classList.contains('hidden'), false);
  assert.equal(settings.getAttribute('aria-hidden'), 'false');
  assert.equal(overview.classList.contains('hidden'), true);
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
test('widgets are split into Widget and Appearance subviews', () => {
  assert.match(indexHtml, /data-vm-dense="widgets"/);
  for (const id of ['widget', 'appearance']) {
    assert.match(indexHtml, new RegExp(`id="vm-tab-widgets-${id}"`));
  }
  assert.doesNotMatch(indexHtml, /id="vm-tab-widgets-launcher"/);
  assert.match(indexHtml, /id="vm-panel-widgets-widget"[\s\S]*id="vm-widgets-content"/);
  assert.match(indexHtml, /id="vm-panel-widgets-appearance"[\s\S]*id="vm-widgets-appearance"/);
  assert.doesNotMatch(indexHtml, /id="vm-panel-widgets-launcher"/);
  const h = loadRouterHarness();
  assert.equal(h.api.state.subviews.widgets, 'widget');
  const empty = h.document.registerId(new FakeNode({ id: 'vm-widget-filter-empty', classes: ['hidden'] }));
  const activeSection = new FakeNode({ dataset: { widgetState: 'active' } });
  h.document.registerSelector('#widgets-groups > section', [activeSection]);
  const actions = createRouterActions({
    win: {}, doc: h.document, $: id => h.document.getElementById(id),
    Host: null, state: h.api.state, reveal: {}, hidden: () => false, click() {},
    dispatchEvent() {}, syncLaptopOnly() {}, setBatteryOnlyVisible() {},
    activateView() {}, activateSubview() {}, activateDetail() {},
  });
  actions.filterWidgets('paused');
  assert.equal(empty.classList.contains('hidden'), false);
  assert.equal(empty.getAttribute('aria-hidden'), 'false');
  actions.filterWidgets('all');
  assert.equal(empty.classList.contains('hidden'), true);
  assert.equal(empty.getAttribute('aria-hidden'), 'true');
});

test('overview keeps every live reading and action, with real metrics inside the suggestions mount', () => {
  const startView = indexHtml.indexOf('id="view-overview"');
  const html = indexHtml.slice(startView, indexHtml.indexOf('id="view-monitoring"', startView));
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
  assert.match(indexHtml, /id="vm-power-advanced"[\s\S]*vm-advanced-cleanup[\s\S]*id="vm-power-advanced-actions"/);
  assert.match(indexHtml, /id="vm-automation-master"/);
  assert.match(indexHtml, /id="vm-rules-sampling"[\s\S]*id="vm-automation-sampling"/);
  assert.match(indexHtml, /id="vm-monitoring-hardware"/);
  assert.doesNotMatch(indexHtml, /id="vm-sensors-empty"/);
  assert.match(indexHtml, /id="vm-system-scheduled"/);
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
  assert.match(indexHtml, /id="vm-panel-settings-updates"[\s\S]*vm-changelog-disclosure/);
  assert.match(indexHtml, /id="vm-panel-settings-updates"[\s\S]*vm-settings-info/);
  assert.match(indexHtml, /vm-info-card/);
  assert.match(css, /\.vm-disclosure/);
});

test('new empty and compact states are localized in every supported locale', () => {
  const namespace = namespaces.uiReorganization;
  const keys = [
    'tab_widgets_catalog', 'tab_widgets_appearance',
    'widget_filter_empty', 'widget_filter_show_all',
    'advanced_cleanup_title', 'advanced_cleanup_hint', 'power_source_behavior_title',
    'rules_sampling_details',
    'tab_scheduled', 'settings_window_group', 'settings_controls_group',
    'changelog_compact_hint',
  ];
  for (const locale of ['it', 'en', 'es', 'zh']) {
    for (const key of keys) {
      assert.ok(namespace[locale][key], `missing uiReorganization.${locale}.${key}`);
    }
  }
});

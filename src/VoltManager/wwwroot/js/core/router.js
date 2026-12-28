/**
 * Native router and interaction controller for the 7-section VoltManager shell.
 */
import { createRevealCoordinator } from './reveal.js';
import {
    DETAIL_ROUTES, ROUTES, ALIASES, LEGACY_VIEWS, SCROLLABLE_TAB_GROUPS, resolveRoute,
} from './router-routes.js';
import { ensureSection } from './router-lazy.js';
import { createRouterFeedback } from './router-feedback.js';
import { createRouterActions } from './router-actions.js';
import { wireRouterInteractions } from './router-events.js';

export { DETAIL_ROUTES, ROUTES, ALIASES, LEGACY_VIEWS, resolveRoute };

export function createRouter({
    win = typeof window !== 'undefined' ? window : globalThis,
    doc = typeof document !== 'undefined' ? document : null,
    Host = win?.Host,
    timers = {
        setTimeout: (...args) => (win.setTimeout || setTimeout)(...args),
        requestAnimationFrame: (cb) => win.requestAnimationFrame?.(cb),
    },
    getComputedStyleFn = (node) => (win.getComputedStyle || getComputedStyle)(node),
} = {}) {
    const api = win.VoltUiReorg = win.VoltUiReorg || {};
    const $ = (id) => doc.getElementById(id);

    const state = api.state = {
        view: 'overview',
        subviews: {
            monitoring: 'hardware',
            'power-plans': 'active',
            automations: 'rules',
            'system-tools': 'storage',
            settings: 'general',
            widgets: 'widget',
        },
        details: Object.fromEntries(Object.entries(DETAIL_ROUTES).map(([group, values]) => [group, values[1]])),
        widgetFilter: 'all',
        hasBattery: null,
    };
    state.settingsDetails = state.details;

    let renderedView = null;

    api.lang = () => (win.I18n && win.I18n.getLang ? win.I18n.getLang() : 'it');
    api.t = (key, params) => {
        const lang = api.lang();
        let value = win.I18n && win.I18n.feature ? win.I18n.feature('uiReorganization', key, lang) : key;
        Object.entries(params || {}).forEach(([name, replacement]) => {
            value = value.replaceAll('{' + name + '}', String(replacement));
        });
        return value;
    };
    api.el = $;
    api.applyTranslations = () => {
        doc.querySelectorAll('[data-vm-i18n]').forEach((node) => {
            node.textContent = api.t(node.dataset.vmI18n);
        });
    };

    if (!api.positionIndicator) {
        api.positionIndicator = (link) => {
            const indicator = $('nav-indicator');
            if (!indicator || !link) return;
            const parent = indicator.offsetParent || indicator.parentElement;
            if (!parent) return;
            const parentRect = parent.getBoundingClientRect();
            const linkRect = link.getBoundingClientRect();
            indicator.style.top = (linkRect.top - parentRect.top) + 'px';
            indicator.style.height = linkRect.height + 'px';
        };
    }

    function hidden(node) {
        return !node || node.classList.contains('hidden') ||
            node.getAttribute('aria-hidden') === 'true' ||
            getComputedStyleFn(node).display === 'none';
    }

    function click(node) {
        if (!node) return;
        const MouseEventCtor = win.MouseEvent || MouseEvent;
        node.dispatchEvent(new MouseEventCtor('click', { bubbles: true, cancelable: true, view: win }));
    }

    function dispatchEvent(name, detail) {
        const CustomEventCtor = win.CustomEvent || CustomEvent;
        doc.dispatchEvent(new CustomEventCtor(name, detail === undefined ? undefined : { detail }));
    }

    function dispatchView(name) {
        dispatchEvent('viewchange', { view: name, reorganized: true });
    }

    function setBatteryOnlyVisible(node, visible) {
        if (!node) return;
        node.classList.toggle('hidden', !visible);
        node.style.display = visible ? '' : 'none';
        node.setAttribute('aria-hidden', visible ? 'false' : 'true');
        if (node.matches?.('button, a, input, select, textarea, [role="tab"], [tabindex]')) {
            const selected = node.getAttribute('role') !== 'tab' || node.getAttribute('aria-selected') === 'true';
            const index = visible && selected ? 0 : -1;
            if (node.tabIndex !== index) node.tabIndex = index;
        }
    }

    function syncLaptopOnly() {
        doc.documentElement.dataset.vmHasBattery = state.hasBattery === null ? 'unknown' : String(state.hasBattery);
        doc.querySelectorAll('[data-vm-laptop-only]').forEach((node) =>
            setBatteryOnlyVisible(node, state.hasBattery === true));
        doc.querySelectorAll('[data-vm-brightness-only]').forEach((node) =>
            setBatteryOnlyVisible(node, doc.documentElement.dataset.vmBrightness === 'supported' &&
                (node.getAttribute('data-vm-laptop-only') == null || state.hasBattery === true)));
    }
    api.syncLaptopOnly = syncLaptopOnly;
    api.setBrightnessSupport = (supported) => {
        doc.documentElement.dataset.vmBrightness = supported === true ? 'supported'
            : supported === false ? 'unsupported' : 'unknown';
        syncLaptopOnly();
    };

    function applySubviewDom(group, name) {
        state.subviews[group] = name;
        doc.querySelectorAll(`[data-vm-subnav-group="${group}"]`).forEach((button) => {
            const active = button.dataset.vmSubnavTarget === name;
            button.classList.toggle('active', active);
            button.setAttribute('aria-selected', active ? 'true' : 'false');
            button.tabIndex = active ? 0 : -1;
        });
        doc.querySelectorAll(`[data-vm-panel-group="${group}"]`).forEach((panel) => {
            const active = panel.dataset.vmPanel === name;
            panel.classList.toggle('hidden', !active);
            panel.classList.toggle('active', active);
        });
    }

    function applyDetailDom(group, key) {
        const keys = DETAIL_ROUTES[group];
        if (!Array.isArray(keys) || !keys.includes(key, 1) ||
            (group === 'source' && key === 'battery' && state.hasBattery !== true)) return false;
        const tab = $('vm-detail-tab-' + group + '-' + key);
        const list = tab?.closest('[data-vm-detail-list]');
        if (!list || list.dataset.vmDetailList !== group) return false;
        state.details[group] = key;
        for (const item of list.querySelectorAll('[data-vm-detail-tab]')) {
            const active = item === tab;
            item.setAttribute('aria-selected', String(active));
            item.tabIndex = active ? 0 : -1;
            const panel = $(item.getAttribute('aria-controls'));
            if (panel) panel.hidden = !active;
        }
        if (group === 'advanced') $('vm-advanced-editor').hidden = key === 'cleanup';
        if (group === 'updates' && key === 'history') {
            const disclosure = $('vm-changelog-disclosure');
            if (disclosure) disclosure.open = true;
        }
        return true;
    }

    const reveal = createRevealCoordinator({
        win, doc, state, detailRoutes: DETAIL_ROUTES, routes: ROUTES,
        applyDetailDom, applySubviewDom, activateView: (...args) => api.activateView(...args),
    });
    api.checkReveal = reveal.checkReveal;

    const feedback = createRouterFeedback({
        win, doc, $, state, detailRoutes: DETAIL_ROUTES,
        scrollableTabGroups: SCROLLABLE_TAB_GROUPS, getComputedStyleFn, dispatchView,
    });
    const actions = createRouterActions({
        win, doc, $, Host, state, reveal, hidden, click, dispatchEvent,
        syncLaptopOnly, setBatteryOnlyVisible,
        activateView: (...args) => api.activateView(...args),
        activateSubview: (...args) => api.activateSubview(...args),
        activateDetail: (...args) => api.activateDetail(...args),
    });

    function syncLifecycle() {
        win.VoltViewLifecycle?.transition({
            view: state.view,
            subviews: state.subviews,
            detail: reveal.selectedDetail(state.view, state.subviews[state.view]),
        });
    }

    function applyRouteIntent(route) {
        if (route[3]) applyDetailDom(route[1], route[3]);
        if (route[2] && $(route[2])) $(route[2]).open = true;
    }

    api.feedbackSidebarToggle = (button, collapsed, event) => {
        feedback.cancelFeedback();
        feedback.revealSelectedTab(state.view);
        feedback.updateDetailOrientation(state.subviews[state.view]);
        if (!feedback.wantsFeedback(event)) return;
        for (const glyph of button.querySelectorAll('.side-nav__toggle-glyph')) {
            const visible = glyph.classList.contains('side-nav__toggle-glyph--expand') === collapsed;
            feedback.playFeedback(glyph, [{ opacity: visible ? 0 : 1 }, { opacity: visible ? 1 : 0 }], 115);
        }
    };

    api.activateSettingsDetail = api.activateDetail = (group, key, explicit = true) => {
        if (!applyDetailDom(group, key)) return;
        if (state.subviews[state.view] !== group || DETAIL_ROUTES[group][0] !== state.view) return;
        reveal.clearWaitingForBattery();
        if (group === 'updates') feedback.syncHistoryVisibility();
        syncLifecycle();
        reveal.queueCheckpoint(false, explicit);
    };

    api.activateView = (name, updateHash, event, explicit = true) => {
        const route = resolveRoute(name);
        if (!route) return;
        reveal.clearWaitingForBattery();
        name = route[0];
        applyRouteIntent(route);
        if (route[1]) api.activateSubview(name, route[1], explicit);
        const target = doc.querySelector(`.vm-reorg-view[data-vm-view="${name}"]`);
        if (!target) return;
        feedback.cancelFeedback();
        if (renderedView === name && !target.classList.contains('hidden')) {
            if (updateHash) {
                try { win.history?.replaceState?.(null, '', '#' + name); }
                catch (_) { if (win.location) win.location.hash = name; }
            }
            reveal.queueCheckpoint(false, explicit);
            return;
        }
        const userTransition = renderedView !== null && feedback.wantsFeedback(event);
        state.view = name;
        renderedView = name;

        let activeLink = null;
        doc.querySelectorAll('#nav-list .nav-item[data-view]').forEach((link) => {
            const active = link.dataset.view === name;
            link.classList.toggle('text-secondary-container', active);
            link.classList.toggle('font-bold', active);
            link.classList.toggle('bg-surface-container-high/50', active);
            link.classList.toggle('text-on-surface-variant', !active);
            link.classList.toggle('font-medium', !active);
            link.classList.toggle('opacity-80', !active);
            link.querySelector('.material-symbols-outlined')?.classList.toggle('icon-fill', active);
            if (active) activeLink = link;
        });

        const indicator = userTransition && activeLink ? $('nav-indicator') : null;
        const previousTop = parseFloat(indicator?.style.top);
        if (activeLink) api.positionIndicator?.(activeLink);

        doc.querySelectorAll('.vm-reorg-view').forEach((viewEl) => {
            const active = viewEl === target;
            viewEl.classList.toggle('hidden', !active);
            viewEl.classList.toggle('flex', active);
            viewEl.setAttribute('aria-hidden', active ? 'false' : 'true');
        });

        const main = $('main-content');
        if (main && main.scrollTop !== 0) main.scrollTop = 0;
        if (updateHash) {
            try { win.history?.replaceState?.(null, '', '#' + name); }
            catch (_) { if (win.location) win.location.hash = name; }
        }
        feedback.revealSelectedTab(name);
        if (userTransition) feedback.animateRoute(target, indicator, previousTop);
        dispatchView(name);
        if (LEGACY_VIEWS[name]) timers.setTimeout(() => dispatchView(LEGACY_VIEWS[name]), 0);
        feedback.updateDetailOrientation(state.subviews[name]);
        feedback.syncHistoryVisibility();
        syncLifecycle();
        dispatchEvent('voltuiviewchanged', { view: name });
        reveal.queueCheckpoint(false, explicit);

        void ensureSection(name).then((loaded) => {
            if (loaded && state.view === name) syncLifecycle();
        }).catch(() => {});

        const needPower = name === 'power-plans' || name === 'system-tools' || name === 'automations';
        if (needPower && !win.__voltPowerScriptsLoaded && typeof win.__voltEnsurePowerScripts === 'function') {
            win.__voltEnsurePowerScripts().then(() => { if (state.view === name) syncLifecycle(); }).catch(() => {});
        }
    };

    api.activateSubview = (group, name, explicit = true) => {
        const route = resolveRoute(group, name);
        if (!route || !route[1]) return;
        if (group === state.view) reveal.clearWaitingForBattery();
        feedback.cancelFeedback();
        const previousGroup = group;
        [group, name] = route;
        applyRouteIntent(route);
        applySubviewDom(group, name);
        if ((group !== previousGroup || route[3]) && state.view !== group) api.activateView(group, true, undefined, explicit);
        feedback.revealSelectedTab(group);
        if (group === state.view) {
            feedback.updateDetailOrientation(name);
            if (group === 'settings') feedback.syncHistoryVisibility();
        }
        if (group === 'system-tools' && name === 'startup') dispatchView('system');
        syncLifecycle();
        dispatchEvent('voltuisubviewchanged', { group, view: name });
        reveal.queueCheckpoint(false, group === state.view && explicit);
    };

    api.navigateTo = (view, tab, detail) => {
        const route = resolveRoute(view, tab);
        if (!route) return false;
        const [owner, section] = route;
        if (detail && (DETAIL_ROUTES[section]?.[0] !== owner || !applyDetailDom(section, detail))) return false;
        if (section) api.activateSubview(owner, section);
        api.activateView(owner, true);
        return true;
    };

    function applyLanguage() {
        api.applyTranslations();
        if (state.view === 'settings') feedback.revealSelectedTab('settings');
        dispatchEvent('voltuistranslated');
    }

    function initialView() {
        const loc = win.location || (typeof location !== 'undefined' ? location : null);
        const hash = (loc?.hash || '').replace(/^#/, '');
        return resolveRoute(hash) ? hash : 'overview';
    }

    function boot() {
        if (api.ready) return;
        api.ready = true;
        actions.filterWidgets('all');
        wireRouterInteractions({
            win, doc, $, api, state, reveal, feedback, actions,
            scrollableTabGroups: SCROLLABLE_TAB_GROUPS, hidden,
        });
        applyLanguage();
        actions.installBatteryCapabilityDetection();

        doc.addEventListener('visibilitychange', () => { if (doc.hidden) feedback.cancelFeedback(); });
        doc.addEventListener('resourceprofilechange', (event) => {
            if (event.detail?.uiVisible === false) feedback.cancelFeedback();
        });
        doc.addEventListener('langchanged', applyLanguage);

        let resizeRaf = 0;
        win.addEventListener?.('resize', () => {
            feedback.cancelFeedback();
            if (resizeRaf) return;
            const reposition = () => {
                resizeRaf = 0;
                api.positionIndicator?.(doc.querySelector(`#nav-list .nav-item[data-view="${state.view}"]`));
                feedback.revealSelectedTab(state.view);
                feedback.updateDetailOrientation(state.subviews[state.view]);
            };
            if (typeof timers.requestAnimationFrame === 'function') resizeRaf = timers.requestAnimationFrame(reposition);
            else reposition();
        }, { passive: true });

        Object.entries(state.subviews).forEach(([group, name]) => applySubviewDom(group, name));
        reveal.mountInitialRoute(initialView());
        doc.addEventListener('dashboardPrepareReveal', reveal.prepareReveal);
        doc.addEventListener('settingsloaded', reveal.checkReveal);
        doc.addEventListener('voltbatteryavailabilitychanged', reveal.checkReveal);
        doc.addEventListener('dashboardOpenScheduler', reveal.openScheduler);
        win.addEventListener?.('hashchange', () => {
            const loc = win.location || (typeof location !== 'undefined' ? location : null);
            const hash = (loc?.hash || '').slice(1);
            if (['changelog', 'settings/changelog', 'settings/info'].includes(hash)) api.activateView(hash, false);
        });

        win.__voltUiReorganizationLoaded = true;
        dispatchEvent('voltuiready');
        reveal.markShellMounted(renderedView !== null);
        reveal.queueCheckpoint();
    }

    return { api, boot };
}

export function bootRouter(options = {}) {
    const { doc = document } = options;
    const { api, boot } = createRouter(options);
    if (doc.readyState !== 'loading') boot();
    else if (typeof doc.addEventListener === 'function') doc.addEventListener('DOMContentLoaded', boot, { once: true });
    else (options.win || window).addEventListener?.('load', boot, { once: true });
    return api;
}

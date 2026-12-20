/**
 * Router, view relocation and interaction wiring for the VoltManager UI.
 */
(function () {
    'use strict';

    const api = window.VoltUiReorg = window.VoltUiReorg || {};
    const $ = id => document.getElementById(id);
    // Owner, default, then the only other accepted destinations. Do not copy
    // arbitrary route fragments or a remembered detail from another parent.
    const detailRoutes = {
        advanced: ['power-plans', 'cpu', 'devices', 'cleanup'],
        source: ['power-plans', 'screen', 'battery'],
        gaming: ['automations', 'detection', 'rules', 'idle'],
        general: ['settings', 'window', 'interface', 'shortcuts'],
        maintenance: ['settings', 'backup', 'auto', 'diagnostics'],
        updates: ['settings', 'current', 'history', 'info']
    };
    const state = api.state = {
        view: 'overview',
        subviews: {
            monitoring: 'hardware',
            'power-plans': 'active',
            automations: 'rules',
            'system-tools': 'storage',
            settings: 'general',
            widgets: 'widget'
        },
        details: Object.fromEntries(Object.entries(detailRoutes).map(([group, values]) => [group, values[1]])),
        widgetFilter: 'all',
        hasBattery: null
    };
    state.settingsDetails = state.details; // compatibility with the first two Settings indexes
    let keepAwakeInFlight = false;
    const legacy = {
        overview: 'home',
        monitoring: 'home',
        'power-plans': 'power',
        automations: 'power',
        'system-tools': 'system',
        widgets: 'widgets',
        settings: 'settings'
    };

    const routes = {
        overview: [], monitoring: ['hardware', 'processes', 'battery'],
        'power-plans': ['active', 'source', 'keep-awake', 'advanced'],
        automations: ['rules', 'profiles', 'gaming', 'scheduled'],
        'system-tools': ['storage', 'startup', 'memory'],
        widgets: ['widget', 'appearance', 'launcher'],
        settings: ['general', 'appearance', 'maintenance', 'updates']
    };
    const aliases = {
        home: ['power-plans', 'active'], power: ['automations', 'rules'],
        system: ['automations', 'scheduled'], changelog: ['settings', 'updates', 'vm-changelog-disclosure', 'history'],
        'monitoring/storage': ['system-tools', 'storage'],
        'power-plans/history': ['power-plans', 'active', 'vm-power-history-disclosure'],
        'power/history': ['power-plans', 'active', 'vm-power-history-disclosure'],
        'power/idle': ['automations', 'gaming', null, 'idle'],
        'automations/protections': ['automations', 'gaming', null, 'idle'],
        'system-tools/scheduled': ['automations', 'scheduled'],
        'settings/info': ['settings', 'updates', null, 'info'],
        'settings/changelog': ['settings', 'updates', 'vm-changelog-disclosure', 'history']
    };

    // Only the active canonical destination crosses the host boundary. Compound search/tour
    // transitions change view, tab and detail in one stack: send the final one, never their intermediates.
    let shellMounted = false, didReportMount = false, checkpointQueued = false, lastCheckpoint = null;
    let waitingForBattery = null, chosenRoute = null;
    function selectedDetail(view, tab) {
        return detailRoutes[tab]?.[0] === view ? state.details[tab] : null;
    }
    function encodedDetail(tab, key) {
        // Old Settings routes always include the detail; the four new indexes
        // retain their pre-index two-part route as the canonical default.
        return key && (tab === 'updates' || tab === 'maintenance' || key !== detailRoutes[tab][1]) ? key : null;
    }

    function activeCheckpoint() {
        const view = state.view, tab = state.subviews[view];
        return [view, tab, encodedDetail(tab, selectedDetail(view, tab))].filter(Boolean).join('/');
    }

    function queueCheckpoint(force = false, explicit = false) {
        // A real router selection can precede the native challenge on a visible child.
        // Boot and capability reconciliation are checkpoints, never user choices.
        if (explicit && shellMounted) chosenRoute = activeCheckpoint();
        if (force) lastCheckpoint = null;
        if (!shellMounted || checkpointQueued || !window.chrome?.webview?.postMessage) return;
        checkpointQueued = true;
        queueMicrotask(() => {
            checkpointQueued = false;
            const id = activeCheckpoint();
            checkReveal();
            if (id === lastCheckpoint) return;
            try {
                window.chrome.webview.postMessage('volt:dashboard-route:' + (didReportMount ? '' : 'mounted:') + id);
                didReportMount = true;
                lastCheckpoint = id;
            } catch (_) { /* A retired document has no host. Never retry in the background. */ }
        });
    }

    function resolveRoute(view, subview) {
        const key = subview ? view + '/' + subview : view;
        const alias = Object.prototype.hasOwnProperty.call(aliases, key) ? aliases[key] : null;
        const result = alias || [view, subview];
        if (!Object.prototype.hasOwnProperty.call(routes, result[0]) || (result[1] && !routes[result[0]].includes(result[1]))) return null;
        return result;
    }

    function hidden(node) {
        return !node || node.classList.contains('hidden') ||
            node.getAttribute('aria-hidden') === 'true' ||
            getComputedStyle(node).display === 'none';
    }

    function move(node, target, preserveVisibility, before) {
        if (!node || !target) return false;
        const wasHidden = node.classList.contains('hidden');
        const aria = node.getAttribute('aria-hidden');
        if (before) target.insertBefore(node, before);
        else target.appendChild(node);
        node.classList.add('vm-legacy-embedded');
        if (!preserveVisibility) {
            node.classList.remove('hidden');
            node.removeAttribute('aria-hidden');
        } else {
            node.classList.toggle('hidden', wasHidden);
            if (aria == null) node.removeAttribute('aria-hidden');
            else node.setAttribute('aria-hidden', aria);
        }
        return true;
    }

    function click(node) {
        if (!node) return;
        node.dispatchEvent(new MouseEvent('click', {
            bubbles: true,
            cancelable: true,
            view: window
        }));
    }

    function setBatteryOnlyVisible(node, visible) {
        if (!node) return;
        node.classList.toggle('hidden', !visible);
        node.style.display = visible ? '' : 'none';
        node.setAttribute('aria-hidden', visible ? 'false' : 'true');
        if (node.matches('button, a, input, select, textarea, [role="tab"], [tabindex]')) {
            const selected = node.getAttribute('role') !== 'tab' || node.getAttribute('aria-selected') === 'true';
            const index = visible && selected ? 0 : -1;
            if (node.tabIndex !== index) node.tabIndex = index;
        }
    }

    function syncLaptopOnly() {
        document.documentElement.dataset.vmHasBattery = state.hasBattery === null ? 'unknown' : String(state.hasBattery);
        document.querySelectorAll('[data-vm-laptop-only]').forEach(node =>
            setBatteryOnlyVisible(node, state.hasBattery === true));
        document.querySelectorAll('[data-vm-brightness-only]').forEach(node =>
            setBatteryOnlyVisible(node, document.documentElement.dataset.vmBrightness === 'supported' &&
                (node.getAttribute('data-vm-laptop-only') == null || state.hasBattery === true)));
    }
    api.syncLaptopOnly = syncLaptopOnly;
    api.setBrightnessSupport = supported => {
        document.documentElement.dataset.vmBrightness = supported === true ? 'supported' :
            supported === false ? 'unsupported' : 'unknown';
        syncLaptopOnly();
    };

    function hasReadableBatteryPercent() {
        const value = $('power-flow-percent')?.textContent.trim() || '';
        return value !== '' && value !== '--' && value !== '--%';
    }

    function syncBatteryCapabilityUi() {
        syncLaptopOnly();
        const hasBattery = state.hasBattery === true;
        if (waitingForBattery && state.hasBattery !== null) {
            const owner = waitingForBattery;
            waitingForBattery = null;
            if (hasBattery) {
                if (owner === 'source') api.activateDetail('source', 'battery', false);
                else api.activateSubview('monitoring', 'battery', false);
            }
        }
        if (!hasBattery && state.details.source === 'battery') api.activateDetail('source', 'screen', false);
        const batteryTab = document.querySelector(
            '[data-vm-subnav-group="monitoring"][data-vm-subnav-target="battery"]');
        setBatteryOnlyVisible(batteryTab, hasBattery);
        setBatteryOnlyVisible($('pref-power-source-plan-home'), hasBattery);

        if (!hasBattery && state.subviews.monitoring === 'battery') {
            api.activateSubview('monitoring', 'hardware', false);
        }

        const batteryChip = $('vm-top-battery-chip');
        const showBatteryChip = hasBattery && hasReadableBatteryPercent();
        setBatteryOnlyVisible(batteryChip, showBatteryChip);
    }

    function applySystemInfo(info) {
        if (!info || typeof info.hasBattery !== 'boolean') return;
        state.hasBattery = info.hasBattery;
        syncBatteryCapabilityUi();
        document.dispatchEvent(new CustomEvent('voltbatteryavailabilitychanged', {
            detail: { hasBattery: state.hasBattery }
        }));
    }

    function installBatteryCapabilityDetection() {
        // Battery-only controls default to hidden until the hardware capability
        // is explicitly confirmed. This prevents desktop-only systems from
        // briefly exposing stale battery UI during startup.
        syncBatteryCapabilityUi();
        if (window.VoltSystemInfo) applySystemInfo(window.VoltSystemInfo);

        document.addEventListener('systeminfoloaded', event => {
            applySystemInfo(event.detail);
        });
        document.addEventListener('voltbatteryavailabilitychanged', event => {
            if (typeof event.detail?.hasBattery === 'boolean' && state.hasBattery !== event.detail.hasBattery) {
                state.hasBattery = event.detail.hasBattery;
                syncBatteryCapabilityUi();
            }
        });

        const percent = $('power-flow-percent');
        if (percent) {
            new MutationObserver(syncBatteryCapabilityUi).observe(percent, {
                childList: true,
                subtree: true,
                characterData: true
            });
        }

        if (state.hasBattery == null && window.Host?.available) {
            Host.call('getSystemInfo').then(info => {
                if (!window.VoltSystemInfo) window.VoltSystemInfo = info;
                applySystemInfo(info);
            }).catch(error =>
                console.error('getSystemInfo failed while resolving battery capability', error));
        } else {
            syncBatteryCapabilityUi();
        }
    }

    function relocate() {
        move($('dash-taskmanager'), $('vm-monitoring-hardware'));
        move($('processes-section'), $('vm-monitoring-processes'));
        ['battery-health-section', 'power-flow-section', 'battery-history-section']
            .forEach(id => move($(id), $('vm-monitoring-battery'), true));

        const plan = $('plan-control');
        const oldPlanCard = plan && plan.closest('section');
        move(plan, $('vm-power-active'));
        move($('manual-override-chip'), $('vm-power-active'), true);
        move($('active-plan-reason'), $('vm-power-active'), true);
        move($('pref-power-source-plan-home'), $('vm-power-source'), true);
        move($('pref-low-battery-threshold-home'), $('vm-power-source'), true);
        // The button may already be wired in the fallback shell; carry its state with it.
        move($('btn-clean-extra-plans'), $('vm-power-advanced-actions'));

        const ruleItem = document.querySelector('.vm-acc-item[data-pm="rules"]');
        const ruleBody = ruleItem && ruleItem.querySelector('.vm-acc-body-inner');
        const masterToggle = $('master-toggle');
        const masterRow = masterToggle && masterToggle.closest('div.rounded-2xl');
        const sampleInput = $('cpu-sample-interval');
        const samplePanel = sampleInput && sampleInput.closest('.glass-panel');
        const firstRule = $('rule-saver-threshold');
        const firstRuleRow = firstRule && firstRule.closest('.glass-panel');
        const rulesContainer = firstRuleRow && firstRuleRow.parentElement;
        if (masterRow && samplePanel && rulesContainer) {
            move(masterRow, $('vm-automation-master'));
            move(samplePanel, $('vm-automation-sampling'));
            move(rulesContainer, $('vm-automation-rules'));
        } else {
            move(ruleBody || ruleItem, $('vm-automation-rules'));
        }
        move($('pref-gaming-mode-home'), $('vm-automation-gaming'));

        move($('schedule-panel'), $('vm-system-scheduled'));
        const startupButton = $('btn-refresh-startup-apps');
        move(startupButton && startupButton.closest('.glass-panel'), $('vm-system-startup'));

        // Every card of the legacy widgets view must be relocated: the legacy view stays hidden.
        move($('widget-appearance-card'), $('vm-widgets-appearance'));
        move($('widgets-card'), $('vm-widgets-content'));
        move($('launcher-apps-card'), $('vm-widgets-launcher'));

        const updateButton = $('btn-check-updates');
        move(updateButton && updateButton.closest('.glass-panel'), $('vm-settings-updates'));
        ['pref-autostart', 'pref-start-maximized', 'pref-tray']
            .forEach(id => move($(id), $('vm-settings-window') || $('vm-settings-general')));
        ['pref-animation-level', 'pref-show-welcome', 'pref-show-tour']
            .forEach(id => move($(id), $('vm-settings-controls') || $('vm-settings-general')));
        move($('pref-global-hotkeys'), $('vm-settings-shortcuts'));
        ['pref-theme', 'pref-lang', 'pref-font', 'font-specimen-preview']
            .forEach(id => move($(id), $('vm-settings-appearance')));
        move($('pref-backup'), $('vm-detail-panel-maintenance-backup'), false, $('vm-backup-status'));
        move($('vm-auto-update-preferences'), $('vm-detail-panel-maintenance-auto'));
        move($('pref-diagnostics'), $('vm-detail-panel-maintenance-diagnostics'), false, $('vm-diagnostics-status'));
        const info = $('info-version');
        const infoPanel = info && info.closest('.glass-panel');
        move(infoPanel, $('vm-settings-info'));
        infoPanel?.classList.add('vm-info-card');

        move($('btn-refresh-changelog'), $('vm-changelog-actions'));
        move($('changelog-status'), $('vm-settings-changelog'), true);
        move($('changelog-list'), $('vm-settings-changelog'));

        if (oldPlanCard && !oldPlanCard.children.length) oldPlanCard.remove();
        // Drop empty decorative leftovers from legacy shells (headings/glows
        // left behind after relocate). Keep any node that still hosts an id
        // used by power/advanced lazy mounts.
        document.querySelectorAll('.vm-legacy-view').forEach(view => {
            view.querySelectorAll(':scope > :not([id]):not([data-pm])').forEach(child => {
                if (!child.querySelector('[id], [data-pm], .pm-seg, .vm-acc-item')) child.remove();
            });
        });
        cleanup();
        configureWidgets();
    }

    function cleanup() {
        ['dash-taskmanager', 'processes-section',
            'battery-health-section', 'power-flow-section', 'battery-history-section']
            .forEach(id => $(id)?.classList.remove('mt-8'));

        document.querySelectorAll('#vm-automation-rules .vm-acc-body, #vm-automation-rules .vm-acc-body-inner')
            .forEach(node => {
                node.style.maxHeight = 'none';
                node.style.opacity = '1';
                node.style.overflow = 'visible';
            });
        document.querySelectorAll('#vm-automation-rules [data-rule][data-field="thresholdPct"]')
            .forEach(input => input.closest('.glass-panel')?.classList.add('vm-rule-row'));

        document.querySelectorAll('#vm-settings-general .vm-setting-group > .vm-legacy-embedded, #vm-settings-general > .vm-legacy-embedded, #vm-settings-appearance > *, #pref-backup, #pref-diagnostics')
            .forEach(node => {
                node.classList.remove('mt-md');
                node.classList.add('vm-settings-row');
            });
    }

    function dispatchView(name) {
        document.dispatchEvent(new CustomEvent('viewchange', {
            detail: { view: name, reorganized: true }
        }));
    }

    function syncLifecycle() {
        window.VoltViewLifecycle?.transition({
            view: state.view,
            subviews: state.subviews,
            detail: selectedDetail(state.view, state.subviews[state.view])
        });
    }

    // Final layout, routing and controls never wait for feedback. Track only
    // our short native animations, so hiding the window cannot replay them.
    const runningFeedback = new Set();
    const reducedMotion = window.matchMedia?.('(prefers-reduced-motion: reduce)');

    function cancelFeedback() {
        for (const animation of runningFeedback) animation.cancel();
        runningFeedback.clear();
    }

    function wantsFeedback(event) {
        return event?.isTrusted === true && !document.hidden &&
            window.VoltResourceProfile?.uiVisible !== false && !reducedMotion?.matches;
    }

    function playFeedback(node, frames, duration, pseudoElement) {
        if (!node?.animate) return;
        let animation;
        try {
            animation = node.animate(frames, {
                duration, easing: 'cubic-bezier(.25,.9,.3,1)', pseudoElement
            });
        } catch {
            // Some embedded engines expose animate() but reject an effect.
            return;
        }
        runningFeedback.add(animation);
        animation.onfinish = animation.oncancel = () => runningFeedback.delete(animation);
    }

    function animateRoute(target, indicator, previousTop) {
        const distance = previousTop - parseFloat(indicator?.style.top);
        if (Number.isFinite(distance) && distance !== 0) {
            // Long jumps identify the destination rather than sweeping unrelated rows.
            const long = Math.abs(distance) > 104;
            const y = long ? 12 * Math.sign(distance) : distance;
            playFeedback(indicator, [
                { transform: 'translateY(' + y + 'px)' }, { transform: 'translateY(0)' }
            ], long ? 145 : 165);
        }
        if (state.view === 'widgets' || (state.view === 'settings' && state.subviews.settings === 'updates')) return;
        playFeedback(target.querySelector('.vm-view-heading > .vm-ui-group'), [
            { transform: 'translateY(5px)', opacity: .92 }, { transform: 'translateY(0)', opacity: 1 }
        ], 150);
    }

    api.feedbackSidebarToggle = (button, collapsed, event) => {
        cancelFeedback();
        // The sidebar width has already changed, even when motion is disabled.
        revealSelectedTab(state.view);
        updateDetailOrientation(state.subviews[state.view]);
        if (!wantsFeedback(event)) return;
        for (const glyph of button.querySelectorAll('.side-nav__toggle-glyph')) {
            const visible = glyph.classList.contains('side-nav__toggle-glyph--expand') === collapsed;
            playFeedback(glyph, [{ opacity: visible ? 0 : 1 }, { opacity: visible ? 1 : 0 }], 115);
        }
    };

    let renderedView = null;

    const scrollableTabGroups = ['automations', 'power-plans', 'settings'];

    function revealSelectedTab(group) {
        if (!scrollableTabGroups.includes(group) || state.view !== group) return;
        const tab = $('vm-tab-' + group + '-' + state.subviews[group]);
        const rail = tab?.parentElement;
        const width = rail?.clientWidth;
        if (!width || rail.scrollWidth <= width) return;
        // A partly visible tab can receive a click or focus without the browser
        // revealing its label. Scroll only this strip, never the main document.
        const left = rail.getBoundingClientRect().left + rail.clientLeft + 3;
        const right = left + width - 6; // leave room for the keyboard focus ring
        const rect = tab.getBoundingClientRect();
        const dx = rect.left < left || rect.width > right - left
            ? rect.left - left : Math.max(0, rect.right - right);
        if (Math.abs(dx) >= .5) rail.scrollBy({ left: dx, behavior: 'instant' });
    }

    function applySubviewDom(group, name) {
        state.subviews[group] = name;
        document.querySelectorAll(`[data-vm-subnav-group="${group}"]`).forEach(button => {
            const active = button.dataset.vmSubnavTarget === name;
            button.classList.toggle('active', active);
            button.setAttribute('aria-selected', active ? 'true' : 'false');
            button.tabIndex = active ? 0 : -1;
        });
        document.querySelectorAll(`[data-vm-panel-group="${group}"]`).forEach(panel => {
            const active = panel.dataset.vmPanel === name;
            panel.classList.toggle('hidden', !active);
            panel.classList.toggle('active', active);
        });
    }

    // Selection only changes visibility; the owning modules keep their native
    // listeners, controls, pending writes and already loaded data.
    function applyDetailDom(group, key) {
        const keys = detailRoutes[group];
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

    api.activateSettingsDetail = api.activateDetail = function (group, key, explicit = true) {
        if (!applyDetailDom(group, key)) return;
        if (state.subviews[state.view] !== group || detailRoutes[group][0] !== state.view) return;
        waitingForBattery = null;
        if (group === 'updates') syncHistoryVisibility();
        syncLifecycle();
        queueCheckpoint(false, explicit);
    };

    let historyVisible = false;
    function syncHistoryVisibility() {
        const visible = state.view === 'settings' && state.subviews.settings === 'updates' &&
            state.details.updates === 'history' && !!$('vm-changelog-disclosure')?.open;
        const entering = visible && !historyVisible;
        historyVisible = visible;
        // The real changelog owns its successful cache and in-flight request. A failed
        // read can retry on a subsequent visit, never on a background rerender.
        if (entering) dispatchView('changelog');
    }

    function applyRouteIntent(route) {
        if (route[3]) applyDetailDom(route[1], route[3]);
        if (route[2] && $(route[2])) $(route[2]).open = true;
    }

    function updateDetailOrientation(group) {
        if (!Object.hasOwn(detailRoutes, group)) return;
        const list = document.querySelector(`[data-vm-detail-list="${group}"]`);
        if (!list) return;
        const vertical = getComputedStyle(list).flexDirection === 'column';
        list.setAttribute('aria-orientation', vertical ? 'vertical' : 'horizontal');
        return vertical;
    }

    api.activateView = function (name, updateHash, event, explicit = true) {
        const route = resolveRoute(name);
        if (!route) return;
        waitingForBattery = null;
        name = route[0];
        applyRouteIntent(route);
        if (route[1]) api.activateSubview(name, route[1], explicit);
        const target = document.querySelector(`.vm-reorg-view[data-vm-view="${name}"]`);
        if (!target) return;
        cancelFeedback();
        if (renderedView === name && !target.classList.contains('hidden')) {
            if (updateHash) {
                try { history.replaceState(null, '', '#' + name); }
                catch (_) { location.hash = name; }
            }
            queueCheckpoint(false, explicit);
            return;
        }
        const userTransition = renderedView !== null && wantsFeedback(event);
        state.view = name;
        renderedView = name;

        // Read and position the sidebar indicator BEFORE toggling main views so
        // getBoundingClientRect() does not force synchronous full-page layout.
        let activeLink = null;
        document.querySelectorAll('#nav-list .nav-item[data-view]').forEach(link => {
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
        // style.top is the last committed marker position, not a layout read.
        const indicator = userTransition && activeLink ? $('nav-indicator') : null;
        const previousTop = parseFloat(indicator?.style.top);
        if (activeLink) api.positionIndicator?.(activeLink);

        document.querySelectorAll('.vm-reorg-view').forEach(view => {
            const active = view === target;
            view.classList.toggle('hidden', !active);
            view.classList.toggle('flex', active);
            view.setAttribute('aria-hidden', active ? 'false' : 'true');
        });
        document.querySelectorAll('.vm-legacy-view').forEach(view => {
            if (!view.classList.contains('hidden')) view.classList.add('hidden');
            if (view.classList.contains('flex')) view.classList.remove('flex');
            if (view.getAttribute('aria-hidden') !== 'true') view.setAttribute('aria-hidden', 'true');
        });

        const main = $('main-content');
        if (main && main.scrollTop !== 0) main.scrollTop = 0;
        if (updateHash) {
            try { history.replaceState(null, '', '#' + name); }
            catch (_) { location.hash = name; }
        }
        revealSelectedTab(name);
        if (userTransition) animateRoute(target, indicator, previousTop);
        dispatchView(name);
        if (legacy[name]) setTimeout(() => dispatchView(legacy[name]), 0);
        updateDetailOrientation(state.subviews[name]);
        syncHistoryVisibility();
        syncLifecycle();
        document.dispatchEvent(new CustomEvent('voltuiviewchanged', { detail: { view: name } }));
        queueCheckpoint(false, explicit);

        // Pull deferred advanced.js without blocking the visual section switch.
        const needPower = name === 'power-plans' || name === 'system-tools' || name === 'automations';
        if (needPower && !window.__voltPowerScriptsLoaded && typeof window.__voltEnsurePowerScripts === 'function') {
            window.__voltEnsurePowerScripts()
                .then(() => { if (state.view === name) syncLifecycle(); })
                .catch(() => {});
        }
    };

    api.activateSubview = function (group, name, explicit = true) {
        const route = resolveRoute(group, name);
        if (!route || !route[1]) return;
        if (group === state.view) waitingForBattery = null;
        cancelFeedback();
        const previousGroup = group;
        [group, name] = route;
        applyRouteIntent(route);
        applySubviewDom(group, name);
        if ((group !== previousGroup || route[3]) && state.view !== group) api.activateView(group, true, undefined, explicit);
        revealSelectedTab(group);
        if (group === state.view) {
            updateDetailOrientation(name);
            if (group === 'settings') syncHistoryVisibility();
        }
        if (group === 'system-tools' && name === 'startup') dispatchView('system');

        syncLifecycle();
        document.dispatchEvent(new CustomEvent('voltuisubviewchanged', {
            detail: { group, view: name }
        }));
        queueCheckpoint(false, group === state.view && explicit);
    };

    // Compound intent from search or tour: choose the detail before a visible
    // lifecycle transition. A remembered cleanup/battery/history must never
    // momentarily activate its sibling's reader (or vice versa).
    api.navigateTo = function (view, tab, detail) {
        const route = resolveRoute(view, tab);
        if (!route) return false;
        const [owner, section] = route;
        if (detail && (detailRoutes[section]?.[0] !== owner || !applyDetailDom(section, detail))) return false;
        if (section) api.activateSubview(owner, section);
        api.activateView(owner, true);
        return true;
    };

    async function quickAction(action) {
        if (['saver', 'balanced', 'performance'].includes(action)) {
            const planName = action === 'saver' ? 'powerSaver' : action;
            click(document.querySelector(`#plan-control [data-plan="${planName}"]`));
            return;
        }

        if (action === 'automatic') {
            const chip = $('manual-override-chip');
            if ($('btn-clear-manual-override') && !hidden(chip)) {
                click($('btn-clear-manual-override'));
            } else {
                const master = $('master-toggle');
                if (master && !master.checked) {
                    master.checked = true;
                    master.dispatchEvent(new Event('change', { bubbles: true }));
                }
                if (window.Host && Host.available) {
                    Host.call('clearManualOverride').catch(error =>
                        console.error('clearManualOverride failed', error));
                }
            }
            return;
        }

        if (action === 'gaming') {
            const active = !!(window.__voltGamingMode?.isActive?.());
            if (window.__voltGamingMode?.setEnabled) {
                window.__voltGamingMode.setEnabled(!active).catch(error =>
                    console.error('setGamingMode failed', error));
            } else {
                click($('pref-gaming-mode-home'));
            }
            return;
        }

        if (action === 'keep-awake') {
            if (keepAwakeInFlight || !window.Host || !Host.available) return;
            keepAwakeInFlight = true;
            try {
                const current = await Host.call('getKeepAwakeState');
                await Host.call('setKeepAwake', { enabled: !current?.enabled });
            } catch (error) {
                console.error('setKeepAwake failed', error);
            } finally {
                keepAwakeInFlight = false;
            }
        }
    }

    function configureWidgets() {
        const groups = $('widgets-groups');
        if (!groups) return;
        groups.classList.add('vm-widget-groups');
        Array.from(groups.children).forEach((section, index) => {
            section.dataset.widgetState = index ? 'disabled' : 'active';
        });
        filterWidgets('all');
    }

    function filterWidgets(filter) {
        state.widgetFilter = filter;
        document.querySelectorAll('.vm-widget-filters [data-widget-filter]').forEach(button => {
            const active = button.dataset.widgetFilter === filter;
            button.classList.toggle('active', active);
            button.setAttribute('aria-pressed', active ? 'true' : 'false');
        });
        const sections = Array.from(document.querySelectorAll('#widgets-groups > section'));
        sections.forEach(section => {
            section.classList.toggle('hidden',
                filter !== 'all' && section.dataset.widgetState !== filter);
        });
        const empty = $('vm-widget-filter-empty');
        if (empty) {
            const hasVisible = sections.length === 0 ||
                sections.some(section => !section.classList.contains('hidden'));
            empty.classList.toggle('hidden', hasVisible);
            empty.setAttribute('aria-hidden', hasVisible ? 'true' : 'false');
        }
    }

    function wireInteractions() {
        for (const list of document.querySelectorAll('[data-vm-detail-list]')) {
            const group = list.dataset.vmDetailList;
            list.addEventListener('click', event => {
                const tab = event.target.closest('[data-vm-detail-tab]');
                if (tab) api.activateDetail(group, tab.dataset.vmDetailTab);
            });
            list.addEventListener('keydown', event => {
                const current = event.target.closest('[data-vm-detail-tab]');
                if (!current) return;
                const vertical = updateDetailOrientation(group);
                const back = vertical ? 'ArrowUp' : 'ArrowLeft', forward = vertical ? 'ArrowDown' : 'ArrowRight';
                if (!['Home', 'End', back, forward].includes(event.key)) return;
                const tabs = Array.from(list.querySelectorAll('[data-vm-detail-tab]'));
                const index = tabs.indexOf(current);
                const next = event.key === 'Home' ? tabs[0] : event.key === 'End' ? tabs[tabs.length - 1] :
                    tabs[(index + (event.key === forward ? 1 : -1) + tabs.length) % tabs.length];
                event.preventDefault();
                api.activateDetail(group, next.dataset.vmDetailTab);
                next.focus();
            });
        }
        // A person who starts editing the visible fallback keeps that page,
        // even if an old battery restore request receives its capability later.
        const cancelPendingSource = event => {
            if (waitingForBattery === 'source' && event.target.matches?.('input, select, button')) {
                waitingForBattery = null;
                queueCheckpoint(false, true);
            }
        };
        for (const event of ['focusin', 'input', 'change'])
            $('power-timeouts-mount')?.addEventListener(event, cancelPendingSource);
        $('vm-changelog-disclosure')?.addEventListener('toggle', syncHistoryVisibility);
        // Arrow navigation focuses the next (not yet selected) tab; its single
        // reveal happens in activateSubview. Also reveal a remembered tab on focus.
        for (const group of scrollableTabGroups) {
            const rail = document.querySelector(`[data-vm-subnav="${group}"]`);
            rail?.addEventListener('focusin', event => {
                if (event.target.dataset.vmSubnavTarget === state.subviews[group]) revealSelectedTab(group);
            });
        }
        // Settings loads and saved state may flip checked without a user's click.
        // Leave those instant. Only the three CPU rule thumbs need this feedback.
        $('vm-automation-rules')?.addEventListener('click', event => {
            const input = event.target;
            if (!input.matches('input.toggle-checkbox[data-rule]')) return;
            cancelFeedback();
            if (!wantsFeedback(event) || !('pseudoElement' in (window.KeyframeEffect?.prototype || {}))) return;
            // 3rem track minus two 1px borders, two 3px insets and an 18px thumb.
            // Independent translate preserves the thumb's vertical centering.
            const from = input.checked ? 'calc(26px - 3rem)' : 'calc(3rem - 26px)';
            playFeedback(input.nextElementSibling, [{ translate: from }, { translate: '0px' }], 110, '::after');
        });

        const nav = $('nav-list');
        nav?.addEventListener('click', event => {
            const link = event.target.closest('a[data-view]');
            if (!link) return;
            event.preventDefault();
            event.stopImmediatePropagation();
            api.activateView(link.dataset.view, true, event);
        }, true);

        document.addEventListener('click', event => {
            const sub = event.target.closest('[data-vm-subnav-target]');
            if (sub) {
                event.preventDefault();
                api.activateSubview(sub.dataset.vmSubnavGroup, sub.dataset.vmSubnavTarget);
                return;
            }
            const go = event.target.closest('[data-vm-go]');
            if (go) {
                event.preventDefault();
                api.activateView(go.dataset.vmGo, true, event);
                return;
            }
            const action = event.target.closest('[data-vm-action]');
            if (action) {
                event.preventDefault();
                cancelFeedback();
                if (wantsFeedback(event)) {
                    playFeedback(action.querySelector('.material-symbols-outlined'), [
                        { transform: 'translateY(1px) scale(.93)' }, { transform: 'none' }
                    ], 105);
                }
                quickAction(action.dataset.vmAction);
                return;
            }
            const filter = event.target.closest('[data-widget-filter]');
            if (filter) {
                event.preventDefault();
                filterWidgets(filter.dataset.widgetFilter);
            }
        });

        document.addEventListener('keydown', event => {
            const current = event.target.closest?.('[data-vm-subnav-target]');
            if (!current) return;
            const keys = ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'];
            if (!keys.includes(event.key)) return;

            const group = current.dataset.vmSubnavGroup;
            const tabs = Array.from(document.querySelectorAll(`[data-vm-subnav-group="${group}"]`))
                .filter(tab => !hidden(tab));
            if (!tabs.length) return;

            const index = Math.max(0, tabs.indexOf(current));
            let nextIndex = index;
            if (event.key === 'Home') nextIndex = 0;
            else if (event.key === 'End') nextIndex = tabs.length - 1;
            else if (event.key === 'ArrowRight' || event.key === 'ArrowDown') {
                nextIndex = (index + 1) % tabs.length;
            } else {
                nextIndex = (index - 1 + tabs.length) % tabs.length;
            }

            event.preventDefault();
            const next = tabs[nextIndex];
            if (scrollableTabGroups.includes(group)) next.focus({ preventScroll: true });
            else next.focus();
            api.activateSubview(group, next.dataset.vmSubnavTarget);
        });
    }

    function applyLanguage() {
        api.applyTranslations?.();
        if (state.view === 'settings') revealSelectedTab('settings');
        document.dispatchEvent(new CustomEvent('voltuistranslated'));
    }

    function initialView() {
        const hash = location.hash.replace(/^#/, '');
        return resolveRoute(hash) ? hash : 'overview';
    }

    function takeBootRoute() {
        if (!location.search?.includes('resume=') || location.origin !== 'https://app.local' ||
            location.pathname !== '/index.html') return null;
        const url = new URL(location.href);
        const hints = url.searchParams.getAll('resume');
        // One-use host input, not a deep link or persisted browser state. Explicit existing hashes win.
        url.searchParams.delete('resume');
        try { history.replaceState(null, '', url.pathname + url.search + url.hash); } catch (_) {}
        if (url.hash || hints.length !== 1 || hints[0].length > 64) return null;
        return canonicalParts(hints[0]);
    }

    function canonicalParts(id) {
        if (typeof id !== 'string' || id.length > 64) return null;
        const parts = id.split('/'), [view, tab, detail] = parts;
        if (!Object.prototype.hasOwnProperty.call(routes, view)) return null;
        if (view === 'overview') return parts.length === 1 ? parts : null;
        if (!routes[view].includes(tab)) return null;
        const keys = detailRoutes[tab];
        if (keys?.[0] === view) {
            if (parts.length === 2) return tab === 'maintenance' || tab === 'updates' ? null : parts;
            return parts.length === 3 && keys.includes(detail, 1) && encodedDetail(tab, detail) ? parts : null;
        }
        return parts.length === 2 ? parts : null;
    }

    // A native reveal challenge is separate from route persistence. There is only
    // one per current intent; superseded documents never drive a later window.
    let revealRequest = null, newestToken = '', revealQueued = false, observedPanel = null, panelObserver = null;
    function observePanel(panel) {
        if (panel === observedPanel) return;
        panelObserver?.disconnect();
        observedPanel = panel;
        if (!panel) return;
        panelObserver ??= new MutationObserver(checkReveal);
        panelObserver.observe(panel, { subtree: true, childList: true, attributes: true,
            attributeFilter: ['class', 'hidden', 'disabled', 'aria-disabled', 'data-lookup'] });
    }

    function selectedControlsReady(id) {
        // Eager controls are wired by the router/settings handlers. Only these
        // routes have a separate, asynchronous owner of their first interaction.
        const enabled = key => $(key)?.disabled === false;
        switch (id) {
        case 'automations/scheduled':
            return enabled('btn-schedule-action') || enabled('btn-edit-schedule') || enabled('btn-check-schedule');
        case 'system-tools/storage': return enabled('storage-refresh');
        case 'power-plans/source': return $('power-timeout-loading')?.hidden === true;
        case 'power-plans/advanced': case 'power-plans/advanced/devices':
            return $('adv-loading')?.hidden === true;
        case 'power-plans/advanced/cleanup': return enabled('btn-clean-extra-plans');
        case 'system-tools/memory': return !!window.VoltAdvanced && !!$('ram-stats-grid');
        case 'power-plans/keep-awake':
            return ['ready', 'unavailable'].includes($('keep-awake-status')?.dataset.lookup);
        case 'widgets/widget': case 'widgets/launcher': return window.VoltSettingsCore?.prepareReveal?.(id) === true;
        default: return true;
        }
    }

    function usableSurface(request) {
        if (!didReportMount) return null;
        // A genuine setup failure has its own live Retry/Exit and must not wait on
        // VoltSetup.ready (which only resolves when the required plans exist).
        const open = id => $(id)?.classList.contains('hidden') === false;
        if (window.__voltSettings && window.__welcome?.isOpen()) return 'welcome';
        if (!window.VoltSetup?.checked) return null;
        if (open('setup-overlay')) return $('setup-overlay').getAttribute('aria-busy') !== 'true' ? 'setup' : null;
        if (!window.__voltSettings || !window.ExtraPlansCleanup?.checked) return null;
        if (open('extra-plans-overlay')) return 'extra-plans';

        const current = activeCheckpoint();
        // Native accepts readiness only after its ordinary, canonical checkpoint.
        if (waitingForBattery || current !== lastCheckpoint) return null;
        if (current !== request.route && !(state.hasBattery === false &&
            ((request.route === 'monitoring/battery' && current === 'monitoring/hardware') ||
             (request.route === 'power-plans/source/battery' && current === 'power-plans/source')))) {
            observePanel(null);
            return null;
        }
        if (selectedControlsReady(current)) return current;
        // No polling, layout measurement or rAF: a hidden WebView may never paint.
        // Observe only the selected panel, only while its existing controls become operable.
        observePanel($('vm-panel-' + state.view + '-' + state.subviews[state.view]));
        return null;
    }

    function hasNewChoice(request) { return chosenRoute && chosenRoute !== request.route; }

    function checkReveal() {
        if (!revealRequest || revealQueued || (revealRequest.ready && !hasNewChoice(revealRequest))) return;
        revealQueued = true;
        queueMicrotask(() => {
            revealQueued = false;
            const request = revealRequest;
            if (!request) return;
            let signal;
            if (hasNewChoice(request) && chosenRoute === lastCheckpoint && chosenRoute === activeCheckpoint()) {
                // Commit first, then ask for a new challenge; this is not a readiness ACK.
                signal = 'select:' + request.token + ':' + chosenRoute;
                revealRequest = null;
            } else {
                if (request.ready) return;
                const surface = usableSurface(request);
                if (!surface) return;
                signal = 'ready:' + request.token + ':' + surface;
                // WPF commits on its dispatcher. A later choice must still be able to
                // revoke this message before that turn, without repeated ready notifications.
                request.ready = true;
            }
            observePanel(null);
            try { window.chrome.webview.postMessage('volt:dashboard-route:' + signal); }
            catch (_) { /* Host retired this document. */ }
        });
    }
    api.checkReveal = checkReveal;

    function prepareReveal(event) {
        const request = event.detail;
        if (location.origin !== 'https://app.local' || location.pathname !== '/index.html' ||
            typeof request?.token !== 'string' || !/^[1-9]\d{0,18}$/.test(request.token) ||
            !canonicalParts(request.route)) return;
        const { token, route } = request;
        if (token.length < newestToken.length || (token.length === newestToken.length && token <= newestToken)) return;
        newestToken = token;
        if (request.openScheduler === true && route === 'automations/scheduled') openScheduler();
        revealRequest = { token, route };
        observePanel(null);
        checkReveal();
    }

    function openScheduler() {
        chosenRoute = null; // Earlier local input cannot outrank a newer, explicit tray command.
        if (revealRequest?.route !== 'automations/scheduled') { revealRequest = null; observePanel(null); }
        api.activateView('system', true, undefined, false); // Navigation only, never a power action.
        queueCheckpoint(true);
    }

    function mountInitialRoute() {
        const resume = takeBootRoute();
        if (!resume) { api.activateView(initialView(), false); return; }
        let [view, tab, detail] = resume;
        const batteryOwner = view === 'monitoring' && tab === 'battery' ? 'monitoring' :
            view === 'power-plans' && tab === 'source' && detail === 'battery' ? 'source' : null;
        if (batteryOwner && state.hasBattery !== true) {
            if (batteryOwner === 'monitoring') tab = 'hardware';
            else detail = 'screen';
        }
        if (detail) applyDetailDom(tab, detail);
        if (tab) applySubviewDom(view, tab);
        api.activateView(view, true);
        // Only while the original fallback is still selected and untouched.
        waitingForBattery = state.hasBattery === null ? batteryOwner : null;
    }

    function boot() {
        if (api.ready) return;
        api.ready = true;
        api.installViews?.();
        relocate();
        api.installSidebar?.();
        api.installTopStatus?.();
        wireInteractions();
        applyLanguage();
        installBatteryCapabilityDetection();

        document.addEventListener('visibilitychange', () => { if (document.hidden) cancelFeedback(); });
        document.addEventListener('resourceprofilechange', event => {
            if (event.detail?.uiVisible === false) cancelFeedback();
        });
        reducedMotion?.addEventListener?.('change', event => { if (event.matches) cancelFeedback(); });
        document.addEventListener('langchanged', applyLanguage);
        let resizeRaf = 0;
        window.addEventListener('resize', () => {
            cancelFeedback();
            if (resizeRaf) return;
            const reposition = () => {
                resizeRaf = 0;
                api.positionIndicator?.(
                    document.querySelector(`#nav-list .nav-item[data-view="${state.view}"]`)
                );
                revealSelectedTab(state.view);
                updateDetailOrientation(state.subviews[state.view]);
            };
            if (typeof requestAnimationFrame === 'function') resizeRaf = requestAnimationFrame(reposition);
            else reposition();
        }, { passive: true });

        Object.entries(state.subviews).forEach(([group, name]) =>
            applySubviewDom(group, name));
        mountInitialRoute();
        document.addEventListener('dashboardPrepareReveal', prepareReveal);
        document.addEventListener('settingsloaded', checkReveal);
        document.addEventListener('voltbatteryavailabilitychanged', checkReveal);
        document.addEventListener('dashboardOpenScheduler', openScheduler);
        window.addEventListener('hashchange', () => {
            const hash = location.hash.slice(1);
            // Handle only these compatibility entry points; do not turn other fragments into new routes.
            if (['changelog', 'settings/changelog', 'settings/info'].includes(hash)) api.activateView(hash, false);
        });
        document.dispatchEvent(new CustomEvent('voltuiready'));
        shellMounted = renderedView !== null;
        queueCheckpoint();
    }

    if (document.readyState !== 'loading') boot();
    else if (typeof document.addEventListener === 'function') document.addEventListener('DOMContentLoaded', boot, { once: true });
    else window.addEventListener('load', boot, { once: true });
})();

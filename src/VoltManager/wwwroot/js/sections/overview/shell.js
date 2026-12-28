/**
 * Dashboard shell controls: gaming mode bridge, sidebar collapse/indicator,
 * tray minimize, monitoring toggle, and lazy power module loading via VoltSectionLoader.
 */
(function () {
    'use strict';

    const deferredPowerScripts = [
        'js/sections/power-plans/plan-catalog.js',
        'js/sections/power-plans/timeouts.js',
        'js/sections/power-plans/advanced-params.js',
        'js/sections/system-tools/memory.js',
    ];
    const navList = document.getElementById('nav-list');
    const navIndicator = document.getElementById('nav-indicator');
    const btnMonitoring = document.getElementById('btn-monitoring-toggle');
    const monitoringDot = document.getElementById('monitoring-dot');
    const monitoringLabel = document.getElementById('monitoring-label');

    let gamingModeActive = false;
    let pendingPowerScripts = null;
    let viewTransitionEpoch = 0;
    let resizeIndicatorRaf = 0;

    function t(key) {
        return window.I18n && typeof window.I18n.t === 'function' ? window.I18n.t(key) : key;
    }

    function isHostAvailable() {
        return !!(window.Host && window.Host.available);
    }

    function coerceGamingModeState(data) {
        if (data && data.state) return data.state;
        return data || { active: false };
    }

    function applyGamingModeState(data) {
        const state = coerceGamingModeState(data);
        gamingModeActive = !!state.active;
        document.dispatchEvent(new CustomEvent('gamingmodechanged', { detail: state }));
        renderMonitoringState();
    }

    async function setGamingMode(enabled) {
        if (!isHostAvailable()) return { success: false, state: { active: gamingModeActive } };
        const res = await window.Host.call('setGamingMode', { enabled: !!enabled });
        if (res && res.success === false) throw new Error('Modalità gaming non aggiornata');
        applyGamingModeState(res);
        return res;
    }

    window.__voltGamingMode = {
        isActive: () => gamingModeActive,
        apply: applyGamingModeState,
        setEnabled: setGamingMode,
    };

    function getNavLinks() {
        return Array.from(document.querySelectorAll('#nav-list a[data-view]'));
    }

    function getViews() {
        const views = {};
        document.querySelectorAll('#main-content .view[id^="view-"]').forEach(el => {
            views[el.id.replace(/^view-/, '')] = el;
        });
        return views;
    }

    function positionIndicator(link) {
        const indicator = navIndicator || document.getElementById('nav-indicator');
        if (!link || !indicator) return;
        const parent = indicator.offsetParent || indicator.parentElement;
        if (!parent) return;
        const pr = parent.getBoundingClientRect();
        const lr = link.getBoundingClientRect();
        indicator.style.top = (lr.top - pr.top) + 'px';
        indicator.style.height = lr.height + 'px';
    }

    function getActiveNavLink() {
        return document.querySelector('#nav-list a.text-secondary-container[data-view]') || getNavLinks()[0];
    }

    function _sidebarReposition() {
        const activeLink = getActiveNavLink();
        if (activeLink) positionIndicator(activeLink);
    }

    function activate(link) {
        getNavLinks().forEach(item => {
            item.classList.remove('text-secondary-container', 'font-bold', 'bg-surface-container-high/50');
            item.classList.add('text-on-surface-variant', 'font-medium', 'opacity-80');
            item.querySelector('.material-symbols-outlined')?.classList.remove('icon-fill');
        });
        link.classList.add('text-secondary-container', 'font-bold', 'bg-surface-container-high/50');
        link.classList.remove('text-on-surface-variant', 'font-medium', 'opacity-80');
        link.querySelector('.material-symbols-outlined')?.classList.add('icon-fill');
        positionIndicator(link);
    }

    function loadScriptOnce(src) {
        const loader = window.VoltSectionLoader;
        if (loader && typeof loader.loadModuleOnce === 'function') {
            return loader.loadModuleOnce(src);
        }
        return Promise.reject(new Error('VoltSectionLoader unavailable: ' + src));
    }

    function ensurePowerScripts() {
        if (window.__voltPowerScriptsLoaded) return Promise.resolve();
        if (pendingPowerScripts) return pendingPowerScripts;

        pendingPowerScripts = deferredPowerScripts
            .reduce((chain, src) => chain.then(() => loadScriptOnce(src)), Promise.resolve())
            .then(() => {
                window.__voltPowerScriptsLoaded = true;
            })
            .finally(() => {
                pendingPowerScripts = null;
            });
        return pendingPowerScripts;
    }

    function needsPowerScripts(name) {
        return name === 'power' || name === 'system' ||
            name === 'power-plans' || name === 'system-tools';
    }

    window.__voltEnsurePowerScripts = ensurePowerScripts;

    function showView(name) {
        const requestId = ++viewTransitionEpoch;
        const views = getViews();
        if (!views[name]) return;
        const show = () => {
            if (requestId !== viewTransitionEpoch) return;
            Object.entries(views).forEach(([key, el]) => el.classList.toggle('hidden', key !== name));
            const route = window.VoltViewLifecycle?.route?.() || { subviews: {} };
            window.VoltViewLifecycle?.transition({ view: name, subviews: route.subviews || {} });
            document.dispatchEvent(new CustomEvent('viewchange', { detail: { view: name } }));
        };
        if (needsPowerScripts(name)) {
            ensurePowerScripts().then(show).catch(err => {
                console.error(err);
                show();
            });
        } else {
            show();
        }
    }

    function activatePowerPanel(key) {
        const view = document.getElementById('view-power');
        if (!view || !key) return;
        view.querySelectorAll('.pm-seg').forEach(seg => {
            const on = seg.dataset.pm === key;
            seg.classList.toggle('active', on);
            seg.setAttribute('aria-selected', on ? 'true' : 'false');
        });
        view.querySelectorAll('.vm-acc-item[data-pm]').forEach(item => {
            const on = item.dataset.pm === key;
            item.classList.toggle('pm-active', on);
            item.dataset.open = on ? 'true' : 'false';
        });
        const route = window.VoltViewLifecycle?.route?.() || { view: 'power', subviews: {} };
        window.VoltViewLifecycle?.transition({
            view: route.view || 'power',
            subviews: { ...(route.subviews || {}), power: key },
        });
    }

    function mountSystemTab() {
        window.VoltScheduledTab?.mount?.();
        window.VoltStartupTab?.mount?.();
        document.dispatchEvent(new CustomEvent('navmounted'));
    }

    window.VoltSystemTab = { mount: mountSystemTab };

    function renderMonitoringState() {
        if (!window.__voltSettings || !btnMonitoring || !monitoringDot || !monitoringLabel) return;
        const settings = window.__voltSettings.get();
        if (gamingModeActive) {
            monitoringDot.className = 'w-2 h-2 rounded-full bg-secondary-container monitoring-live shadow-[0_0_8px_var(--vm-accent)]';
            monitoringLabel.dataset.i18n = 'nav_gaming_mode';
            monitoringLabel.textContent = t('nav_gaming_mode');
            return;
        }
        const isPaused = !settings.masterAutomationEnabled || !!settings.override;
        if (!isPaused) {
            monitoringDot.className = 'w-2 h-2 rounded-full bg-secondary-container monitoring-live shadow-[0_0_8px_var(--vm-accent)]';
            monitoringLabel.dataset.i18n = 'nav_monitoring';
            monitoringLabel.textContent = t('nav_monitoring');
        } else {
            monitoringDot.className = 'w-2 h-2 rounded-full bg-on-surface-variant';
            monitoringLabel.dataset.i18n = 'nav_monitoring_paused';
            monitoringLabel.textContent = t('nav_monitoring_paused');
        }
    }

    function wireSidebarCollapse() {
        const KEY = 'volt.sidebarCollapsed';
        const nav = document.getElementById('side-nav');
        const toggleBtn = document.getElementById('btn-sidebar-toggle');
        if (!nav || !toggleBtn) return;

        let collapsed = false;

        function apply(nextCollapsed, shouldPersist) {
            collapsed = !!nextCollapsed;
            document.body.classList.toggle('sidebar-collapsed', collapsed);
            nav.dataset.collapsed = collapsed ? 'true' : 'false';
            toggleBtn.setAttribute('aria-expanded', collapsed ? 'false' : 'true');
            const label = collapsed ? 'Espandi barra laterale' : 'Comprimi barra laterale';
            toggleBtn.title = label;
            toggleBtn.setAttribute('aria-label', label);
            if (shouldPersist) {
                try { localStorage.setItem(KEY, collapsed ? '1' : '0'); } catch (_) {}
            }
            _sidebarReposition();
        }

        try { collapsed = localStorage.getItem(KEY) === '1'; } catch (_) {}
        apply(collapsed, false);

        toggleBtn.addEventListener('click', event => {
            if (window.matchMedia?.('(max-width: 900px)')?.matches) return;
            apply(!collapsed, true);
            window.VoltUiReorg?.feedbackSidebarToggle?.(toggleBtn, collapsed, event);
        });
    }

    function wireShellControls() {
        if (window.VoltUiReorg) {
            window.VoltUiReorg.positionIndicator = positionIndicator;
        }

        if (navList) {
            navList.addEventListener('click', e => {
                const link = e.target.closest('a[data-view]');
                if (!link || !navList.contains(link)) return;
                e.preventDefault();
                activate(link);
                showView(link.dataset.view);
            });
        }

        document.addEventListener('click', e => {
            const seg = e.target.closest('#view-power .pm-seg');
            if (seg) activatePowerPanel(seg.dataset.pm);
        });

        const initialLink = getNavLinks()[0];
        if (initialLink) positionIndicator(initialLink);

        document.addEventListener('navmounted', _sidebarReposition);
        window.addEventListener('resize', () => {
            if (resizeIndicatorRaf) return;
            resizeIndicatorRaf = requestAnimationFrame(() => {
                resizeIndicatorRaf = 0;
                const activeLink = document.querySelector('#nav-list a.text-secondary-container[data-view]');
                if (activeLink) positionIndicator(activeLink);
            });
        }, { passive: true });

        document.getElementById('btn-minimize-tray')?.addEventListener('click', () => {
            if (isHostAvailable()) window.Host.call('minimizeToTray').catch(() => {});
        });

        if (btnMonitoring) {
            btnMonitoring.addEventListener('click', async () => {
                if (!window.__voltSettings || !isHostAvailable()) return;
                if (gamingModeActive) {
                    try { await setGamingMode(false); }
                    catch (err) { console.error('Failed to disable gaming mode', err); }
                    return;
                }
                const settings = window.__voltSettings.get();
                const isPaused = !settings.masterAutomationEnabled || !!settings.override;
                if (!isPaused) {
                    if (window.openOverrideModal) window.openOverrideModal('balanced');
                    return;
                }
                settings.masterAutomationEnabled = true;
                const masterToggle = document.getElementById('master-toggle');
                if (masterToggle) masterToggle.checked = true;
                try { await window.Host.call('clearManualOverride'); }
                catch (err) { console.error('Failed to clear manual override', err); }
                renderMonitoringState();
                window.__voltSettings.save();
            });
        }

        wireSidebarCollapse();
    }

    function onLazyViewEvent(e) {
        if (needsPowerScripts(e.detail && e.detail.view)) {
            ensurePowerScripts().catch(() => {});
        }
    }

    document.addEventListener('viewchange', e => {
        onLazyViewEvent(e);
        if (e.detail && e.detail.view === 'system') mountSystemTab();
    });
    document.addEventListener('voltuiviewchanged', onLazyViewEvent);
    document.addEventListener('settingsloaded', () => {
        mountSystemTab();
        renderMonitoringState();
    });
    document.addEventListener('voltmonitoringchanged', renderMonitoringState);
    document.addEventListener('langchanged', renderMonitoringState);

    if (isHostAvailable()) {
        window.Host.on('gamingModeChanged', applyGamingModeState);
        window.Host.call('getGamingMode').then(applyGamingModeState).catch(() => {});
    }

    window.VoltShell = {
        applyGamingModeState,
        setGamingMode,
        positionIndicator,
        loadScriptOnce,
        ensurePowerScripts,
        needsPowerScripts,
        mountSystemTab,
        renderMonitoringState,
        showView,
    };

    wireShellControls();
    mountSystemTab();
})();

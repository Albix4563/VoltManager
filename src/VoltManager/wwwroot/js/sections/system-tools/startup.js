/**
 * System tools: Windows startup apps inventory, search filter, and CRUD actions.
 * Optimization: caches loaded startupApps in memory so langchanged re-renders
 * translated labels, counters, and cards without issuing a redundant getStartupApps RPC.
 */
(function () {
    'use strict';

    let systemWired = false;
    let startupLoaded = false;
    let startupLoading = false;
    let startupReadVersion = 0;
    let cachedStartupApps = { enabled: [], disabled: [] };
    let statusState = { key: '', detail: '', isError: false, source: 'write' };

    function t(key) {
        const lang = window.I18n && window.I18n.getLang ? window.I18n.getLang() : 'it';
        return window.I18n && window.I18n.feature ? window.I18n.feature('system', key, lang) : key;
    }

    function esc(value) {
        if (window.VoltDom && typeof window.VoltDom.esc === 'function') {
            return window.VoltDom.esc(value);
        }
        return String(value == null ? '' : value)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function escAttr(value) {
        return esc(value);
    }

    function isHostAvailable() {
        return !!(window.Host && window.Host.available);
    }

    function setStartupStatus(text, isError, source = 'write', key = '', detail = '') {
        statusState = { key, detail, isError: !!isError, source };
        const status = document.getElementById('startup-status');
        if (!status) return;
        status.dataset.source = source;
        status.textContent = text;
        status.hidden = !text;
        status.classList.remove('err', 'ok');
        if (text) status.classList.add(isError ? 'err' : 'ok');
    }

    function refreshStatusTranslation() {
        if (!statusState.key) return;
        const text = t(statusState.key) + (statusState.detail || '');
        const status = document.getElementById('startup-status');
        if (!status) return;
        status.textContent = text;
        status.hidden = !text;
    }

    function confirmStartupWrite(result) {
        if (result?.success !== true) throw new Error(result?.message || t('startupUnconfirmed'));
    }

    function updateStartupCounters(enabled, disabled) {
        const enabledCount = document.getElementById('startup-enabled-count');
        const disabledCount = document.getElementById('startup-disabled-count');
        if (enabledCount) enabledCount.textContent = enabled == null ? '--' : String(enabled);
        if (disabledCount) disabledCount.textContent = disabled == null ? '--' : String(disabled);
    }

    function setStartupInventoryMessage(text) {
        const message = document.getElementById('startup-filter-empty');
        if (!message) return;
        if (message.textContent !== text) message.textContent = text;
        message.hidden = !text;
    }

    function renderStartupList(container, apps, fallbackEnabled) {
        container.innerHTML = apps.map(app => {
            const isEnabled = typeof app.enabled === 'boolean' ? app.enabled : !!fallbackEnabled;
            const state = isEnabled ? 'on' : 'off';
            const name = app.name || t('unknown');
            const source = app.source || '';
            const command = app.path || app.command || '';
            const nextEnabled = !isEnabled;
            const searchText = (name + ' ' + source + ' ' + command).toLowerCase();
            const managedBadge = app.isManaged
                ? '<span class="startup-managed-badge"><span class="material-symbols-outlined text-[13px]" aria-hidden="true">verified</span>' + esc(t('managed')) + '</span>'
                : '';
            const statusChip = '<span class="startup-status-chip">' + esc(isEnabled ? t('active') : t('inactive')) + '</span>';
            const toggleButton = '<button class="startup-switch" data-state="' + state + '" aria-pressed="' + (isEnabled ? 'true' : 'false') + '" aria-label="' + escAttr((isEnabled ? t('disableStartup') : t('enableStartup')) + ' ' + name) + '" title="' + escAttr(t('switchHint')) + '" data-toggle-startup-id="' + escAttr(app.id) + '" data-toggle-startup-enabled="' + (nextEnabled ? 'true' : 'false') + '" type="button">' +
                '<span class="startup-switch__track" aria-hidden="true"><span class="startup-switch__label startup-switch__label-on">' + esc(t('on')) + '</span><span class="startup-switch__label startup-switch__label-off">' + esc(t('off')) + '</span><span class="startup-switch__knob"><span class="material-symbols-outlined startup-switch__icon startup-switch__icon-on">check</span><span class="material-symbols-outlined startup-switch__icon startup-switch__icon-off">close</span></span></span>' +
                '</button>';
            const removeButton = app.isManaged
                ? '<button class="startup-remove-btn" data-remove-startup-id="' + escAttr(app.id) + '" aria-label="' + escAttr(t('remove') + ' ' + name) + '" title="' + escAttr(t('remove')) + '" type="button"><span class="material-symbols-outlined text-[18px]" aria-hidden="true">delete</span></button>'
                : '';
            return '<article class="startup-card" data-state="' + state + '" data-search-text="' + escAttr(searchText) + '">' +
                '<div class="startup-card__accent"></div>' +
                '<div class="startup-card__header"><div class="startup-card__title-wrap"><div class="startup-card__app-icon" aria-hidden="true"><span class="material-symbols-outlined">apps</span></div><div class="startup-card__meta"><p class="startup-card__name">' + esc(name) + '</p><div class="startup-card__badges">' + statusChip + managedBadge + '</div></div></div>' +
                '<div class="startup-actions">' + toggleButton + removeButton + '</div></div>' +
                '<div class="startup-card__details">' +
                '<div class="startup-detail-line"><span class="startup-detail-label">' + esc(t('source')) + '</span><span class="startup-detail-value">' + esc(source) + '</span></div>' +
                '<div class="startup-detail-line"><span class="startup-detail-label">' + esc(t('command')) + '</span><span class="startup-detail-value" title="' + escAttr(command) + '">' + esc(command) + '</span></div>' +
                '</div></article>';
        }).join('');
    }

    function filterStartupApps(query) {
        if (!startupLoaded) return;
        const normalized = String(query || '').trim().toLowerCase();
        let total = 0;
        let visible = 0;
        for (const id of ['startup-enabled-list', 'startup-disabled-list']) {
            const list = document.getElementById(id);
            if (!list) continue;
            let matches = 0;
            for (const card of list.children) {
                card.hidden = normalized !== '' && !String(card.dataset.searchText || '').includes(normalized);
                if (!card.hidden) ++matches;
            }
            if (list.parentElement) list.parentElement.hidden = matches === 0;
            visible += matches;
            total += list.childElementCount;
        }
        const groups = document.getElementById('startup-groups');
        if (groups) groups.hidden = visible === 0;
        setStartupInventoryMessage(visible ? '' : t(total ? 'startupNoMatches' : 'empty'));
    }

    function renderFromCache() {
        if (!startupLoaded) return;
        const enabledList = document.getElementById('startup-enabled-list');
        const disabledList = document.getElementById('startup-disabled-list');
        if (!enabledList || !disabledList) return;
        renderStartupList(enabledList, cachedStartupApps.enabled, true);
        renderStartupList(disabledList, cachedStartupApps.disabled, false);
        updateStartupCounters(cachedStartupApps.enabled.length, cachedStartupApps.disabled.length);
        filterStartupApps(document.getElementById('startup-search')?.value || '');
    }

    async function loadStartupApps(force) {
        if ((startupLoaded || startupLoading) && !force) return;
        const enabledList = document.getElementById('startup-enabled-list');
        const disabledList = document.getElementById('startup-disabled-list');
        const groups = document.getElementById('startup-groups');
        if (!enabledList || !disabledList || !groups) return;

        const read = ++startupReadVersion;
        startupLoaded = false;
        startupLoading = true;
        groups.hidden = true;
        updateStartupCounters(null, null);
        if (document.getElementById('startup-status')?.dataset.source === 'read') setStartupStatus('', false);
        setStartupInventoryMessage(isHostAvailable() ? t('loading') : '');
        try {
            if (!isHostAvailable()) {
                setStartupStatus(t('startupUnavailable'), true, 'read', 'startupUnavailable');
                return;
            }
            const data = await window.Host.call('getStartupApps');
            if (read !== startupReadVersion) return;
            if (!Array.isArray(data?.enabled) || !Array.isArray(data?.disabled)) {
                setStartupStatus(t('startupUnavailable'), true, 'read', 'startupUnavailable');
                setStartupInventoryMessage('');
                return;
            }
            cachedStartupApps = {
                enabled: data.enabled.slice(),
                disabled: data.disabled.slice(),
            };
            startupLoaded = true;
            renderFromCache();
        } catch (err) {
            if (read !== startupReadVersion) return;
            setStartupStatus(t('loadErr') + err.message, true, 'read', 'loadErr', err.message);
            setStartupInventoryMessage('');
        } finally {
            if (read === startupReadVersion) startupLoading = false;
        }
    }

    function refreshLabels() {
        const pairs = [
            ['.system-startup-title', 'startupTitle'],
            ['.system-startup-sub', 'startupSub'],
            ['.system-startup-add', 'add'],
            ['.system-startup-enabled', 'enabled'],
            ['.system-startup-disabled', 'disabled'],
        ];
        pairs.forEach(([sel, key]) => document.querySelectorAll(sel).forEach(el => { el.textContent = t(key); }));
        document.querySelectorAll('.system-startup-refresh').forEach(el => {
            const label = t('refresh');
            el.setAttribute('aria-label', label);
            el.setAttribute('data-tooltip', label);
        });
        const startupSearch = document.getElementById('startup-search');
        if (startupSearch) {
            startupSearch.placeholder = t('searchStartup');
            startupSearch.setAttribute('aria-label', t('searchStartup'));
        }
        refreshStatusTranslation();
        if (startupLoading) setStartupInventoryMessage(isHostAvailable() ? t('loading') : '');
        else if (startupLoaded) renderFromCache();
    }

    function wireSystemUi() {
        if (systemWired) return;
        systemWired = true;

        document.addEventListener('click', async e => {
            const refresh = e.target.closest('#btn-refresh-startup-apps');
            if (refresh) { await loadStartupApps(true); return; }

            const add = e.target.closest('#btn-add-startup-app');
            if (add && isHostAvailable()) {
                add.disabled = true;
                try {
                    const picked = await window.Host.call('pickStartupExecutable');
                    if (picked && picked.path) {
                        confirmStartupWrite(await window.Host.call('addStartupApp', { path: picked.path }));
                        setStartupStatus(t('added'), false, 'write', 'added');
                        await loadStartupApps(true);
                    }
                } catch (err) { setStartupStatus(t('addErr') + err.message, true, 'write', 'addErr', err.message); }
                finally { add.disabled = false; }
                return;
            }

            const startupToggle = e.target.closest('[data-toggle-startup-id]');
            if (startupToggle && isHostAvailable()) {
                startupToggle.disabled = true;
                try {
                    const result = await window.Host.call('setStartupAppEnabled', {
                        id: startupToggle.dataset.toggleStartupId,
                        enabled: startupToggle.dataset.toggleStartupEnabled === 'true',
                    });
                    confirmStartupWrite(result);
                    setStartupStatus(t('toggled'), false, 'write', 'toggled');
                    await loadStartupApps(true);
                } catch (err) { setStartupStatus(t('toggleErr') + err.message, true, 'write', 'toggleErr', err.message); }
                finally { startupToggle.disabled = false; }
                return;
            }

            const remove = e.target.closest('[data-remove-startup-id]');
            if (remove && isHostAvailable()) {
                remove.disabled = true;
                try {
                    const result = await window.Host.call('removeStartupApp', { id: remove.dataset.removeStartupId });
                    confirmStartupWrite(result);
                    setStartupStatus(t('removed'), false, 'write', 'removed');
                    await loadStartupApps(true);
                } catch (err) { setStartupStatus(t('removeErr') + err.message, true, 'write', 'removeErr', err.message); }
                finally { remove.disabled = false; }
            }
        });

        document.addEventListener('input', e => {
            if (e.target.id === 'startup-search') filterStartupApps(e.target.value);
        });
    }

    function maybeActivate() {
        const state = window.VoltUiReorg?.state;
        if (state && state.view === 'system-tools' && state.subviews?.['system-tools'] === 'startup') {
            void loadStartupApps(false);
        }
    }

    function mount() {
        refreshLabels();
    }

    window.VoltStartupTab = {
        mount,
        refreshLabels,
        loadStartupApps,
        filterStartupApps,
        renderFromCache,
    };

    wireSystemUi();
    mount();
    document.addEventListener('viewchange', e => {
        if (e.detail && e.detail.view === 'system') {
            mount();
            void loadStartupApps(false);
        }
    });
    document.addEventListener('voltuiviewchanged', maybeActivate);
    document.addEventListener('voltuisubviewchanged', maybeActivate);
    document.addEventListener('langchanged', refreshLabels);
})();

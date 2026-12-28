/**
 * Settings store and system info bootstrap for Overview and shared consumers.
 * CRITICAL: Never initializes window.__voltSettings until Host.call('getSettings') resolves.
 */
(function () {
    'use strict';

    const SAVE_DEBOUNCE_MS = 400;
    const loadHooks = [];
    const afterSaveHooks = [];

    let settings = null;
    let startWithWindows = false;
    let saveTimer = null;
    let loadPromise = null;
    let systemInfoPromise = null;
    let hostListenersWired = false;

    function byId(id) {
        return typeof document !== 'undefined' ? document.getElementById(id) : null;
    }

    function setText(id, value) {
        const el = byId(id);
        const text = value == null ? '' : String(value);
        if (el && el.textContent !== text) el.textContent = text;
    }

    function isHostAvailable() {
        return !!(typeof window !== 'undefined' && window.Host && window.Host.available);
    }

    function dispatch(name, detail) {
        if (typeof document === 'undefined' || typeof CustomEvent !== 'function') return;
        document.dispatchEvent(detail === undefined ? new CustomEvent(name) : new CustomEvent(name, { detail }));
    }

    function emitMonitoringChanged(reason) {
        dispatch('voltmonitoringchanged', { reason: reason || 'updated' });
    }

    function runAfterSaveHooks() {
        const tasks = afterSaveHooks
            .map(hook => {
                try { return hook(settings); }
                catch (err) { console.error('settings afterSave hook failed', err); return null; }
            })
            .filter(Boolean);
        return tasks.length ? Promise.all(tasks) : Promise.resolve();
    }

    function runLoadHooks(res) {
        loadHooks.forEach(hook => {
            try { hook(settings, res); }
            catch (err) { console.error('settings load hook failed', err); }
        });
    }

    function saveSettingsNow() {
        clearTimeout(saveTimer);
        saveTimer = null;
        if (!isHostAvailable() || !settings) return Promise.resolve();
        if (window.I18n && typeof window.I18n.getLang === 'function') {
            settings.language = window.I18n.getLang();
        }
        return window.Host.call('saveSettings', settings).then(() => runAfterSaveHooks());
    }

    function scheduleSave() {
        clearTimeout(saveTimer);
        saveTimer = setTimeout(() => {
            saveSettingsNow().catch(err => console.error('saveSettings failed', err));
        }, SAVE_DEBOUNCE_MS);
    }

    function syncMonitoringFromHost() {
        if (!isHostAvailable() || !window.__voltSettings) return Promise.resolve(false);
        return window.Host.call('getSettings').then(res => {
            if (!res || !res.settings || !window.__voltSettings) return false;
            const current = window.__voltSettings.get();
            if (current && typeof current === 'object') Object.assign(current, res.settings);
            if (typeof res.startWithWindows === 'boolean') {
                startWithWindows = res.startWithWindows;
                window.__voltSettings.startWithWindows = startWithWindows;
            }
            emitMonitoringChanged('host-refresh');
            return true;
        }).catch(() => false);
    }

    function wireHostListeners() {
        if (hostListenersWired || !isHostAvailable() || typeof window.Host.on !== 'function') return;
        hostListenersWired = true;
        window.Host.on('automationStateChanged', () => { void syncMonitoringFromHost(); });
        window.Host.on('manualOverrideChanged', () => { void syncMonitoringFromHost(); });
    }

    function applyBootstrapThemeAndFont(res) {
        window.__voltThemeCatalog = res.themeCatalog || {};
        window.__voltThemeState = res.theme || null;
        if (window.VoltTheme && typeof window.VoltTheme.apply === 'function') {
            settings.themeColor = window.VoltTheme.apply(
                settings.themeColor || (res.theme && res.theme.themeColor),
                res.theme && res.theme.palette);
        }
        if (window.VoltFont && typeof window.VoltFont.apply === 'function' && settings) {
            settings.font = window.VoltFont.apply(settings.font);
        }
    }

    function exposeStore(res) {
        startWithWindows = res.startWithWindows;
        // Initialize window.__voltSettings strictly after getSettings resolves.
        window.__voltSettings = {
            get: () => settings,
            save: scheduleSave,
            saveNow: () => saveSettingsNow().catch(err => {
                console.error('saveSettings failed', err);
                throw err;
            }),
            startWithWindows,
        };
    }

    function loadSettings() {
        if (!isHostAvailable()) return Promise.resolve(null);
        if (loadPromise) return loadPromise;

        wireHostListeners();
        loadPromise = window.Host.call('getSettings').then(async res => {
            if (!res || !res.settings) {
                loadPromise = null;
                return null;
            }
            settings = res.settings;
            if (window.I18n && typeof window.I18n.initFromSettings === 'function') {
                await window.I18n.initFromSettings(res);
            }
            if (window.I18n && typeof window.I18n.getLang === 'function') {
                settings.language = window.I18n.getLang();
            }
            applyBootstrapThemeAndFont(res);
            exposeStore(res);
            runLoadHooks(res);
            dispatch('settingsloaded');
            emitMonitoringChanged('loaded');
            return window.__voltSettings;
        }).catch(err => {
            loadPromise = null;
            console.error('getSettings failed', err);
            return null;
        });
        return loadPromise;
    }

    function renderVersionBadge(info) {
        if (!info || info.appVersion == null) return;
        const prefix = window.I18n && typeof window.I18n.t === 'function'
            ? window.I18n.t('set_updates_curr')
            : '';
        setText('version-badge', prefix + 'v' + info.appVersion);
    }

    function applySystemInfo(info) {
        if (!info) return;
        window.VoltSystemInfo = info;
        dispatch('systeminfoloaded', info);
        setText('cpu-name', info.cpuName);
        setText('gpu-name', info.gpuName);
        setText('info-cpu', info.cpuName);
        setText('info-gpu', info.gpuName);
        setText('info-ram', info.ramTotalGb != null ? info.ramTotalGb + ' GB' : '');
        setText('info-os', info.osVersion);
        if (info.appVersion != null) {
            setText('info-version', 'v' + info.appVersion);
            setText('sidebar-version', 'VOLT MANAGER v' + info.appVersion);
            renderVersionBadge(info);
        }
    }

    function boot() {
        if (!isHostAvailable()) return Promise.resolve(null);
        if (systemInfoPromise) return systemInfoPromise;

        systemInfoPromise = window.Host.call('getSystemInfo').then(info => {
            applySystemInfo(info);
            return info;
        }).catch(err => {
            systemInfoPromise = null;
            console.error('getSystemInfo failed', err);
            return null;
        });
        return systemInfoPromise;
    }

    function registerLoadHook(hook) {
        if (typeof hook !== 'function') return () => {};
        loadHooks.push(hook);
        if (window.__voltSettings) {
            try { hook(settings, { settings, startWithWindows }); }
            catch (err) { console.error('settings load hook failed', err); }
        }
        return () => {
            const idx = loadHooks.indexOf(hook);
            if (idx >= 0) loadHooks.splice(idx, 1);
        };
    }

    function registerSaveHook(hook) {
        if (typeof hook !== 'function') return () => {};
        afterSaveHooks.push(hook);
        return () => {
            const idx = afterSaveHooks.indexOf(hook);
            if (idx >= 0) afterSaveHooks.splice(idx, 1);
        };
    }

    window.VoltSettingsStore = {
        loadSettings,
        boot,
        get: () => settings,
        save: scheduleSave,
        saveNow: saveSettingsNow,
        isLoaded: () => !!window.__voltSettings,
        syncMonitoringFromHost,
        registerLoadHook,
        registerSaveHook,
    };

    if (typeof document !== 'undefined') {
        document.addEventListener('langchanged', () => {
            if (window.VoltSystemInfo) renderVersionBadge(window.VoltSystemInfo);
        });
    }

    if (isHostAvailable()) {
        wireHostListeners();
        void boot();
    }
})();

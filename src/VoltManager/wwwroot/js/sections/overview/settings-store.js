/**
 * Settings store and system info bootstrap for Overview and shared consumers.
 * CRITICAL: Never initializes window.__voltSettings until Host.call('getSettings') resolves.
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId, setText } from '../../core/dom.js';
import { apply as applyFont } from '../../core/font.js';
import { publish } from '../../core/host-globals.js';

const SAVE_DEBOUNCE_MS = 400;
const loadHooks = [];
const afterSaveHooks = [];

let settings = null;
let startWithWindows = false;
let saveTimer = null;
let loadPromise = null;
let systemInfoPromise = null;
let hostListenersWired = false;

function setTextById(id, value) {
    setText(byId(id), value);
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

export function getSettings() {
    return settings;
}

export function isSettingsLoaded() {
    return !!window.__voltSettings;
}

export function saveSettingsNow() {
    clearTimeout(saveTimer);
    saveTimer = null;
    if (!Host.available || !settings) return Promise.resolve();
    settings.language = I18n.getLang();
    return Host.call('saveSettings', settings).then(() => runAfterSaveHooks());
}

export function saveSettings() {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => {
        saveSettingsNow().catch(err => console.error('saveSettings failed', err));
    }, SAVE_DEBOUNCE_MS);
}

export function syncMonitoringFromHost() {
    if (!Host.available || !window.__voltSettings) return Promise.resolve(false);
    return Host.call('getSettings').then(res => {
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
    if (hostListenersWired || !Host.available) return;
    hostListenersWired = true;
    Host.on('automationStateChanged', () => { void syncMonitoringFromHost(); });
    Host.on('manualOverrideChanged', () => { void syncMonitoringFromHost(); });
}

function applyBootstrapThemeAndFont(res) {
    publish('__voltThemeCatalog', res.themeCatalog || {});
    publish('__voltThemeState', res.theme || null);
    if (window.VoltTheme && typeof window.VoltTheme.apply === 'function') {
        settings.themeColor = window.VoltTheme.apply(
            settings.themeColor || (res.theme && res.theme.themeColor),
            res.theme && res.theme.palette);
    }
    if (settings) {
        settings.font = applyFont(settings.font);
    }
}

function exposeStore(res) {
    startWithWindows = res.startWithWindows;
    // Initialize window.__voltSettings strictly after getSettings resolves.
    publish('__voltSettings', {
        get: () => settings,
        save: saveSettings,
        saveNow: () => saveSettingsNow().catch(err => {
            console.error('saveSettings failed', err);
            throw err;
        }),
        startWithWindows,
    });
}

export function loadSettings() {
    if (!Host.available) return Promise.resolve(null);
    if (loadPromise) return loadPromise;

    wireHostListeners();
    loadPromise = Host.call('getSettings').then(async res => {
        if (!res || !res.settings) {
            loadPromise = null;
            return null;
        }
        settings = res.settings;
        await I18n.initFromSettings(res);
        settings.language = I18n.getLang();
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
    setTextById('version-badge', I18n.t('set_updates_curr') + 'v' + info.appVersion);
}

function applySystemInfo(info) {
    if (!info) return;
    publish('VoltSystemInfo', info);
    dispatch('systeminfoloaded', info);
    setTextById('cpu-name', info.cpuName);
    setTextById('gpu-name', info.gpuName);
    setTextById('info-cpu', info.cpuName);
    setTextById('info-gpu', info.gpuName);
    setTextById('info-ram', info.ramTotalGb != null ? info.ramTotalGb + ' GB' : '');
    setTextById('info-os', info.osVersion);
    if (info.appVersion != null) {
        setTextById('info-version', 'v' + info.appVersion);
        setTextById('sidebar-version', 'VOLT MANAGER v' + info.appVersion);
        renderVersionBadge(info);
    }
}

export function bootSettingsStore() {
    if (!Host.available) return Promise.resolve(null);
    if (systemInfoPromise) return systemInfoPromise;

    systemInfoPromise = Host.call('getSystemInfo').then(info => {
        applySystemInfo(info);
        return info;
    }).catch(err => {
        systemInfoPromise = null;
        console.error('getSystemInfo failed', err);
        return null;
    });
    return systemInfoPromise;
}

export function registerLoadHook(hook) {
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

export function registerSaveHook(hook) {
    if (typeof hook !== 'function') return () => {};
    afterSaveHooks.push(hook);
    return () => {
        const idx = afterSaveHooks.indexOf(hook);
        if (idx >= 0) afterSaveHooks.splice(idx, 1);
    };
}

export function initSettingsStore() {
    clearTimeout(saveTimer);
    saveTimer = null;
    settings = null;
    startWithWindows = false;
    loadPromise = null;
    systemInfoPromise = null;
    hostListenersWired = false;
    loadHooks.length = 0;
    afterSaveHooks.length = 0;

    publish('VoltSettingsStore', {
        loadSettings,
        boot: bootSettingsStore,
        get: getSettings,
        save: saveSettings,
        saveNow: saveSettingsNow,
        isLoaded: isSettingsLoaded,
        syncMonitoringFromHost,
        registerLoadHook,
        registerSaveHook,
    });

    if (typeof document !== 'undefined') {
        document.addEventListener('langchanged', () => {
            if (window.VoltSystemInfo) renderVersionBadge(window.VoltSystemInfo);
        });
    }

    if (Host.available) {
        wireHostListeners();
        void bootSettingsStore();
    }
}

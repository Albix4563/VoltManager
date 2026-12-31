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
const monitoringLocks = new WeakSet();
const EDITOR_SELECTORS = [
    '#view-overview .vm-quick-grid',
    '#plan-control', '#btn-clear-manual-override', '#vm-power-source', '#vm-keep-awake',
    '#vm-panel-automations-rules .vm-row-panel', '#vm-rules-sampling', '#vm-automation-profiles',
    '#vm-automation-gaming', '#vm-detail-panel-gaming-detection', '#vm-detail-panel-gaming-rules',
    '#view-settings .vm-detail-pane[data-vm-detail-panel="window"]',
    '#view-settings .vm-detail-pane[data-vm-detail-panel="shortcuts"]', '#vm-detail-panel-general-interface',
    '#vm-panel-settings-appearance', '#vm-detail-panel-maintenance-backup', '#vm-detail-panel-maintenance-auto',
    '#view-settings .update-channel-field',
].join(',');

let settings = null;
let startWithWindows = false;
let saveTimer = null;
let loadPromise = null;
let settingsStatus = 'idle';
let hasLoadedSettings = false;
let settingsEpoch = 0;
let saveInFlight = null;
let queuedSave = null;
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
    return settingsStatus === 'ready' && !!settings;
}

function renderRecovery() {
    if (typeof document === 'undefined') return;
    const locked = !!Host?.available && !isSettingsLoaded();
    const monitoring = byId('btn-monitoring-toggle');
    if (monitoring) {
        // Keep the standalone control discoverable, but never activate it without
        // settings. Only release a disabled state acquired by this settings gate.
        if (locked && !monitoring.disabled) {
            monitoringLocks.add(monitoring);
            monitoring.disabled = true;
        } else if (!locked && monitoringLocks.delete(monitoring)) {
            monitoring.disabled = false;
        }
        monitoring.toggleAttribute('data-vm-settings-locked', locked);
    }
    for (const editor of document.querySelectorAll(EDITOR_SELECTORS)) {
        editor.inert = locked;
        editor.toggleAttribute('data-vm-settings-locked', locked);
    }
    const panel = byId('vm-settings-recovery');
    const message = byId('vm-settings-recovery-message');
    const retry = byId('vm-settings-retry');
    if (!panel || !message || !retry) return;
    const loading = settingsStatus === 'loading' || settingsStatus === 'idle';
    message.textContent = locked ? I18n.t(loading ? 'settings_recovery_loading'
        : settingsStatus === 'save-error' ? 'settings_recovery_save' : 'settings_recovery_read') : '';
    retry.disabled = loading;
    retry.hidden = settingsStatus === 'idle';
    panel.hidden = !locked;
}

function setSettingsStatus(next) {
    settingsStatus = next;
    renderRecovery();
    const recoveryKey = next === 'save-error' ? 'settings_recovery_save'
        : next === 'read-error' ? 'settings_recovery_read' : null;
    dispatch('voltsettingsaccesschanged', { ready: isSettingsLoaded(), recoveryKey });
}

function installRecoveryUi() {
    const retry = byId('vm-settings-retry');
    retry?.addEventListener('click', () => {
        if (settingsStatus !== 'read-error' && settingsStatus !== 'save-error') return;
        const hadFocus = document.activeElement === retry;
        void loadSettings().then(result => {
            if (!hadFocus || (document.activeElement !== retry && document.activeElement !== document.body)) return;
            if (result) {
                const activeLink = document.querySelector('#nav-list [aria-current="page"]')
                    ?? document.querySelector('#nav-list a[data-view]');
                activeLink?.focus();
            } else retry.focus();
        });
    });
    renderRecovery();
}

const settingsUnavailable = () => new Error('Settings are not ready to save.');

export function saveSettingsNow() {
    clearTimeout(saveTimer);
    saveTimer = null;
    if (!Host.available) return Promise.resolve();
    if (!isSettingsLoaded()) return Promise.reject(settingsUnavailable());

    const epoch = settingsEpoch;
    if (saveInFlight) {
        if (!queuedSave) {
            const queued = saveInFlight.then(() => {
                if (queuedSave === queued) queuedSave = null;
                if (epoch !== settingsEpoch) throw settingsUnavailable();
                return saveSettingsNow();
            }, err => {
                if (queuedSave === queued) queuedSave = null;
                throw err;
            });
            queuedSave = queued;
        }
        return queuedSave;
    }

    const send = async () => {
        try {
            settings.language = I18n.getLang();
            const result = await Host.call('saveSettings', structuredClone(settings));
            if (result?.success !== true) throw new Error('saveSettings was not acknowledged.');
        } catch (err) {
            if (epoch === settingsEpoch) {
                // A missing acknowledgement may mean the host already saved. Never
                // resend our draft; re-enable controls only after a fresh read.
                clearTimeout(saveTimer);
                saveTimer = null;
                settingsEpoch++;
                loadPromise = null;
                setSettingsStatus('save-error');
                Host.fail(err);
            }
            throw err;
        }
        if (epoch !== settingsEpoch || !isSettingsLoaded()) throw settingsUnavailable();
        await runAfterSaveHooks().catch(err => console.error('settings afterSave hook failed', err));
    };
    const pending = send().finally(() => {
        if (saveInFlight === pending) saveInFlight = null;
    });
    saveInFlight = pending;
    return pending;
}

export function saveSettings() {
    if (!Host.available || !isSettingsLoaded()) return;
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => {
        saveSettingsNow().catch(() => { /* The shared recovery panel already describes the failure. */ });
    }, SAVE_DEBOUNCE_MS);
}

export function syncMonitoringFromHost() {
    if (!Host.available || !isSettingsLoaded()) return Promise.resolve(false);
    const epoch = settingsEpoch;
    return Host.call('getSettings').then(res => {
        if (!isSettingsSnapshot(res?.settings) || epoch !== settingsEpoch || !isSettingsLoaded()) return false;
        const current = window.__voltSettings.get();
        if (current && typeof current === 'object') Object.assign(current, res.settings);
        if ('startWithWindows' in res) {
            window.__voltSettings.startWithWindowsNoticeCode = res.startWithWindowsNoticeCode;
            window.__voltSettings.startWithWindowsErrorCode = null;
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

function applyBootstrapThemeAndFont(settings, res) {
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
        saveNow: saveSettingsNow,
        startWithWindowsNoticeCode: res.startWithWindowsNoticeCode,
        startWithWindowsErrorCode: null,
        startWithWindows,
    });
}

function isSettingsSnapshot(candidate) {
    return !!candidate && typeof candidate.masterAutomationEnabled === 'boolean' &&
        Array.isArray(candidate.rules) && candidate.rules.every(rule => rule && typeof rule.id === 'string');
}

export function loadSettings() {
    if (!Host.available) return Promise.resolve(null);
    if (loadPromise) return loadPromise;

    wireHostListeners();
    const epoch = ++settingsEpoch;
    const migrateLegacy = !hasLoadedSettings;
    setSettingsStatus('loading');
    loadPromise = Host.call('getSettings').then(async res => {
        const candidate = res?.settings;
        if (!isSettingsSnapshot(candidate)) throw new Error('Invalid settings response.');
        await I18n.initFromSettings(res, { migrateLegacy });
        if (epoch !== settingsEpoch) return null;
        candidate.language = I18n.getLang();
        applyBootstrapThemeAndFont(candidate, res);
        settings = candidate;
        exposeStore(res);
        hasLoadedSettings = true;
        setSettingsStatus('ready');
        runLoadHooks(res);
        dispatch('settingsloaded');
        emitMonitoringChanged('loaded');
        return window.__voltSettings;
    }).catch(err => {
        if (epoch === settingsEpoch) {
            loadPromise = null;
            setSettingsStatus('read-error');
            console.error('getSettings failed', err);
        }
        return null;
    });
    return loadPromise;
}

function renderVersionBadge(info) {
    if (!info || info.appVersion == null) return;
    setTextById('version-badge', I18n.t('set_updates_curr') + 'v' + info.appVersion);
}

export function setSystemInfo(info) {
    if (!info) return;
    publish('VoltSystemInfo', info);
}

function applySystemInfo(info) {
    if (!info) return;
    setSystemInfo(info);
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
    if (isSettingsLoaded()) {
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
    settingsEpoch++;
    settingsStatus = 'idle';
    hasLoadedSettings = false;
    saveInFlight = null;
    queuedSave = null;
    startWithWindows = false;
    loadPromise = null;
    systemInfoPromise = null;
    hostListenersWired = false;
    loadHooks.length = 0;
    afterSaveHooks.length = 0;

    if (typeof document !== 'undefined') {
        installRecoveryUi();
        document.addEventListener('langchanged', () => {
            renderRecovery();
            if (window.VoltSystemInfo) renderVersionBadge(window.VoltSystemInfo);
        });
    }

    if (Host.available) {
        wireHostListeners();
        void bootSettingsStore();
    }
}

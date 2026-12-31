/** Settings preferences and maintenance tools owned by the Settings route. */
import { Host, publicErrorText } from '../../core/bridge.js';
import { pendingButtonAction } from '../../core/bridge-feedback.js';
import { installLifecycle } from '../../core/lifecycle.js';
import { currentSettings, getSettingsStore } from '../../core/state.js';
import { tr, setStatus, setToggle } from './core.js';

const disposers = [];
const feedbackCopy = new Map();
let initialized = false;

function listen(target, type, handler, options) {
    if (!target) return;
    target.addEventListener(type, handler, options);
    disposers.push(() => target.removeEventListener(type, handler, options));
}

function showAutostart(value, notice = '') {
    const toggle = document.getElementById('toggle-autostart');
    const retry = document.getElementById('autostart-retry');
    const status = document.getElementById('autostart-status');
    const known = typeof value === 'boolean';
    if (toggle) {
        toggle.hidden = !known;
        toggle.classList.toggle('hidden', !known);
        if (known) setToggle(toggle, value);
        else toggle.dataset.on = 'unknown';
    }
    if (retry) { retry.hidden = known; retry.classList.toggle('hidden', known); }
    if (status) status.textContent = notice || '';
}

function autostartNotice(value, code, errorCode) {
    switch (code) {
        case 'useInstaller': return tr('startup_use_installer', 'Install VoltManager using Setup and try again.');
        case 'statusUnknown': return tr('startup_status_unknown', 'Retry to check Windows startup without changing anything.');
        default: return errorCode ? publicErrorText({ code: errorCode }) : typeof value === 'boolean' ? '' :
            tr('startup_status_unknown', 'Retry to check Windows startup without changing anything.');
    }
}

function syncAutostart(api = getSettingsStore()) {
    if (!api) return;
    showAutostart(api.startWithWindows, autostartNotice(
        api.startWithWindows, api.startWithWindowsNoticeCode, api.startWithWindowsErrorCode));
}

function syncPreferences() {
    const api = getSettingsStore();
    const settings = currentSettings();
    if (!api || !settings) return;
    syncAutostart(api);
    setToggle(document.getElementById('toggle-start-maximized'), !!settings.startMaximized);
    setToggle(document.getElementById('toggle-tray'), !!settings.closeToTray);
}

let autostartBusy = false;
async function onAutostart() {
    if (autostartBusy) return;
    autostartBusy = true;
    const toggle = document.getElementById('toggle-autostart');
    const reread = toggle?.dataset.on === 'unknown';
    const api = getSettingsStore();
    const settings = currentSettings();
    function apply(value, code, errorCode) {
        if (api) {
            api.startWithWindows = value;
            api.startWithWindowsNoticeCode = code;
            api.startWithWindowsErrorCode = errorCode;
        }
        if (settings && typeof value === 'boolean') settings.startWithWindows = value;
        showAutostart(value, autostartNotice(value, code, errorCode));
    }
    try {
        if (reread) {
            const res = await Host.call('getSettings');
            apply(res?.startWithWindows, res?.startWithWindowsNoticeCode);
        } else {
            const res = await Host.call('setStartWithWindows', { enabled: toggle?.dataset.on !== 'true' });
            apply(res?.enabled, res?.noticeCode, res?.success === false ? 'operationFailed' : null);
        }
    } catch (err) {
        // A missing acknowledgement does not say whether the write took effect.
        apply(null, null, err?.code || 'operationFailed');
    } finally { autostartBusy = false; }
}

async function onStartMaximized() {
    const toggle = document.getElementById('toggle-start-maximized');
    const enable = toggle?.dataset.on !== 'true';
    setToggle(toggle, enable);
    try {
        const res = await Host.call('setStartMaximized', { enabled: enable });
        if (res && res.success === false) {
            setToggle(toggle, !enable);
            setStatus(() => publicErrorText(), true);
            return;
        }
        const settings = currentSettings();
        if (settings) settings.startMaximized = enable;
    } catch (err) {
        setToggle(toggle, !enable);
        setStatus(() => publicErrorText(err), true);
    }
}

async function onTray() {
    const toggle = document.getElementById('toggle-tray');
    const enable = toggle?.dataset.on !== 'true';
    setToggle(toggle, enable);
    try {
        await Host.call('setCloseToTray', { enabled: enable });
        const settings = currentSettings();
        if (settings) settings.closeToTray = enable;
    } catch (err) {
        setToggle(toggle, !enable);
        setStatus(() => publicErrorText(err), true);
    }
}

function renderFeedback(id, copy) {
    const node = document.getElementById(id);
    if (node) node.textContent = copy();
}

function setFeedback(id, copy) {
    feedbackCopy.set(id, copy);
    renderFeedback(id, copy);
}

function feedback(id, key, fallback, path) {
    setFeedback(id, () => tr(key, fallback) + (path ? ' ' + path : ''));
}

function feedbackError(id, error, key, fallback) {
    setFeedback(id, () => publicErrorText(error, tr(key, fallback)));
}

async function onExportSettings() {
    const id = 'vm-backup-status';
    try {
        const result = await Host.call('exportSettings', undefined, { timeoutMs: 0 });
        if (result?.cancelled) feedback(id, 'set_diagnostics_cancelled', 'Export cancelled.');
        else if (result?.success) feedback(id, 'set_backup_export_ok', 'Settings exported.', result.path);
        else feedback(id, 'set_backup_export_fail', 'Could not export settings.');
    } catch (err) {
        feedbackError(id, err, 'set_backup_export_fail', 'Could not export settings.');
    }
}

async function onImportSettings() {
    const id = 'vm-backup-status';
    try {
        const result = await Host.call('importSettings', undefined, { timeoutMs: 0 });
        if (result?.cancelled) feedback(id, 'set_backup_import_cancelled', 'Import cancelled.');
        else if (result?.success) location.reload();
        else feedback(id, 'set_backup_import_fail', 'Could not import settings.');
    } catch (err) {
        feedbackError(id, err, 'set_backup_import_fail', 'Could not import settings.');
    }
}

async function onExportDiagnostics() {
    const id = 'vm-diagnostics-status';
    try {
        const result = await Host.call('exportDiagnostics', undefined, { timeoutMs: 0 });
        if (result?.cancelled) feedback(id, 'set_diagnostics_cancelled', 'Export cancelled.');
        else if (result?.success) feedback(id, 'set_diagnostics_ok', 'Diagnostics exported.', result.path);
        else feedback(id, 'set_diagnostics_fail', 'Could not export diagnostics.');
    } catch (err) {
        feedbackError(id, err, 'set_diagnostics_fail', 'Could not export diagnostics.');
    }
}

async function onOpenLogs() {
    const id = 'vm-diagnostics-status';
    try {
        const result = await Host.call('openLogFolder');
        if (result?.success) feedback(id, 'set_logs_ok', 'Log folder opened.');
        else feedback(id, 'set_logs_fail', 'Could not open log folder.');
    } catch (err) {
        feedbackError(id, err, 'set_logs_fail', 'Could not open log folder.');
    }
}

function init() {
    if (initialized) return;
    initialized = true;
    listen(document, 'settingsloaded', syncPreferences);
    listen(document, 'langchanged', () => {
        syncAutostart();
        for (const [id, copy] of feedbackCopy) renderFeedback(id, copy);
    });
    listen(document.getElementById('pref-autostart'), 'click', onAutostart);
    listen(document.getElementById('pref-start-maximized'), 'click', onStartMaximized);
    listen(document.getElementById('pref-tray'), 'click', onTray);
    for (const [id, action] of [
        ['btn-export-settings', onExportSettings], ['btn-import-settings', onImportSettings],
        ['btn-export-diagnostics', onExportDiagnostics], ['btn-open-logs', onOpenLogs],
    ]) {
        const button = document.getElementById(id);
        if (button) listen(button, 'click', pendingButtonAction(button, action));
    }
    syncPreferences();
}

function dispose() {
    while (disposers.length) {
        try { disposers.pop()(); } catch (_) {}
    }
    initialized = false;
}

export function initPreferencesTools() {
    if (!Host.available) return;
    installLifecycle().register('settings-preferences-tools', {
        matches: route => route.view === 'settings',
        init,
        activate: syncPreferences,
        deactivate() {},
        dispose,
    });
}

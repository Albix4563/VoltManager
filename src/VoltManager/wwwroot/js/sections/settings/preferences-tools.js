/** Settings preferences and maintenance tools owned by the Settings route. */
import { Host } from '../../core/bridge.js';
import { installLifecycle } from '../../core/lifecycle.js';
import { currentSettings, getSettingsStore } from '../../core/state.js';
import { lt, tr, setStatus, setToggle } from './core.js';

const disposers = [];
let initialized = false;

function listen(target, type, handler, options) {
    if (!target) return;
    target.addEventListener(type, handler, options);
    disposers.push(() => target.removeEventListener(type, handler, options));
}

function syncPreferences() {
    const api = getSettingsStore();
    const settings = currentSettings();
    if (!api || !settings) return;
    const autostart = typeof api.startWithWindows === 'boolean'
        ? api.startWithWindows
        : !!settings.startWithWindows;
    setToggle(document.getElementById('toggle-autostart'), autostart);
    setToggle(document.getElementById('toggle-start-maximized'), !!settings.startMaximized);
    setToggle(document.getElementById('toggle-tray'), !!settings.closeToTray);
}

async function onAutostart() {
    const toggle = document.getElementById('toggle-autostart');
    const enable = toggle?.dataset.on !== 'true';
    setToggle(toggle, enable);
    try {
        const res = await Host.call('setStartWithWindows', { enabled: enable });
        const api = getSettingsStore();
        const settings = currentSettings();
        if (res && res.success === false) {
            const actual = typeof res.enabled === 'boolean' ? res.enabled : !enable;
            setToggle(toggle, actual);
            if (api) api.startWithWindows = actual;
            if (settings) settings.startWithWindows = actual;
            setStatus(tr('msg_err', lt('err')) + (res.message || ''), true);
            return;
        }
        const actual = typeof res?.enabled === 'boolean' ? res.enabled : enable;
        setToggle(toggle, actual);
        if (api) api.startWithWindows = actual;
        if (settings) settings.startWithWindows = actual;
    } catch (err) {
        setToggle(toggle, !enable);
        Host.fail(err, msg => setStatus(tr('msg_err', lt('err')) + msg, true));
    }
}

async function onStartMaximized() {
    const toggle = document.getElementById('toggle-start-maximized');
    const enable = toggle?.dataset.on !== 'true';
    setToggle(toggle, enable);
    try {
        const res = await Host.call('setStartMaximized', { enabled: enable });
        if (res && res.success === false) {
            setToggle(toggle, !enable);
            setStatus(tr('msg_err', lt('err')) + (res.message || ''), true);
            return;
        }
        const settings = currentSettings();
        if (settings) settings.startMaximized = enable;
    } catch (err) {
        setToggle(toggle, !enable);
        Host.fail(err, msg => setStatus(tr('msg_err', lt('err')) + msg, true));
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
        Host.fail(err, msg => setStatus(tr('msg_err', lt('err')) + msg, true));
    }
}

function feedback(id, key, fallback, detail) {
    const node = document.getElementById(id);
    if (node) node.textContent = tr(key, fallback) + (detail ? ' ' + detail : '');
}

async function onExportSettings() {
    const id = 'vm-backup-status';
    try {
        const result = await Host.call('exportSettings', undefined, { timeoutMs: 0 });
        if (result?.cancelled) feedback(id, 'set_diagnostics_cancelled', 'Export cancelled.');
        else if (result?.success) feedback(id, 'set_backup_export_ok', 'Settings exported.', result.path);
        else feedback(id, 'set_backup_export_fail', 'Could not export settings.', result?.error);
    } catch (err) {
        Host.fail(err, msg => feedback(id, 'set_backup_export_fail', 'Could not export settings.', msg));
    }
}

async function onImportSettings() {
    const id = 'vm-backup-status';
    try {
        const result = await Host.call('importSettings', undefined, { timeoutMs: 0 });
        if (result?.cancelled) feedback(id, 'set_backup_import_cancelled', 'Import cancelled.');
        else if (result?.success) location.reload();
        else feedback(id, 'set_backup_import_fail', 'Could not import settings.', result?.error);
    } catch (err) {
        Host.fail(err, msg => feedback(id, 'set_backup_import_fail', 'Could not import settings.', msg));
    }
}

async function onExportDiagnostics() {
    const id = 'vm-diagnostics-status';
    try {
        const result = await Host.call('exportDiagnostics', undefined, { timeoutMs: 0 });
        if (result?.cancelled) feedback(id, 'set_diagnostics_cancelled', 'Export cancelled.');
        else if (result?.success) feedback(id, 'set_diagnostics_ok', 'Diagnostics exported.', result.path);
        else feedback(id, 'set_diagnostics_fail', 'Could not export diagnostics.', result?.error);
    } catch (err) {
        Host.fail(err, msg => feedback(id, 'set_diagnostics_fail', 'Could not export diagnostics.', msg));
    }
}

async function onOpenLogs() {
    const id = 'vm-diagnostics-status';
    try {
        const result = await Host.call('openLogFolder');
        if (result?.success) feedback(id, 'set_logs_ok', 'Log folder opened.');
        else feedback(id, 'set_logs_fail', 'Could not open log folder.', result?.error);
    } catch (err) {
        Host.fail(err, msg => feedback(id, 'set_logs_fail', 'Could not open log folder.', msg));
    }
}

function init() {
    if (initialized) return;
    initialized = true;
    listen(document, 'settingsloaded', syncPreferences);
    listen(document.getElementById('pref-autostart'), 'click', onAutostart);
    listen(document.getElementById('pref-start-maximized'), 'click', onStartMaximized);
    listen(document.getElementById('pref-tray'), 'click', onTray);
    listen(document.getElementById('btn-export-settings'), 'click', onExportSettings);
    listen(document.getElementById('btn-import-settings'), 'click', onImportSettings);
    listen(document.getElementById('btn-export-diagnostics'), 'click', onExportDiagnostics);
    listen(document.getElementById('btn-open-logs'), 'click', onOpenLogs);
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

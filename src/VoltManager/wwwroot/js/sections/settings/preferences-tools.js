/** Settings preferences and maintenance tools owned by the Settings route. */
(function () {
    if (!window.Host || !Host.available || !window.VoltViewLifecycle || !window.VoltSettingsCore) return;

    const core = window.VoltSettingsCore;
    const disposers = [];
    let initialized = false;

    function listen(target, type, handler, options) {
        if (!target) return;
        target.addEventListener(type, handler, options);
        disposers.push(() => target.removeEventListener(type, handler, options));
    }

    function currentSettings() {
        const api = window.__voltSettings;
        if (!api) return null;
        return api.get ? api.get() : api;
    }

    function syncPreferences() {
        const api = window.__voltSettings;
        const settings = currentSettings();
        if (!api || !settings) return;
        const autostart = typeof api.startWithWindows === 'boolean'
            ? api.startWithWindows
            : !!settings.startWithWindows;
        core.setToggle(document.getElementById('toggle-autostart'), autostart);
        core.setToggle(document.getElementById('toggle-start-maximized'), !!settings.startMaximized);
        core.setToggle(document.getElementById('toggle-tray'), !!settings.closeToTray);
    }

    async function onAutostart() {
        const toggle = document.getElementById('toggle-autostart');
        const enable = toggle?.dataset.on !== 'true';
        core.setToggle(toggle, enable);
        try {
            const res = await Host.call('setStartWithWindows', { enabled: enable });
            const api = window.__voltSettings;
            const settings = currentSettings();
            if (res && res.success === false) {
                const actual = typeof res.enabled === 'boolean' ? res.enabled : !enable;
                core.setToggle(toggle, actual);
                if (api) api.startWithWindows = actual;
                if (settings) settings.startWithWindows = actual;
                core.setStatus(core.tr('msg_err', core.lt('err')) + (res.message || ''), true);
                return;
            }
            const actual = typeof res?.enabled === 'boolean' ? res.enabled : enable;
            core.setToggle(toggle, actual);
            if (api) api.startWithWindows = actual;
            if (settings) settings.startWithWindows = actual;
        } catch (err) {
            core.setToggle(toggle, !enable);
            Host.fail(err, msg => core.setStatus(core.tr('msg_err', core.lt('err')) + msg, true));
        }
    }

    async function onStartMaximized() {
        const toggle = document.getElementById('toggle-start-maximized');
        const enable = toggle?.dataset.on !== 'true';
        core.setToggle(toggle, enable);
        try {
            const res = await Host.call('setStartMaximized', { enabled: enable });
            if (res && res.success === false) {
                core.setToggle(toggle, !enable);
                core.setStatus(core.tr('msg_err', core.lt('err')) + (res.message || ''), true);
                return;
            }
            const settings = currentSettings();
            if (settings) settings.startMaximized = enable;
        } catch (err) {
            core.setToggle(toggle, !enable);
            Host.fail(err, msg => core.setStatus(core.tr('msg_err', core.lt('err')) + msg, true));
        }
    }

    async function onTray() {
        const toggle = document.getElementById('toggle-tray');
        const enable = toggle?.dataset.on !== 'true';
        core.setToggle(toggle, enable);
        try {
            await Host.call('setCloseToTray', { enabled: enable });
            const settings = currentSettings();
            if (settings) settings.closeToTray = enable;
        } catch (err) {
            core.setToggle(toggle, !enable);
            Host.fail(err, msg => core.setStatus(core.tr('msg_err', core.lt('err')) + msg, true));
        }
    }

    function feedback(id, key, fallback, detail) {
        const node = document.getElementById(id);
        if (node) node.textContent = core.tr(key, fallback) + (detail ? ' ' + detail : '');
    }

    async function onExportSettings() {
        const id = 'vm-backup-status';
        try {
            const result = await Host.call('exportSettings');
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
            const result = await Host.call('importSettings');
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
            const result = await Host.call('exportDiagnostics');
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

    VoltViewLifecycle.register('settings-preferences-tools', {
        matches: route => route.view === 'settings',
        init,
        activate: syncPreferences,
        deactivate() {},
        dispose,
    });
})();

/** Game/heavy application detection module. */
(function () {
    const factories = window.VoltPowerFeatureFactories = window.VoltPowerFeatureFactories || {};
    factories.detection = function (core) {
        let settings = null;
        let heavyAppWired = false;
        let heavyAppStatus = null;
        let initialized = false;
        let statusLoaded = false;
        let statusRevision = 0;
        let preferenceRead = 0;
        let recheckAfterSave = false;
    const disposers = [];
    function listen(target, type, handler, options) {
        target.addEventListener(type, handler, options);
        disposers.push(() => target.removeEventListener(type, handler, options));
    }
    function onHost(name, handler) {
        const unsubscribe = Host.on(name, handler);
        if (typeof unsubscribe === 'function') disposers.push(unsubscribe);
        return unsubscribe;
    }
    function disposeListeners() {
        while (disposers.length) {
            try { disposers.pop()(); } catch (_) {}
        }
    }
    const planIds = core.planIds;
    const tt = core.tt;
    const esc = core.esc;
    const setToggle = core.setToggle;
    const ensurePowerStyles = core.ensurePowerStyles;
    const optionHtml = core.optionHtml;
    const refreshPowerLabels = core.refreshPowerLabels;
    const byId = id => document.getElementById(id);
    const appNameFromPath = core.appNameFromPath;

    function normalizeHeavyAppDetection() {
        if (!settings.heavyAppDetection) {
            settings.heavyAppDetection = {
                enabled: true,
                targetPlan: 'performance',
                useWindowsGpuPreferences: true,
                useGameInstallHeuristics: true,
                useResourceHeuristics: true,
                minWorkingSetMb: 1536
            };
        }

        const cfg = settings.heavyAppDetection;
        if (!planIds.includes(cfg.targetPlan)) cfg.targetPlan = 'performance';
        if (!Number.isFinite(Number(cfg.minWorkingSetMb))) cfg.minWorkingSetMb = 1536;
        cfg.minWorkingSetMb = Math.max(256, Math.min(8192, Number(cfg.minWorkingSetMb)));
        if (!cfg.useWindowsGpuPreferences && !cfg.useGameInstallHeuristics && !cfg.useResourceHeuristics) {
            cfg.useWindowsGpuPreferences = true;
        }
        cfg.alwaysGamePaths = normalizeUserPathList(cfg.alwaysGamePaths);
        cfg.neverGamePaths = normalizeUserPathList(cfg.neverGamePaths);
        cfg.priorityApplicationPaths = normalizeUserPathList(cfg.priorityApplicationPaths);
        return cfg;
    }

    // Same rules as SettingsService.NormalizeUserPathList: no blanks, case-insensitive
    // dedupe, hard cap so a runaway list cannot slow every classification down.

    function normalizeUserPathList(list) {
        if (!Array.isArray(list)) return [];
        const seen = new Set();
        return list.reduce((out, entry) => {
            const path = String(entry == null ? '' : entry).trim().replace(/^"+|"+$/g, '');
            const key = path.toLowerCase();
            if (path && !seen.has(key) && out.length < 200) {
                seen.add(key);
                out.push(path);
            }
            return out;
        }, []);
    }

    function samePath(a, b) {
        return String(a || '').toLowerCase() === String(b || '').toLowerCase();
    }

    function rulesGroup(list, icon) {
        return `<section class="gaming-rules-group" aria-labelledby="heavy-rules-${list}-title">
            <div class="gaming-rules-heading"><span class="material-symbols-outlined" aria-hidden="true">${icon}</span>
            <div><h4 class="text-body-md text-on-surface" id="heavy-rules-${list}-title"></h4>
            <p class="text-label-sm text-on-surface-variant" id="heavy-rules-${list}-sub"></p></div>
            <button type="button" class="btn-ghost heavy-rules-add" data-list="${list}" aria-labelledby="heavy-rules-${list}-add heavy-rules-${list}-title">
            <span class="material-symbols-outlined" aria-hidden="true">add</span><span id="heavy-rules-${list}-add"></span></button></div>
            <div class="heavy-rules-list" id="heavy-rules-${list}-list"></div></section>`;
    }

    function updateLabels() {
        refreshPowerLabels();
        [['heavy-settings-heading', 'heavySettingsTitle'], ['heavy-rules-heading', 'heavyAppRulesTitle'],
            ['heavy-results-heading', 'heavyResultsTitle']].forEach(([id, key]) => {
            if (byId(id)) byId(id).textContent = tt(key);
        });
    }

    function mountHeavyAppUi() {
        // Never replace #vm-automation-gaming: Dashboard and Find both retain the relocated manual control.
        const fallback = byId('heavy-app-mount');
        const main = byId('vm-automation-detection') || fallback;
        const settingsSlot = byId('vm-gaming-detection-settings') || fallback;
        const rulesSlot = byId('vm-gaming-app-rules') || fallback;
        if (!main || !settingsSlot || !rulesSlot) return;
        const existing = byId('heavy-app-detection-panel');
        if (existing) {
            [[existing, main], [byId('heavy-settings'), settingsSlot], [byId('heavy-rules'), rulesSlot]].forEach(([node, slot]) => {
                if (node && node.parentElement !== slot) slot.appendChild(node);
            });
            return;
        }
        ensurePowerStyles();
        main.insertAdjacentHTML('beforeend', `<div class="gaming-primary" id="heavy-app-detection-panel">
            ${optionHtml('heavy-main', 'heavyToggle', 'heavyToggleSub', 'bolt', true, true)}
            <div class="gaming-reading"><div class="gaming-status" id="heavy-app-state-badge" data-active="false">
            <span id="heavy-app-state-label"></span><span class="gaming-count"><span id="heavy-app-detected-label"></span>: <span id="heavy-app-count">–</span></span></div>
            <button type="button" class="btn-ghost gaming-refresh" id="btn-heavy-app-refresh"><span class="material-symbols-outlined" aria-hidden="true">refresh</span><span id="heavy-app-refresh-label"></span></button></div>
            <p id="heavy-app-error" class="gaming-error" role="alert"></p></div>`);
        settingsSlot.insertAdjacentHTML('beforeend', `<details id="heavy-settings" class="gaming-disclosure">
            <summary><span class="material-symbols-outlined" aria-hidden="true">tune</span><span id="heavy-settings-heading"></span></summary>
            <div class="gaming-details-body"><div class="heavy-app-option gaming-field"><div>
            <label for="heavy-app-target-plan" class="text-body-md text-on-surface" id="heavy-app-target-title"></label>
            <p class="text-label-sm text-on-surface-variant" id="heavy-app-target-sub"></p></div>
            <select id="heavy-app-target-plan" aria-describedby="heavy-app-target-sub" class="adv-select">
            <option value="performance" id="heavy-plan-performance"></option><option value="balanced" id="heavy-plan-balanced"></option>
            <option value="powerSaver" id="heavy-plan-powerSaver"></option></select></div>
            ${optionHtml('heavy-windows', 'heavyWindows', 'heavyWindowsSub', 'display_settings', true, true)}
            ${optionHtml('heavy-gamepaths', 'heavyGamePaths', 'heavyGamePathsSub', 'folder_special', true, true)}
            ${optionHtml('heavy-resources', 'heavyResources', 'heavyResourcesSub', 'memory', true, true)}
            <p id="heavy-settings-error" class="gaming-error" role="alert"></p>
            <div class="gaming-results-heading"><h4 class="text-body-md text-on-surface" id="heavy-results-heading"></h4>
            <time id="heavy-last-scan" class="text-label-sm text-on-surface-variant"></time></div>
            <div class="heavy-app-list" id="heavy-app-list"></div></div></details>`);
        rulesSlot.insertAdjacentHTML('beforeend', `<details id="heavy-rules" class="gaming-disclosure">
            <summary><span class="material-symbols-outlined" aria-hidden="true">rule</span><span id="heavy-rules-heading"></span></summary>
            <div class="gaming-details-body"><p id="heavy-rules-error" class="gaming-error" role="alert"></p>
            ${rulesGroup('always', 'sports_esports')}${rulesGroup('priority', 'workspace_premium')}${rulesGroup('never', 'block')}</div></details>`);
        updateLabels();
    }

    function syncHeavyAppUi() {
        const cfg = normalizeHeavyAppDetection();
        setToggle(document.getElementById('toggle-heavy-main'), cfg.enabled);
        setToggle(document.getElementById('toggle-heavy-windows'), cfg.useWindowsGpuPreferences);
        setToggle(document.getElementById('toggle-heavy-gamepaths'), cfg.useGameInstallHeuristics);
        setToggle(document.getElementById('toggle-heavy-resources'), cfg.useResourceHeuristics);
        const select = document.getElementById('heavy-app-target-plan');
        if (select) select.value = cfg.targetPlan;
        renderHeavyAppRules();
    }

    function attr(value) { return esc(value).replace(/"/g, '&quot;'); }

    function renderHeavyAppStatus(status) {
        const badge = byId('heavy-app-state-badge'), label = byId('heavy-app-state-label');
        const count = byId('heavy-app-count'), list = byId('heavy-app-list'), stamp = byId('heavy-last-scan');
        if (!badge || !label || !count || !list) return;

        const known = typeof status?.active === 'boolean';
        badge.dataset.active = String(known && status.active);
        // A protected priority app doesn't request a power plan. Even a plan request is not proof
        // that it won the native priority chain, so never report an applied plan here.
        if (!known) label.textContent = tt('heavyStatusUnknown');
        else if (status.planSwitchActive && planIds.includes(status.targetPlan)) {
            label.textContent = tt('heavyStatusRequest').replace('{plan}', tt('plan_' + status.targetPlan));
        } else if (status.active && status.explicitPriorityActive) label.textContent = tt('heavyStatusPriority');
        else if (status.active) label.textContent = tt('statusActive');
        else label.textContent = tt(status.enabled === false ? 'statusDisabled' : 'statusIdle');
        count.textContent = Number.isFinite(status?.detectedCount) ? String(status.detectedCount) : '–';
        const date = status?.lastScanUtc ? new Date(status.lastScanUtc) : null;
        if (stamp) {
            stamp.textContent = date && Number.isFinite(date.getTime()) ? tt('heavyLastScan').replace('{time}',
                date.toLocaleString(window.I18n?.getLang?.(), {dateStyle:'short', timeStyle:'short'})) : '';
            if (stamp.textContent) stamp.dateTime = date.toISOString(); else stamp.removeAttribute('datetime');
        }
        const apps = Array.isArray(status?.activeProcesses) ? status.activeProcesses : [];
        if (!apps.length) {
            list.textContent = known ? tt('noneDetected') : tt('heavyStatusUnknown');
            return;
        }

        list.innerHTML = apps.map(app => {
            const isGame = app.kind === 'game';
            const isPriority = app.kind === 'priorityApp';
            const level = String(app.confidenceLevel || '');
            const chip = isPriority ? tt('kindPriorityApp') : !isGame ? tt('kindHeavyApp')
                : (level === 'confirmed' || level === 'probable') ? tt('level_' + level) : tt('kindGame');
            const translated = tt('reason_' + app.reason);
            const reason = translated === 'reason_' + app.reason ? String(app.reason || '') : translated;
            const mb = Number.isFinite(Number(app.workingSetMb)) ? ' · ' + Number(app.workingSetMb) + ' MB' : '';
            // Evidence codes stay raw: they are diagnostics, not copy, and they must match
            // what the detection log reports.
            const codes = Array.isArray(app.evidence) ? app.evidence.map(e => e.code).join(', ') : '';
            const hint = tt('heavyScore') + ' ' + (Number(app.confidenceScore) || 0) + '/100' + (codes ? ' · ' + codes : '');
            return '<div class="heavy-app-row" title="' + attr(hint) + '">' +
                '<div class="flex items-center justify-between gap-sm">' +
                '<span class="flex items-center gap-xs min-w-0">' +
                '<span class="material-symbols-outlined text-secondary-container text-[16px]">' + (isGame ? 'sports_esports' : 'memory') + '</span>' +
                '<span class="text-body-md text-on-surface">' + esc(app.name || 'App') + '</span></span>' +
                '<span class="heavy-app-chip" data-level="' + attr(isGame ? level : 'heavyApp') + '">' + esc(chip) + '</span></div>' +
                '<span class="heavy-app-path" title="' + attr(app.path || '') + '">' + esc(app.path || '') + '</span>' +
                '<span class="heavy-app-meta">' + esc(reason + mb) + '</span></div>';
        }).join('');
    }

    function renderHeavyAppRules() {
        if (!settings) return;
        const cfg = normalizeHeavyAppDetection();

        [['always', cfg.alwaysGamePaths], ['priority', cfg.priorityApplicationPaths], ['never', cfg.neverGamePaths]].forEach(([name, paths]) => {
            const list = document.getElementById('heavy-rules-' + name + '-list');
            if (!list) return;

            if (!paths.length) {
                list.innerHTML = '<p class="text-label-sm text-on-surface-variant opacity-70 py-2">' + esc(tt('heavyRulesEmpty')) + '</p>';
                return;
            }

            list.innerHTML = paths.map(path =>
                '<div class="heavy-rule-row"><div class="min-w-0 flex-1">' +
                '<span class="text-label-md text-on-surface block">' + esc(appNameFromPath(path)) + '</span>' +
                '<span class="heavy-app-path" title="' + attr(path) + '">' + esc(path) + '</span></div>' +
                '<button class="app-profile-icon-btn heavy-rules-remove" data-list="' + name + '" data-path="' + attr(path) + '" type="button" aria-label="' + attr(tt('heavyRulesRemove') + ': ' + path) + '" title="' + attr(tt('heavyRulesRemove')) + '">' +
                '<span class="material-symbols-outlined text-[18px]" aria-hidden="true">delete</span></button></div>').join('');
        });
    }

    function renderPlanConflictToast(data) {
        if (!data || data.shouldNotifyUser === false) return;

        const previous = document.getElementById('power-plan-conflict-toast');
        if (previous) previous.remove();

        const suspects = Array.isArray(data.suspects) ? data.suspects : [];
        const suspect = suspects[0];
        const confidence = String((suspect && suspect.confidence) || '').toLowerCase();
        const processLine = suspect
            ? (confidence === 'known' ? tt('planConflictKnown') : tt('planConflictProbable')) + ': ' + (suspect.name || 'App')
            : tt('planConflictExternal');
        const expected = tt('plan_' + data.expectedPlan) || data.expectedPlan || '';

        const toast = document.createElement('div');
        toast.id = 'power-plan-conflict-toast';
        toast.innerHTML =
            '<span class="material-symbols-outlined text-secondary-container plan-conflict-toast__icon">admin_panel_settings</span>' +
            '<div class="plan-conflict-toast__body">' +
            '<strong class="plan-conflict-toast__title">' + esc(tt('planConflictTitle')) + '</strong>' +
            '<span class="plan-conflict-toast__line">' + esc(processLine) + '</span>' +
            '<span class="plan-conflict-toast__expected">' + esc(tt('planConflictExpected')) + ': ' + esc(expected) + '</span>' +
            '</div>' +
            '<button type="button" class="plan-conflict-toast__close" aria-label="close">x</button>';
        toast.querySelector('button')?.addEventListener('click', () => toast.remove());
        document.body.appendChild(toast);
        setTimeout(() => { if (toast.parentElement) toast.remove(); }, 12000);
    }

    // A concurrent save from a different tab may already have persisted this preference.
    // Read back just our branch; never replay a rejected save or replace another tab's edits.
    async function readBackPreference() {
        const stamp = ++preferenceRead;
        try {
            const result = await Host.call('getSettings');
            if (stamp === preferenceRead && result?.settings?.heavyAppDetection) {
                settings.heavyAppDetection = result.settings.heavyAppDetection;
                syncHeavyAppUi();
            }
        } catch (err) { console.warn('Cannot verify heavy-app settings after a failed save', err); }
    }

    function updateHeavySetting(update, errorId = 'heavy-app-error') {
        return core.runGamingEdit(async () => {
            ++preferenceRead;
            recheckAfterSave = false;
            const previous = structuredClone(normalizeHeavyAppDetection());
            const error = byId(errorId);
            if (error) error.textContent = '';
            update(settings.heavyAppDetection);
            syncHeavyAppUi(); // normalizes the last enabled criterion as on the native side
            try {
                await core.saveNow();
            } catch (err) {
                settings.heavyAppDetection = previous;
                syncHeavyAppUi();
                Host.fail(err, msg => { if (error) error.textContent = msg; });
                recheckAfterSave = true;
                await readBackPreference();
            }
        });
    }

    function wireHeavyAppUi() {
        if (heavyAppWired) return;

        listen(document, 'click', async (e) => {
            const pref = e.target.closest('#pref-heavy-main,#pref-heavy-windows,#pref-heavy-gamepaths,#pref-heavy-resources');
            if (pref && settings) {
                updateHeavySetting(cfg => {
                    if (pref.id === 'pref-heavy-main') cfg.enabled = !cfg.enabled;
                    if (pref.id === 'pref-heavy-windows') cfg.useWindowsGpuPreferences = !cfg.useWindowsGpuPreferences;
                    if (pref.id === 'pref-heavy-gamepaths') cfg.useGameInstallHeuristics = !cfg.useGameInstallHeuristics;
                    if (pref.id === 'pref-heavy-resources') cfg.useResourceHeuristics = !cfg.useResourceHeuristics;
                }, pref.id === 'pref-heavy-main' ? 'heavy-app-error' : 'heavy-settings-error');
                return;
            }

            const addRule = e.target.closest('.heavy-rules-add');
            if (addRule && settings) {
                addRule.disabled = true;
                try {
                    const res = await Host.call('pickAppPowerProfileExecutable');
                    if (!res || !res.path) return;
                    const path = String(res.path).trim();
                    if (!path) return;
                    await updateHeavySetting(cfg => {
                        // A path can only sit in one list: adding it here removes it from the other.
                        cfg.alwaysGamePaths = cfg.alwaysGamePaths.filter(p => !samePath(p, path));
                        cfg.neverGamePaths = cfg.neverGamePaths.filter(p => !samePath(p, path));
                        cfg.priorityApplicationPaths = cfg.priorityApplicationPaths.filter(p => !samePath(p, path));
                        const target = addRule.dataset.list === 'never'
                            ? cfg.neverGamePaths
                            : addRule.dataset.list === 'priority' ? cfg.priorityApplicationPaths : cfg.alwaysGamePaths;
                        target.push(path);
                    }, 'heavy-rules-error');
                } catch (err) {
                    const label = byId('heavy-rules-error');
                    Host.fail(err, (msg) => {
                        if (label) label.textContent = msg;
                    });
                } finally {
                    addRule.disabled = false;
                }
                return;
            }

            const removeRule = e.target.closest('.heavy-rules-remove');
            if (removeRule && settings) {
                const path = removeRule.dataset.path;
                const which = removeRule.dataset.list;
                updateHeavySetting(cfg => {
                    if (which === 'never') cfg.neverGamePaths = cfg.neverGamePaths.filter(p => !samePath(p, path));
                    else if (which === 'priority') cfg.priorityApplicationPaths = cfg.priorityApplicationPaths.filter(p => !samePath(p, path));
                    else cfg.alwaysGamePaths = cfg.alwaysGamePaths.filter(p => !samePath(p, path));
                }, 'heavy-rules-error');
                document.querySelector('.heavy-rules-add[data-list="' + which + '"]')?.focus({ preventScroll: true });
                return;
            }

            const refresh = e.target.closest('#btn-heavy-app-refresh');
            if (refresh) {
                refresh.disabled = true;
                const revision = ++statusRevision;
                const error = byId('heavy-app-error');
                if (error) error.textContent = '';
                try {
                    const value = await Host.call('refreshHeavyAppDetection');
                    if (revision === statusRevision) { heavyAppStatus = value; renderHeavyAppStatus(value); }
                } catch (err) {
                    Host.fail(err, msg => { if (error) error.textContent = msg; });
                } finally {
                    refresh.disabled = false;
                }
            }
        });

        listen(document, 'change', (e) => {
            if (!settings || e.target?.id !== 'heavy-app-target-plan') return;
            const value = planIds.includes(e.target.value) ? e.target.value : 'performance';
            updateHeavySetting(cfg => { cfg.targetPlan = value; }, 'heavy-settings-error');
        });

        onHost('heavyAppActivityChanged', (status) => {
            ++statusRevision;
            heavyAppStatus = status;
            renderHeavyAppStatus(status);
        });
        onHost('powerPlanConflictDetected', renderPlanConflictToast);
        heavyAppWired = true;
    }


        function refreshStatus() {
            if (!settings || !Host.available) return Promise.resolve();
            const revision = ++statusRevision;
            return Host.call('getHeavyAppStatus').then(status => {
                if (revision !== statusRevision) return;
                heavyAppStatus = status;
                renderHeavyAppStatus(status);
            }).catch(err => { statusLoaded = false; console.error('getHeavyAppStatus failed', err); });
        }
        function setup() {
            if (!settings) return;
            mountHeavyAppUi();
            wireHeavyAppUi();
            syncHeavyAppUi();
            renderHeavyAppStatus(heavyAppStatus);
            if (!statusLoaded) { statusLoaded = true; refreshStatus(); }
        }
        const descriptor = {
            matches(route) {
                return (route.view === 'power' && route.subviews.power === 'games') ||
                    (route.view === 'automations' && route.subviews.automations === 'gaming');
            },
            init() { initialized = true; setup(); },
            activate: setup,
            deactivate() {},
            dispose() { disposeListeners(); heavyAppWired = false; }
        };
        core.lifecycle.register('heavy-app-detection', descriptor);
        return {
            load(nextSettings) { settings = nextSettings; if (initialized) setup(); },
            languageChanged() { if (initialized) { updateLabels(); renderHeavyAppStatus(heavyAppStatus); renderHeavyAppRules(); } },
            refreshAfterSave() {
                const read = refreshStatus();
                if (!recheckAfterSave) return read;
                recheckAfterSave = false;
                return Promise.all([read, readBackPreference()]);
            },
            descriptor,
        };
    };
})();

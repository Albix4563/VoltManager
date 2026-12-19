/** App power profiles module. */
(function () {
    const factories = window.VoltPowerFeatureFactories = window.VoltPowerFeatureFactories || {};
    factories.appProfiles = function (core) {
        let settings = null;
        let appProfileWired = false;
        let appProfileStatus = null;
        let initialized = false;
        let statusLoaded = false;
        let statusRevision = 0;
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
    const setToggle = core.setToggle;
    const ensurePowerStyles = core.ensurePowerStyles;
    const optionHtml = core.optionHtml;
    const refreshPowerLabels = core.refreshPowerLabels;
    const scheduleSave = core.scheduleSave;
    const appNameFromPath = core.appNameFromPath;

    function normalizeAppPowerProfiles() {
        if (!settings.appPowerProfiles) {
            settings.appPowerProfiles = {
                enabled: true,
                rules: []
            };
        }

        const cfg = settings.appPowerProfiles;
        cfg.enabled = cfg.enabled !== false;
        if (!Array.isArray(cfg.rules)) cfg.rules = [];
        const seen = new Set();
        cfg.rules = cfg.rules.filter(rule => {
            if (!rule || !rule.path) return false;
            rule.path = String(rule.path).trim().replace(/^"+|"+$/g, '');
            const key = rule.path.toLowerCase();
            if (!key || seen.has(key)) return false;
            seen.add(key);
            if (!rule.id) rule.id = (window.crypto && crypto.randomUUID) ? crypto.randomUUID() : String(Date.now() + Math.random());
            if (!rule.name) rule.name = appNameFromPath(rule.path);
            if (!planIds.includes(rule.targetPlan)) rule.targetPlan = 'performance';
            rule.enabled = rule.enabled !== false;
            rule.keepAwake = rule.keepAwake === true;
            return true;
        });
        return cfg;
    }

    function planPriority(plan) {
        return { performance: 3, balanced: 2, powerSaver: 1 }[plan] || 0;
    }

    function mountAppPowerProfileUi() {
        const mount = document.getElementById('vm-automation-profiles') || document.getElementById('app-power-profile-mount');
        const existing = document.getElementById('app-power-profile-panel');
        if (existing) {
            if (mount && existing.parentElement !== mount) mount.appendChild(existing);
            return;
        }
        ensurePowerStyles();
        if (!mount) return;

        mount.innerHTML =
            '<div class="app-profile-panel app-profile-panel-inner rounded-xl p-lg" id="app-power-profile-panel">' +
            '<div class="vm-profile-header flex flex-col sm:flex-row sm:items-start justify-between gap-md mb-lg relative z-10">' +
            '<div><p class="text-body-md text-on-surface-variant max-w-2xl" id="app-profile-sub"></p>' +
            '<div class="mt-sm flex items-center gap-sm"><span class="heavy-app-badge" id="app-profile-state-badge" data-active="false">' +
            '<span aria-hidden="true" class="material-symbols-outlined text-[16px]">radio_button_checked</span>' +
            '<span id="app-profile-state-label"></span></span>' +
            '<span class="text-label-md text-on-surface-variant"><span id="app-profile-count">0</span> <span id="app-profile-detected-label"></span></span></div></div>' +
            '<button class="btn-primary rounded-lg py-2 px-4 text-label-md flex items-center gap-xs whitespace-nowrap" id="btn-app-profile-add" type="button">' +
            '<span aria-hidden="true" class="material-symbols-outlined text-[18px]">add</span><span id="app-profile-add-label"></span></button></div>' +
            '<div class="space-y-sm mb-md relative z-10">' +
            optionHtml('app-profile-main', 'appProfileToggle', 'appProfileToggleSub', 'app_shortcut', true, true) +
            '</div>' +
            '<div class="app-profile-list" id="app-profile-list"></div></div>';
        refreshPowerLabels();
    }

    function syncAppPowerProfileUi() {
        setToggle(document.getElementById('toggle-app-profile-main'), normalizeAppPowerProfiles().enabled);
        renderAppPowerProfiles();
        renderAppPowerProfileStatus(appProfileStatus);
    }

    function renderAppPowerProfileStatus(status) {
        const cfg = settings ? normalizeAppPowerProfiles() : { enabled: true };
        const badge = document.getElementById('app-profile-state-badge');
        const label = document.getElementById('app-profile-state-label');
        const count = document.getElementById('app-profile-count');
        if (!badge || !label || !count) return;

        const active = !!(status && status.active && cfg.enabled);
        badge.dataset.active = active ? 'true' : 'false';
        label.textContent = !cfg.enabled ? tt('appProfileStatusDisabled') : (active ? tt('appProfileStatusActive') : tt('appProfileStatusIdle'));
        count.textContent = status && typeof status.detectedCount === 'number' ? String(status.detectedCount) : '0';
    }

    function createProfileRow(id) {
        const row = document.createElement('div');
        row.className = 'app-profile-row';
        row.dataset.ruleId = id;
        row.innerHTML = `
            <div class="min-w-0"><div class="flex items-center gap-xs">
              <span class="app-profile-icon material-symbols-outlined text-secondary-container text-[18px]" aria-hidden="true"></span>
              <span class="app-profile-name text-body-md text-on-surface truncate"></span>
              <span class="text-label-sm app-profile-missing" hidden></span>
            </div><span class="app-profile-path"></span></div>
            <select class="app-profile-plan bg-surface-container-low/50 text-secondary-container font-medium border border-white/10 rounded-lg py-2 px-3 text-body-md focus:outline-none focus:border-secondary-container">
              <option value="performance"></option><option value="balanced"></option><option value="powerSaver"></option>
            </select>
            <button type="button" class="app-profile-icon-btn app-profile-keep-awake"><span class="material-symbols-outlined text-[20px]" aria-hidden="true"></span></button>
            <button type="button" class="app-profile-icon-btn app-profile-toggle-rule"><span class="material-symbols-outlined text-[20px]" aria-hidden="true"></span></button>
            <button type="button" class="app-profile-icon-btn app-profile-remove-rule"><span class="material-symbols-outlined text-[20px]" aria-hidden="true">delete</span></button>`;
        row.querySelectorAll('button,select').forEach(el => { el.dataset.ruleId = id; });
        return row;
    }

    function syncProfileRow(row, rule, active) {
        const name = rule.name || appNameFromPath(rule.path);
        row.querySelector('.app-profile-icon').textContent = active ? 'bolt' : 'app_shortcut';
        row.querySelector('.app-profile-name').textContent = name;
        const path = row.querySelector('.app-profile-path');
        path.textContent = path.title = rule.path;
        const missing = row.querySelector('.app-profile-missing');
        missing.hidden = rule.fileExists !== false;
        missing.textContent = tt('appProfileMissing');

        const select = row.querySelector('select');
        const keep = row.querySelector('.app-profile-keep-awake');
        const toggle = row.querySelector('.app-profile-toggle-rule');
        const remove = row.querySelector('.app-profile-remove-rule');
        for (const [el, key] of [[select, 'appProfilePlan'], [keep, 'appProfileKeepAwake'],
                                 [toggle, 'appProfileEnabled'], [remove, 'appProfileRemove']]) {
            el.title = tt(key) + ': ' + name;
            el.setAttribute('aria-label', el.title);
        }
        for (const option of select.options) {
            const label = tt('plan_' + option.value);
            if (option.textContent !== label) option.textContent = label;
        }
        if (select.value !== rule.targetPlan) select.value = rule.targetPlan;
        keep.classList.toggle('text-secondary-container', rule.keepAwake);
        keep.setAttribute('aria-pressed', String(rule.keepAwake));
        keep.firstElementChild.textContent = rule.keepAwake ? 'lock_clock' : 'bedtime';
        toggle.setAttribute('aria-pressed', String(rule.enabled));
        toggle.firstElementChild.textContent = rule.enabled ? 'toggle_on' : 'toggle_off';
    }

    function renderAppPowerProfiles() {
        if (!settings) return;
        const list = document.getElementById('app-profile-list');
        if (!list) return;
        const cfg = normalizeAppPowerProfiles();
        setToggle(document.getElementById('toggle-app-profile-main'), cfg.enabled);
        const activeIds = new Set((Array.isArray(appProfileStatus?.activeProfiles) ? appProfileStatus.activeProfiles : []).map(p => p.ruleId));
        const rules = cfg.rules.slice().sort((a, b) => Number(activeIds.has(b.id)) - Number(activeIds.has(a.id))
            || planPriority(b.targetPlan) - planPriority(a.targetPlan) || a.name.localeCompare(b.name));

        const oldRows = [...list.querySelectorAll('.app-profile-row')];
        const focused = document.activeElement;
        const focusRow = oldRows.findIndex(row => row.contains(focused));
        const controlIndex = focusRow < 0 ? -1 : [...oldRows[focusRow].querySelectorAll('select,button')].indexOf(focused);
        const byId = new Map(oldRows.map(row => [row.dataset.ruleId, row]));
        if (!rules.length) {
            list.replaceChildren();
            const empty = document.createElement('p');
            empty.className = 'text-label-md text-on-surface-variant opacity-70 py-3';
            empty.textContent = tt('appProfileEmpty');
            list.appendChild(empty);
        } else {
            if (!oldRows.length) list.replaceChildren();
            rules.forEach((rule, index) => {
                const row = byId.get(rule.id) || createProfileRow(rule.id);
                byId.delete(rule.id);
                syncProfileRow(row, rule, activeIds.has(rule.id));
                const atIndex = list.children[index] || null;
                if (row !== atIndex) list.insertBefore(row, atIndex);
            });
            byId.forEach(row => row.remove());
        }
        // Keep the native control alive during refreshes. If sorting moved a
        // focused row or its rule was removed, return to that control or its peer.
        if (controlIndex >= 0 && document.activeElement !== focused) {
            const nextRow = rules.length ? list.children[Math.min(focusRow, rules.length - 1)] : null;
            const next = focused.isConnected ? focused : nextRow?.querySelectorAll('select,button')[controlIndex];
            (next || document.getElementById('btn-app-profile-add'))?.focus({ preventScroll: true });
        }
    }

    function updateAppPowerProfiles(update) {
        const cfg = normalizeAppPowerProfiles();
        update(cfg);
        syncAppPowerProfileUi();
        scheduleSave();
    }

    function wireAppPowerProfileUi() {
        if (appProfileWired) return;

        listen(document, 'click', async (e) => {
            const main = e.target.closest('#pref-app-profile-main');
            if (main && settings) {
                updateAppPowerProfiles(cfg => { cfg.enabled = !cfg.enabled; });
                return;
            }

            const add = e.target.closest('#btn-app-profile-add');
            if (add && settings) {
                add.disabled = true;
                try {
                    const res = await Host.call('pickAppPowerProfileExecutable');
                    if (!res || !res.path) return;
                    const cfg = normalizeAppPowerProfiles();
                    const path = String(res.path).trim();
                    if (cfg.rules.some(r => r.path.toLowerCase() === path.toLowerCase())) return;
                    const id = (window.crypto && crypto.randomUUID) ? crypto.randomUUID() : String(Date.now() + Math.random());
                    cfg.rules.push({
                        id,
                        enabled: true,
                        name: appNameFromPath(path),
                        path,
                        targetPlan: 'performance',
                        keepAwake: false
                    });
                    syncAppPowerProfileUi();
                    scheduleSave();
                } catch (err) {
                    const label = document.getElementById('app-profile-state-label');
                    Host.fail(err, (msg) => {
                        if (label) label.textContent = msg;
                    });
                } finally {
                    add.disabled = false;
                }
                return;
            }

            const toggle = e.target.closest('.app-profile-toggle-rule');
            if (toggle && settings) {
                const id = toggle.dataset.ruleId;
                updateAppPowerProfiles(cfg => {
                    const rule = cfg.rules.find(r => r.id === id);
                    if (rule) rule.enabled = !rule.enabled;
                });
                return;
            }

            const keepAwake = e.target.closest('.app-profile-keep-awake');
            if (keepAwake && settings) {
                const id = keepAwake.dataset.ruleId;
                updateAppPowerProfiles(cfg => {
                    const rule = cfg.rules.find(r => r.id === id);
                    if (rule) rule.keepAwake = !rule.keepAwake;
                });
                return;
            }

            const remove = e.target.closest('.app-profile-remove-rule');
            if (remove && settings) {
                const id = remove.dataset.ruleId;
                updateAppPowerProfiles(cfg => {
                    cfg.rules = cfg.rules.filter(r => r.id !== id);
                });
            }
        });

        listen(document, 'change', (e) => {
            if (!settings || !e.target?.classList?.contains('app-profile-plan')) return;
            const id = e.target.dataset.ruleId;
            const value = planIds.includes(e.target.value) ? e.target.value : 'performance';
            updateAppPowerProfiles(cfg => {
                const rule = cfg.rules.find(r => r.id === id);
                if (rule) rule.targetPlan = value;
            });
        });

        onHost('appPowerProfileActivityChanged', (status) => {
            ++statusRevision;
            appProfileStatus = status;
            renderAppPowerProfileStatus(status);
            renderAppPowerProfiles();
        });
        appProfileWired = true;
    }


        function refreshStatus() {
            if (!settings || !Host.available) return Promise.resolve();
            const revision = ++statusRevision;
            return Host.call('getAppPowerProfileStatus').then(status => {
                if (revision !== statusRevision) return;
                appProfileStatus = status;
                renderAppPowerProfileStatus(status);
                renderAppPowerProfiles();
            }).catch(err => console.error('getAppPowerProfileStatus failed', err));
        }
        function setup() {
            if (!settings) return;
            mountAppPowerProfileUi();
            wireAppPowerProfileUi();
            syncAppPowerProfileUi();
            if (!statusLoaded) { statusLoaded = true; refreshStatus(); }
        }
        const descriptor = {
            matches(route) {
                return (route.view === 'power' && route.subviews.power === 'apps') ||
                    (route.view === 'automations' && route.subviews.automations === 'profiles');
            },
            init() { initialized = true; setup(); },
            activate: setup,
            deactivate() {},
            dispose() { disposeListeners(); appProfileWired = false; }
        };
        core.lifecycle.register('app-power-profiles', descriptor);
        return {
            load(nextSettings) { settings = nextSettings; if (initialized) setup(); },
            languageChanged() { if (initialized) { refreshPowerLabels(); renderAppPowerProfiles(); renderAppPowerProfileStatus(appProfileStatus); } },
            refreshAfterSave: refreshStatus,
            descriptor,
        };
    };
})();

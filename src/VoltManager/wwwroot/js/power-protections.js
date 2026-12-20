/** Idle power protection. Its two native setters persist settings and return authoritative state. */
(function () {
    const factories = window.VoltPowerFeatureFactories = window.VoltPowerFeatureFactories || {};
    factories.protections = function (core) {
        const { planIds, tt, setToggle, optionHtml, clamp } = core;
        const byId = id => document.getElementById(id);
        const disposers = [];
        let settings, idleState;
        let confirmedDuringEdit = null, recheckAfterSave = false, preferenceRead = 0;
        let initialized = false, wired = false, statusLoaded = false, revision = 0;

        function disposeListeners() {
            while (disposers.length) disposers.pop()();
            wired = false;
        }

        function config() {
            const cfg = settings.idlePowerGuard || (settings.idlePowerGuard = {});
            cfg.enabled = !!cfg.enabled;
            cfg.onlyOnBattery = cfg.onlyOnBattery !== false;
            const minutes = Number(cfg.idleMinutes);
            cfg.idleMinutes = Number.isFinite(minutes) ? Math.max(1, Math.min(120, Math.round(minutes))) : 10;
            if (!planIds.includes(cfg.targetPlan)) cfg.targetPlan = 'powerSaver';
            return cfg;
        }

        function labels() {
            core.refreshPowerLabels();
            const title = byId('idle-settings-heading');
            if (title) title.textContent = tt('idleSettingsTitle');
        }

        function mount() {
            const fallback = byId('idle-power-guard-mount');
            const main = byId('vm-automation-protections') || fallback;
            const settingsSlot = byId('vm-gaming-idle-settings') || fallback;
            if (!main || !settingsSlot) return;
            const existing = byId('idle-power-guard-panel');
            if (existing) {
                if (existing.parentElement !== main) main.appendChild(existing);
                const details = byId('idle-settings');
                if (details && details.parentElement !== settingsSlot) settingsSlot.appendChild(details);
                return;
            }
            main.insertAdjacentHTML('beforeend', `<div class="gaming-primary" id="idle-power-guard-panel">
                ${optionHtml('idle-main', 'idleToggle', 'idleToggleSub', 'hourglass_empty', false, true)}
                <p id="idle-status" class="gaming-reading gaming-idle-reading text-label-sm text-on-surface-variant"></p>
                <p id="idle-error" class="gaming-error" role="alert"></p></div>`);
            settingsSlot.insertAdjacentHTML('beforeend', `<section id="idle-settings" aria-labelledby="idle-settings-heading">
            <h3 class="vm-detail-heading"><span class="material-symbols-outlined" aria-hidden="true">schedule</span><span id="idle-settings-heading"></span></h3>
                <div class="gaming-details-body"><div class="heavy-app-option gaming-field">
                <label for="idle-minutes-input" class="text-body-md text-on-surface" id="idle-min-title"></label>
                <div class="flex items-center gap-xs"><input type="number" min="1" max="120" step="1" id="idle-minutes-input" class="adv-select" />
                <span class="text-label-sm text-on-surface-variant" id="idle-min-unit"></span></div></div>
                <div class="heavy-app-option gaming-field"><label for="idle-target-plan" class="text-body-md text-on-surface" id="idle-target-title"></label>
                <select id="idle-target-plan" class="adv-select"><option value="powerSaver" id="idle-plan-powerSaver"></option>
                <option value="balanced" id="idle-plan-balanced"></option><option value="performance" id="idle-plan-performance"></option></select></div>
                ${optionHtml('idle-battery', 'idleBatteryOnly', 'idleBatteryOnlySub', 'battery_full', true, true)}
                <p id="idle-settings-error" class="gaming-error" role="alert"></p></div></section>`);
            labels();
            core.checkBatteryPresence();
        }

        function statusText(state, cfg) {
            if (!cfg.enabled) return tt('idleBadgeOff');
            if (!state || state.enabled !== cfg.enabled) return tt('heavyStatusUnknown');
            if (state.message === 'disabled') return tt('idleStatusPaused');
            if (state.message === 'manual_override') return tt('idleStatusOverride');
            if (state.message === 'no_input') return tt('idleStatusNoInput');
            if (state.active) {
                const plan = tt('idleStatusPlan').replace('{plan}', tt('plan_' + cfg.targetPlan));
                return state.message === 'active_no_input' ? plan + ' · ' + tt('idleStatusNoInput') : plan;
            }
            if (state.message === 'battery_skip') return tt('idleStatusSkip');
            if (state.message === 'waiting' && Number.isFinite(state.idleSeconds)) {
                const elapsed = (state.idleSeconds / 60).toLocaleString(window.I18n?.getLang?.(), { maximumFractionDigits: 1 });
                return tt('idleStatusWaiting').replace('{idle}', elapsed).replace('{need}', String(cfg.idleMinutes));
            }
            return tt('idleBadgeIdle');
        }

        function sync(forceInput = false) {
            const cfg = confirmedDuringEdit || config();
            setToggle(byId('toggle-idle-main'), cfg.enabled);
            setToggle(byId('toggle-idle-battery'), cfg.onlyOnBattery);
            const minutes = byId('idle-minutes-input'), plan = byId('idle-target-plan'), status = byId('idle-status');
            if (minutes && (forceInput || document.activeElement !== minutes)) minutes.value = String(cfg.idleMinutes);
            if (plan) plan.value = cfg.targetPlan;
            if (status) { status.textContent = statusText(idleState, cfg); status.dataset.active = String(!!idleState?.active); }
        }

        function acceptState(state) {
            if (!settings || !state) return;
            idleState = state;
            const cfg = config();
            if (typeof state.enabled === 'boolean') cfg.enabled = state.enabled;
            if (typeof state.onlyOnBattery === 'boolean') cfg.onlyOnBattery = state.onlyOnBattery;
            if (Number.isFinite(state.idleMinutes)) cfg.idleMinutes = state.idleMinutes;
            if (planIds.includes(state.targetPlan)) cfg.targetPlan = state.targetPlan;
            sync();
        }

        async function readBackPreference() {
            const stamp = ++preferenceRead;
            try {
                const result = await Host.call('getSettings');
                if (stamp === preferenceRead && result?.settings?.idlePowerGuard) {
                    settings.idlePowerGuard = result.settings.idlePowerGuard;
                    sync(true);
                }
            } catch (err) { console.warn('Cannot verify idle settings after a failed edit', err); }
        }

        function edit(method, payloadFor, errorId) {
            return core.runGamingEdit(async () => {
                ++preferenceRead;
                recheckAfterSave = false;
                const stamp = ++revision;
                const error = byId(errorId);
                if (error) error.textContent = '';
                const previous = {...config()};
                const payload = payloadFor(previous);
                // Preserve 517's pending preference in the legacy full-document writer. Otherwise
                // a CPU-tab save sent now can undo a successful native command when it lands later.
                // The switch/status still display confirmed values until an event or reply arrives.
                confirmedDuringEdit = previous;
                Object.assign(config(), payload);
                try {
                    const state = await Host.call(method, payload);
                    confirmedDuringEdit = null;
                    if (stamp === revision) acceptState(state);
                } catch (err) {
                    confirmedDuringEdit = null;
                    if (stamp === revision) Object.assign(config(), previous);
                    sync(true);
                    Host.fail(err, msg => { if (error) error.textContent = msg; });
                    // A concurrent full settings write may succeed independently of this rejection.
                    // Do not compensate by sending another write over the user's other changes.
                    recheckAfterSave = true;
                    await readBackPreference();
                }
            });
        }

        function wire() {
            if (wired) return;
            const click = event => {
                if (!settings) return;
                if (event.target.closest('#pref-idle-main')) {
                    edit('setIdlePowerGuardEnabled', cfg => ({enabled: !cfg.enabled}), 'idle-error');
                } else if (event.target.closest('#pref-idle-battery')) {
                    edit('setIdlePowerGuardSettings', cfg => ({...cfg, onlyOnBattery: !cfg.onlyOnBattery}), 'idle-settings-error');
                }
            };
            const change = ({target}) => {
                if (!settings) return;
                if (target.id === 'idle-minutes-input') {
                    const minutes = Math.round(clamp(target.value, 1, 120, 10));
                    target.value = String(minutes);
                    edit('setIdlePowerGuardSettings', cfg => ({...cfg, idleMinutes: minutes}), 'idle-settings-error');
                } else if (target.id === 'idle-target-plan') {
                    const value = planIds.includes(target.value) ? target.value : 'powerSaver';
                    edit('setIdlePowerGuardSettings', cfg => ({...cfg, targetPlan: value}), 'idle-settings-error');
                }
            };
            document.addEventListener('click', click);
            document.addEventListener('change', change);
            disposers.push(() => document.removeEventListener('click', click), () => document.removeEventListener('change', change));
            const off = Host.on('idlePowerGuardChanged', state => {
                ++revision; ++preferenceRead; confirmedDuringEdit = null; acceptState(state);
            });
            if (typeof off === 'function') disposers.push(off);
            wired = true;
        }

        function setup() {
            if (!settings) return;
            mount(); wire(); sync();
            if (statusLoaded || !Host.available) return;
            statusLoaded = true;
            const stamp = ++revision;
            Host.call('getIdlePowerGuardState').then(state => {
                if (stamp === revision) acceptState(state);
            }).catch(err => { statusLoaded = false; console.error('getIdlePowerGuardState failed', err); });
        }

        const descriptor = {
            matches(route) {
                return (route.view === 'power' && route.subviews.power === 'idle') ||
                    (route.view === 'automations' && route.subviews.automations === 'gaming');
            },
            init() { initialized = true; setup(); }, activate: setup, deactivate() {}, dispose: disposeListeners,
        };
        core.lifecycle.register('power-protections', descriptor);
        return {
            load(nextSettings) { settings = nextSettings; if (initialized) setup(); },
            languageChanged() { if (initialized) { labels(); sync(); } },
            refreshAfterSave() {
                if (!recheckAfterSave) return;
                recheckAfterSave = false;
                return readBackPreference();
            }, descriptor,
        };
    };
})();

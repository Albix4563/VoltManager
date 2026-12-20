/** Manual sleep prevention. Only Windows can confirm whether a power request is applied. */
(function () {
    const factories = window.VoltPowerFeatureFactories = window.VoltPowerFeatureFactories || {};
    factories.keepAwake = function (core) {
        const { tt } = core;
        const byId = id => document.getElementById(id);
        const disposers = [];
        const errors = { toggle: '', max: '', battery: '' };
        let settings = null;
        let state = null;
        let lookup = 'checking';
        let keepAwakeRequestSequence = 0;
        let keepAwakeEventRevision = 0;
        let pending = null;
        let editingMinutes = false;
        let active = false;
        let panel = null;

        function validMinutes(minutes) {
            return Number.isInteger(minutes) && minutes >= 0 && minutes <= 1440;
        }

        // Only confirmed host values drive the switch, runtime status and displayed expiry.
        // Keep the shared cache current for the legacy whole-settings writer, including its timestamp.
        function syncConfirmedSettings() {
            if (!settings || !state) return;
            const cfg = settings.keepAwake || (settings.keepAwake = {});
            cfg.enabled = state.enabled;
            if (typeof state.autoDisableOnBattery === 'boolean') cfg.autoDisableOnBattery = state.autoDisableOnBattery;
            if (validMinutes(state.maxMinutes)) cfg.maxMinutes = state.maxMinutes;
            if (state.lastChangedUtc === null || typeof state.lastChangedUtc === 'string') cfg.lastChangedUtc = state.lastChangedUtc;
        }

        // The generic writer replaces ALL preferences, even while the dedicated setter is in flight.
        // Retain 517's pending write-through so a concurrent save cannot undo a successful command
        // whose echo hasn't arrived. Never use these provisional fields to claim Windows applied it.
        function stageSharedPreference() {
            if (!settings || !pending) return;
            const cfg = settings.keepAwake || (settings.keepAwake = {});
            cfg[pending.field] = pending.value;
            if (pending.field === 'enabled') cfg.lastChangedUtc = pending.provisionalStamp;
        }

        function applyKeepAwakeState(next) {
            if (typeof next?.enabled !== 'boolean' || typeof next.applied !== 'boolean') return false;
            state = next;
            lookup = 'ready';
            syncConfirmedSettings();
            render();
            return true;
        }

        async function refreshKeepAwakeState() {
            if (pending) { render(); return; } // the in-flight command also returns a complete state
            const sequence = ++keepAwakeRequestSequence;
            const revision = keepAwakeEventRevision;
            lookup = 'checking';
            render();
            try {
                const next = await Host.call('getKeepAwakeState');
                if (sequence !== keepAwakeRequestSequence || revision !== keepAwakeEventRevision) return;
                if (applyKeepAwakeState(next)) return;
            } catch (err) {
                if (sequence !== keepAwakeRequestSequence || revision !== keepAwakeEventRevision) return;
                console.warn('getKeepAwakeState failed', err);
            }
            lookup = 'unavailable';
            render();
        }

        function statusText() {
            if (lookup !== 'ready') return tt(lookup === 'checking' ? 'keepStatusChecking' : 'keepStatusUnavailable');
            if (state.applied) {
                if (!state.enabled && state.automationRequested) return tt('keepStatusProfile');
                // The native guard times out the manual request, not the app profile. Use its
                // actual expiry instant rather than a frozen countdown or a second JS timer.
                if (state.enabled && validMinutes(state.maxMinutes) && state.maxMinutes > 0 &&
                    Number.isFinite(state.remainingSeconds) && state.remainingSeconds >= 0) {
                    const end = Date.parse(state.lastChangedUtc) + state.maxMinutes * 60000;
                    if (Number.isFinite(end)) {
                        const time = new Intl.DateTimeFormat(window.I18n?.getLocale?.(), {
                            day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit',
                        }).format(end);
                        return tt('keepStatusActiveTimed').replace('{time}', time);
                    }
                }
                return tt('keepStatusActive');
            }
            if (state.lastAutoDisableReason === 'battery' || state.message === 'auto_off_battery') return tt('keepStatusBattery');
            if (state.lastAutoDisableReason === 'timeout' || state.message === 'auto_off_timeout') return tt('keepStatusTimeout');
            return tt(state.enabled || state.automationRequested ? 'keepStatusNotApplied' : 'keepStatusIdle');
        }

        function text(node, value) {
            if (node.textContent !== value) node.textContent = value;
        }

        function render() {
            if (!active || !panel) return;
            const cfg = state || settings?.keepAwake || {};
            const locked = pending !== null || lookup !== 'ready';
            for (const [part, value] of [['toggle', cfg.enabled], ['battery', cfg.autoDisableOnBattery]]) {
                const button = byId('toggle-keep-awake-' + part);
                core.setToggle(button, value === true);
                button.setAttribute('aria-checked', String(value === true));
                // Keep keyboard focus while the RPC is pending, rather than disabling the focused button.
                button.setAttribute('aria-disabled', String(locked || typeof value !== 'boolean'));
            }
            const input = byId('keep-awake-max-input');
            input.readOnly = locked || !validMinutes(cfg.maxMinutes);
            if (!editingMinutes) input.value = validMinutes(cfg.maxMinutes) ? String(cfg.maxMinutes) : '';
            input.setAttribute('aria-invalid', String(errors.max === 'keepDurationInvalid'));
            const status = byId('keep-awake-status');
            status.dataset.lookup = lookup;
            status.dataset.active = String(lookup === 'ready' && state.applied);
            text(byId('keep-awake-badge-label'), statusText());
            for (const part of Object.keys(errors)) {
                const message = byId('keep-awake-' + part + '-error');
                message.hidden = !errors[part];
                text(message, errors[part] ? tt(errors[part]) : '');
            }
        }

        async function command(part, field, value, call) {
            if (pending || lookup !== 'ready') return;
            const revision = keepAwakeEventRevision;
            pending = { field, value, revision, sharedSave: false,
                provisionalStamp: field === 'enabled' ? new Date().toISOString() : null };
            stageSharedPreference();
            errors[part] = '';
            ++keepAwakeRequestSequence;
            render();
            try {
                const next = await call(value);
                if (revision === keepAwakeEventRevision && !applyKeepAwakeState(next))
                    errors[part] = part === 'toggle' ? 'keepToggleError' : 'keepSafetyError';
            } catch (err) {
                // A refusal is local to this control. Do not lose a newer event or erase the
                // error on the next settings render, language switch or runtime notification.
                errors[part] = part === 'toggle' ? 'keepToggleError' : 'keepSafetyError';
                console.warn('Keep Awake setting failed:', part, err);
            } finally {
                const sharedSave = pending.sharedSave;
                pending = null;
                if (part === 'max') editingMinutes = false;
                if (errors[part]) syncConfirmedSettings(); // no compensating generic write
                if (sharedSave) refreshKeepAwakeState(); // re-read what the full save actually left on disk
                else render();
            }
        }

        function changeMinutes() {
            if (pending || lookup !== 'ready') return;
            const input = byId('keep-awake-max-input');
            const maxMinutes = input.valueAsNumber;
            if (!validMinutes(maxMinutes)) {
                editingMinutes = true;
                errors.max = 'keepDurationInvalid';
                render();
            } else if (maxMinutes === state.maxMinutes) {
                editingMinutes = false;
                errors.max = '';
                render();
            } else {
                command('max', 'maxMinutes', maxMinutes, value => Host.call('setKeepAwakeSafety', { maxMinutes: value }));
            }
        }

        function listen(node, type, fn) {
            node.addEventListener(type, fn);
            disposers.push(() => node.removeEventListener(type, fn));
        }

        function mount() {
            const target = document.getElementById('vm-keep-awake') || document.getElementById('keep-awake-mount');
            if (!target) return;
            if (panel) {
                if (panel.parentElement !== target) target.appendChild(panel);
                return;
            }
            panel = byId('keep-awake-panel');
            if (!panel) {
                target.innerHTML = `<div id="keep-awake-panel">
                    <div class="vm-awake-primary">
                        <label class="vm-awake-row" id="pref-keep-awake-toggle" for="toggle-keep-awake-toggle">
                            <span class="vm-awake-copy"><strong id="keep-awake-toggle-title"></strong><span id="keep-awake-toggle-sub"></span></span>
                            <button type="button" class="mini-toggle" id="toggle-keep-awake-toggle" role="switch" aria-checked="false" aria-labelledby="keep-awake-toggle-title" aria-describedby="keep-awake-toggle-sub keep-awake-toggle-error"><span class="mini-toggle-knob" aria-hidden="true"></span></button>
                        </label>
                        <p id="keep-awake-toggle-error" class="vm-awake-error" role="alert" hidden></p>
                    </div>
                    <div class="vm-awake-rule" id="pref-keep-awake-max">
                        <div class="vm-awake-row">
                            <div class="vm-awake-copy"><label id="keep-awake-max-title" for="keep-awake-max-input"></label><span id="keep-awake-max-sub"></span></div>
                            <span class="vm-awake-number"><input id="keep-awake-max-input" type="number" min="0" max="1440" step="1" inputmode="numeric" aria-describedby="keep-awake-max-unit keep-awake-max-sub keep-awake-max-error"><span id="keep-awake-max-unit"></span></span>
                        </div>
                        <p id="keep-awake-max-error" class="vm-awake-error" role="alert" hidden></p>
                    </div>
                    <div class="vm-awake-rule" id="pref-keep-awake-battery" data-vm-laptop-only>
                        <label class="vm-awake-row" for="toggle-keep-awake-battery">
                            <span id="keep-awake-battery-title"></span>
                            <button type="button" class="mini-toggle" id="toggle-keep-awake-battery" role="switch" aria-checked="false" aria-labelledby="keep-awake-battery-title" aria-describedby="keep-awake-battery-error"><span class="mini-toggle-knob" aria-hidden="true"></span></button>
                        </label>
                        <p id="keep-awake-battery-error" class="vm-awake-error" role="alert" hidden></p>
                    </div>
                    <p id="keep-awake-status" role="status"><span id="keep-awake-badge" aria-hidden="true"></span><span id="keep-awake-badge-label"></span></p>
                </div>`;
                panel = byId('keep-awake-panel');
            } else if (panel.parentElement !== target) target.appendChild(panel);
            core.refreshPowerLabels();
            core.checkBatteryPresence();
            listen(byId('toggle-keep-awake-toggle'), 'click', () => {
                if (typeof state?.enabled === 'boolean')
                    command('toggle', 'enabled', !state.enabled, enabled => Host.call('setKeepAwake', { enabled }));
            });
            listen(byId('toggle-keep-awake-battery'), 'click', () => {
                if (typeof state?.autoDisableOnBattery === 'boolean')
                    command('battery', 'autoDisableOnBattery', !state.autoDisableOnBattery,
                        autoDisableOnBattery => Host.call('setKeepAwakeSafety', { autoDisableOnBattery }));
            });
            listen(byId('keep-awake-max-input'), 'input', () => { editingMinutes = true; });
            listen(byId('keep-awake-max-input'), 'change', changeMinutes);
        }

        function disposeListeners() {
            ++keepAwakeRequestSequence;
            ++keepAwakeEventRevision;
            while (disposers.length) disposers.pop()();
            panel = null;
        }

        // Other tabs can save the shared settings cache even before this sheet is first opened.
        const off = Host.on('keepAwakeChanged', state => {
            keepAwakeEventRevision += 1;
            applyKeepAwakeState(state);
        });
        if (typeof off === 'function') disposers.push(off);

        const descriptor = {
            matches(route) {
                return (route.view === 'power' && route.subviews.power === 'awake') ||
                    (route.view === 'power-plans' && route.subviews['power-plans'] === 'keep-awake');
            },
            init() { mount(); },
            activate() {
                active = true;
                mount();
                refreshKeepAwakeState();
            },
            deactivate() { active = false; },
            dispose() { active = false; disposeListeners(); },
        };
        core.lifecycle.register('keep-awake', descriptor);
        return {
            load(nextSettings) {
                settings = nextSettings;
                syncConfirmedSettings();
                if (pending?.revision === keepAwakeEventRevision) stageSharedPreference();
                if (active) { mount(); render(); }
            },
            refreshAfterSave() { if (pending) pending.sharedSave = true; },
            languageChanged() { render(); },
            descriptor,
        };
    };
})();

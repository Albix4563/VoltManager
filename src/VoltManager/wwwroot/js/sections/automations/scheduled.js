/**
 * Automations: scheduled shutdown/restart/sleep form, deadline countdown,
 * immediate power actions, and host synchronization.
 */
(function () {
    'use strict';

    const PRESETS = [['30', 'preset30'], ['45', 'preset45'], ['60', 'preset1h'], ['120', 'preset2h'], ['240', 'preset4h'], ['custom', 'custom']];
    const VALID_ACTIONS = ['shutdown', 'sleep', 'restart', 'hibernate'];
    const id = name => document.getElementById(name);
    const validDailyTime = v => /^([01]\d|2[0-3]):[0-5]\d$/.test(v || '');
    const isHostAvailable = () => !!(window.Host && window.Host.available);

    let currentState = null, known = false, version = 0, reading = false, readId = 0;
    let pending = false, editing = false, mode = 'relative', preset = '30';
    let draftActions = { relative: 'shutdown', daily: 'shutdown' }, cleanDraft;
    let notice = { key: '', detail: '', error: false };
    let countdownTimer = null, routeVisible = false, wired = false;

    function t(key) {
        const lang = window.I18n?.getLang ? window.I18n.getLang() : 'it';
        return window.I18n?.feature ? window.I18n.feature('system', key, lang) : key;
    }

    function parseScheduleState(state) {
        if (!state || typeof state.enabled !== 'boolean') return null;
        if (!state.enabled) return { enabled: false };
        const m = String(state.mode || '').toLowerCase();
        const a = String(state.action || '').toLowerCase();
        if (!VALID_ACTIONS.includes(a)) return null;
        if (m === 'daily' && validDailyTime(state.dailyTime)) return { enabled: true, mode: m, action: a, dailyTime: state.dailyTime };
        const executeAt = state.executeAtUtc ? Date.parse(state.executeAtUtc) : NaN;
        if (m === 'relative' && Number.isFinite(executeAt)) return { enabled: true, mode: m, action: a, executeAt, delayMinutes: state.delayMinutes };
        return null;
    }

    const sameSchedule = (a, b) => a && b && a.enabled === b.enabled && a.action === b.action &&
        a.mode === b.mode && a.dailyTime === b.dailyTime && a.executeAt === b.executeAt;
    const matchesRequest = (s, req) => !req ? s?.enabled === false :
        s?.enabled && s.action === req.action && s.mode === req.mode &&
        (req.mode === 'daily' ? s.dailyTime === req.time : s.delayMinutes === req.delayMinutes);
    const stopCountdown = () => { clearTimeout(countdownTimer); countdownTimer = null; };
    const setFeedback = (key = '', detail = '', error = false) => { notice = { key, detail, error }; };

    function updateScheduleCountdown() {
        stopCountdown();
        const el = id('schedule-active-countdown');
        if (!el) return;
        if (!known || currentState?.mode !== 'relative') { el.textContent = ''; return; }
        if (!routeVisible || document.hidden || window.VoltResourceProfile?.uiVisible === false) return;
        const ms = currentState.executeAt - Date.now();
        if (ms <= 0) { el.textContent = t('awaitingHost'); return; }
        const total = Math.ceil(ms / 60000);
        const locale = window.I18n?.getLocale ? window.I18n.getLocale() : 'it-IT';
        const fmt = (val, unit) => new Intl.NumberFormat(locale, { style: 'unit', unit, unitDisplay: 'short' }).format(val);
        const parts = [];
        if (total >= 60) parts.push(fmt(Math.floor(total / 60), 'hour'));
        if (total < 60 || total % 60) parts.push(fmt(total % 60, 'minute'));
        el.textContent = t('remaining') + ' ' + parts.join(' ');
        countdownTimer = setTimeout(updateScheduleCountdown, ms - (total - 1) * 60000);
    }

    function refreshLabels() {
        document.querySelectorAll('.system-nav-label').forEach(el => { el.textContent = t('nav'); });
        const pairs = [
            ['.system-title', 'title'], ['.system-sub', 'sub'], ['.system-schedule-title', 'scheduleTitle'],
            ['.system-immediate-title', 'immediateTitle'], ['.system-action', 'action'],
            ['.system-keepawake-title', 'keepAwakeTitle'], ['.system-keepawake-sub', 'keepAwakeSub'],
            ['.schedule-mode-relative', 'relative'], ['.schedule-mode-daily', 'daily'],
            ['.schedule-hours', 'hours'], ['.schedule-minutes', 'minutes'],
        ];
        pairs.forEach(([sel, key]) => document.querySelectorAll(sel).forEach(el => { el.textContent = t(key); }));
        [['.system-shutdown-now', 'shutdownNow'], ['.system-restart-now', 'restartNow']].forEach(([sel, key]) => {
            document.querySelectorAll(sel).forEach(el => {
                const label = t(key);
                el.setAttribute('aria-label', label);
                el.setAttribute('data-tooltip', label);
            });
        });
        Object.entries({ '.sys-opt-shutdown': 'shutdown', '.sys-opt-restart': 'restart', '.sys-opt-sleep': 'sleep' })
            .forEach(([sel, key]) => document.querySelectorAll(sel).forEach(el => { el.textContent = t(key); }));
        const panel = id('schedule-panel');
        if (panel) {
            panel.querySelectorAll('[data-schedule-label]').forEach(el => { el.textContent = t(el.dataset.scheduleLabel); });
            id('schedule-mode-tabs')?.setAttribute('aria-label', t('scheduleTitle'));
            renderSchedule();
            updateScheduleCountdown();
        }
    }

    function renderSchedule() {
        const panel = id('schedule-panel');
        if (!panel) return;
        const active = currentState?.enabled === true;
        const blocked = !known || pending;
        const editor = id('schedule-editor');
        editor.classList.toggle('hidden', active && !editing);
        editor.setAttribute('aria-busy', String(pending));
        id('schedule-active').classList.toggle('hidden', !active);
        if (active) {
            id('schedule-active-label').textContent = t(known ? 'activeTitle' : 'lastConfirmed');
            id('schedule-active-text').textContent = t(currentState.action);
            const when = currentState.mode === 'daily' ? currentState.dailyTime :
                window.I18n.date(currentState.executeAt, null, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
            id('schedule-active-when').textContent = t(currentState.mode) + ' · ' + when;
        }
        const editBtn = id('btn-edit-schedule'), discard = id('btn-discard-schedule'), submit = id('btn-schedule-action');
        editBtn.classList.toggle('hidden', editing);
        editBtn.disabled = blocked || !active || editing;
        id('btn-cancel-schedule').disabled = blocked || !active;
        discard.classList.toggle('hidden', !editing || !active);
        discard.disabled = pending || !editing || !active;
        id('schedule-inputs').disabled = pending;
        submit.disabled = blocked;
        submit.textContent = t(active ? 'replaceSchedule' : 'confirm');
        const daily = mode === 'daily';
        id('schedule-relative-content').classList.toggle('hidden', daily);
        id('schedule-daily-content').classList.toggle('hidden', !daily);
        panel.querySelectorAll('#schedule-mode-tabs [data-mode]').forEach(tab => {
            const sel = tab.dataset.mode === mode;
            tab.classList.toggle('active', sel);
            tab.setAttribute('aria-selected', String(sel));
            tab.tabIndex = sel ? 0 : -1;
        });
        panel.querySelectorAll('#schedule-presets [data-minutes]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.minutes === preset)));
        id('schedule-custom-fields').classList.toggle('hidden', preset !== 'custom');
        const action = id('scheduled-power-action'), restart = action.querySelector('[value="restart"]');
        if (restart) restart.hidden = restart.disabled = !daily;
        if (action.value !== draftActions[mode]) action.value = draftActions[mode];

        let msg = notice.key ? t(notice.key) : notice.detail;
        if (!known) msg = t(reading && isHostAvailable() ? 'awaitingHost' : 'stateUnavailable');
        else if (pending && !msg) msg = t('awaitingHost');
        const feedback = id('schedule-feedback'), retry = id('btn-check-schedule');
        if (feedback.textContent !== msg) feedback.textContent = msg;
        feedback.classList.toggle('err', known ? notice.error : !reading);
        const canCheck = !known && !reading && !pending && isHostAvailable();
        retry.classList.toggle('hidden', !canCheck);
        retry.disabled = !canCheck;
        feedback.tabIndex = pending || (!known && !canCheck) ? 0 : -1;
    }

    function focusEl(name) {
        const target = id(name);
        if (target && !target.disabled && target.getClientRects().length) target.focus({ preventScroll: true });
    }

    const draftValues = () => [mode, preset, draftActions.relative, draftActions.daily,
        id('schedule-custom-hours')?.value || '', id('schedule-custom-minutes')?.value || '', id('scheduled-power-time')?.value || ''];
    const hasDraftEdits = () => cleanDraft && draftValues().some((v, i) => v !== cleanDraft[i]);
    const clearValidation = () => id('schedule-editor')?.querySelectorAll('[aria-invalid]').forEach(el => {
        el.removeAttribute('aria-invalid');
        el.removeAttribute('aria-describedby');
    });

    function seedDraft(state) {
        clearValidation();
        mode = state?.mode || 'relative';
        draftActions = { relative: 'shutdown', daily: 'shutdown' };
        if (state) {
            draftActions[mode] = state.action === 'hibernate' || (mode === 'relative' && state.action === 'restart') ? '' : state.action;
        }
        let minutes = state?.mode === 'relative'
            ? (Number.isInteger(state.delayMinutes) ? state.delayMinutes : Math.ceil((state.executeAt - Date.now()) / 60000))
            : 30;
        const valid = minutes >= 1 && minutes <= 10080;
        preset = PRESETS.some(([v]) => v === String(minutes)) ? String(minutes) : 'custom';
        const h = id('schedule-custom-hours'), m = id('schedule-custom-minutes'), tm = id('scheduled-power-time');
        if (h) h.value = valid ? Math.floor(minutes / 60) : '';
        if (m) m.value = valid ? minutes % 60 : '';
        if (tm) tm.value = state?.dailyTime || '23:00';
        cleanDraft = draftValues();
    }

    function showState(state) {
        const prev = currentState, activeEl = document.activeElement, wasEditing = editing;
        currentState = state;
        known = true;
        ++version;
        if (!state.enabled) {
            if (prev?.enabled && (!wasEditing || !hasDraftEdits())) seedDraft();
            editing = false;
        } else if (!prev?.enabled && hasDraftEdits()) editing = true;
        if (!sameSchedule(prev, state)) {
            if (!pending && (wasEditing || editing)) setFeedback('scheduleChanged');
            else if (!notice.error) setFeedback();
        }
        renderSchedule();
        updateScheduleCountdown();
        if (activeEl && !pending) {
            if (activeEl.id === 'btn-check-schedule' || activeEl.id === 'schedule-feedback') {
                focusEl(state.enabled && !editing ? 'btn-edit-schedule' : 'scheduled-power-action');
            } else if (id('schedule-editor')?.contains(activeEl) && state.enabled && !editing) {
                focusEl('btn-edit-schedule');
            } else if (!state.enabled && (id('schedule-active')?.contains(activeEl) || activeEl.id === 'btn-discard-schedule')) {
                focusEl('scheduled-power-action');
            }
        }
    }

    async function readSchedule() {
        if (!isHostAvailable()) return;
        const ver = version, rid = ++readId;
        reading = true;
        renderSchedule();
        try {
            const state = parseScheduleState(await window.Host.call('getScheduledPowerAction'));
            if (ver !== version || rid !== readId) return;
            if (state) showState(state); else known = false;
        } catch {
            if (ver === version && rid === readId) known = false;
        } finally {
            if (rid === readId) { reading = false; renderSchedule(); }
        }
    }

    function validDelay(input, max) {
        if (input.validity.badInput || !/^\d*$/.test(input.value)) return NaN;
        const n = Number(input.value);
        return Number.isInteger(n) && n >= 0 && n <= max ? n : NaN;
    }

    function invalid(key, field) {
        setFeedback(key, '', true);
        renderSchedule();
        field.setAttribute('aria-invalid', 'true');
        field.setAttribute('aria-describedby', 'schedule-feedback');
        field.focus();
        return null;
    }

    function buildPayload() {
        clearValidation();
        const select = id('scheduled-power-action'), action = select.value;
        const allowed = mode === 'daily' ? ['shutdown', 'sleep', 'restart'] : ['shutdown', 'sleep'];
        if (!allowed.includes(action)) return invalid('chooseAction', select);
        if (mode === 'daily') {
            const field = id('scheduled-power-time');
            return validDailyTime(field.value) ? { mode: 'daily', action, time: field.value } : invalid('invalidTime', field);
        }
        let minutes = Number(preset);
        if (preset === 'custom') {
            const h = id('schedule-custom-hours'), m = id('schedule-custom-minutes');
            const hours = validDelay(h, 168), rem = validDelay(m, 59);
            if (!Number.isInteger(hours)) return invalid('invalidDuration', h);
            minutes = hours * 60 + rem;
            if (!Number.isInteger(minutes) || minutes < 1 || minutes > 10080) return invalid('invalidDuration', m);
        }
        return { mode: 'relative', action, delayMinutes: minutes };
    }

    async function changeSchedule(request) {
        if (pending || !known || !isHostAvailable()) return;
        const ver = version, origin = document.activeElement;
        let nextFocus = request ? 'btn-schedule-action' : 'btn-cancel-schedule';
        pending = true;
        setFeedback();
        renderSchedule();
        try {
            const reply = request ? await window.Host.call('schedulePowerAction', request)
                : await window.Host.call('cancelScheduledPowerAction');
            const result = parseScheduleState(reply);
            if (!result) { setFeedback('unconfirmedChange', '', true); known = false; await readSchedule(); }
            else {
                if (ver === version) showState(result);
                if (sameSchedule(result, currentState) && matchesRequest(result, request)) {
                    editing = false;
                    setFeedback(request ? 'scheduled' : 'cancelled');
                    nextFocus = request ? 'btn-edit-schedule' : 'scheduled-power-action';
                } else setFeedback('scheduleChanged');
            }
        } catch (error) {
            if (/timeout/i.test(error?.message || '') || error?.code === 'timeout') {
                setFeedback('unconfirmedChange', '', true); known = false; await readSchedule();
            } else setFeedback('', error?.message || t('stateUnavailable'), true);
        } finally {
            pending = false;
            renderSchedule();
            updateScheduleCountdown();
            if (document.activeElement === document.body || document.activeElement === origin) {
                focusEl(known ? nextFocus : 'btn-check-schedule');
            }
        }
    }

    function setSystemStatus(text, isError) {
        const el = id('system-status');
        if (!el) return;
        el.textContent = text;
        el.classList.remove('hidden', 'ok', 'err');
        el.classList.add(isError ? 'err' : 'ok');
        if (text) setTimeout(() => { if (el.textContent === text) el.classList.add('hidden'); }, 4000);
    }

    function wireUi() {
        if (wired) return;
        wired = true;
        const panel = id('schedule-panel');
        if (panel) {
            id('schedule-editor').addEventListener('submit', event => {
                event.preventDefault();
                if (pending || !known || (currentState?.enabled && !editing)) return;
                const req = buildPayload();
                if (req) void changeSchedule(req);
            });
            id('scheduled-power-action').addEventListener('change', event => { draftActions[mode] = event.target.value; });
            panel.addEventListener('click', event => {
                if (pending) return;
                const btn = event.target.closest('button');
                if (!btn) return;
                if (btn.dataset.mode) { mode = btn.dataset.mode; renderSchedule(); }
                else if (btn.dataset.minutes) {
                    preset = btn.dataset.minutes;
                    renderSchedule();
                    if (preset === 'custom') focusEl('schedule-custom-hours');
                } else if (btn.id === 'btn-edit-schedule' && known && currentState?.enabled) {
                    editing = true; seedDraft(currentState); setFeedback(); renderSchedule(); focusEl('scheduled-power-action');
                } else if (btn.id === 'btn-discard-schedule') {
                    editing = false; setFeedback(); renderSchedule(); focusEl('btn-edit-schedule');
                } else if (btn.id === 'btn-cancel-schedule' && currentState?.enabled) void changeSchedule(null);
                else if (btn.id === 'btn-check-schedule' && !reading && isHostAvailable()) {
                    void readSchedule().then(() => {
                        if (document.activeElement === document.body || document.activeElement === btn) {
                            focusEl(known && currentState?.enabled && !editing ? 'btn-edit-schedule' : known ? 'btn-schedule-action' : 'btn-check-schedule');
                        }
                    });
                }
            });
            id('schedule-mode-tabs').addEventListener('keydown', event => {
                if (pending || !['ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(event.key)) return;
                event.preventDefault();
                mode = event.key === 'Home' ? 'relative' : event.key === 'End' ? 'daily' : mode === 'daily' ? 'relative' : 'daily';
                renderSchedule();
                focusEl('schedule-tab-' + mode);
            });
        }
        document.addEventListener('click', async e => {
            const btn = e.target.closest('[data-power-action]');
            if (!btn || !isHostAvailable() || btn.disabled) return;
            if (!window.confirm(t(btn.dataset.powerAction === 'restart' ? 'confirmRestart' : 'confirmShutdown'))) return;
            btn.disabled = true;
            try { await window.Host.call('executePowerAction', { action: btn.dataset.powerAction }); }
            catch (err) { setSystemStatus(err.message, true); }
            finally { btn.disabled = false; }
        });
    }

    function mount() { if (!cleanDraft) cleanDraft = draftValues(); refreshLabels(); }

    window.VoltViewLifecycle?.register('schedule-countdown', {
        matches: r => r.view === 'system' || (r.view === 'automations' && r.subviews.automations === 'scheduled'),
        init() {
            document.addEventListener('visibilitychange', updateScheduleCountdown);
            document.addEventListener('resourceprofilechange', updateScheduleCountdown);
        },
        activate() { routeVisible = true; updateScheduleCountdown(); },
        deactivate() { routeVisible = false; stopCountdown(); },
        dispose() {
            stopCountdown();
            document.removeEventListener('visibilitychange', updateScheduleCountdown);
            document.removeEventListener('resourceprofilechange', updateScheduleCountdown);
        },
    });

    window.VoltScheduledTab = { mount, refreshLabels, renderSchedule, updateScheduleCountdown, readSchedule, parseScheduleState };
    mount();
    wireUi();
    if (isHostAvailable()) {
        window.Host.on('scheduledPowerActionChanged', data => { const s = parseScheduleState(data); if (s) showState(s); });
        void readSchedule();
    }
    document.addEventListener('langchanged', refreshLabels);
    document.addEventListener('settingsloaded', mount);
})();

/**
 * Tab router, sidebar selection and shared boot.
 * System tab: scheduled shutdown/restart/sleep and Windows startup apps.
 */
(function () {
    const navList = document.getElementById('nav-list');
    const navIndicator = document.getElementById('nav-indicator');
    const mainContent = document.getElementById('main-content');


    let systemWired = false;
    let startupLoaded = false;
    let startupLoading = false;
    let startupReadVersion = 0;
    let gamingModeActive = false;

    function coerceGamingModeState(data) {
        if (data && data.state) return data.state;
        return data || { active: false };
    }

    function applyGamingModeState(data) {
        const state = coerceGamingModeState(data);
        gamingModeActive = !!state.active;
        document.dispatchEvent(new CustomEvent('gamingmodechanged', { detail: state }));
        renderMonitoringState();
    }

    async function setGamingMode(enabled) {
        if (!Host.available) return { success: false, state: { active: gamingModeActive } };
        const res = await Host.call('setGamingMode', { enabled: !!enabled });
        if (res && res.success === false) throw new Error('Modalità gaming non aggiornata');
        applyGamingModeState(res);
        return res;
    }

    window.__voltGamingMode = {
        isActive: () => gamingModeActive,
        apply: applyGamingModeState,
        setEnabled: setGamingMode,
    };

    function t(key) {
        const lang = window.I18n && I18n.getLang ? I18n.getLang() : 'it';
        return window.I18n && I18n.feature ? I18n.feature('system', key, lang) : key;
    }

    function esc(s) {
        const div = document.createElement('div');
        div.textContent = s == null ? '' : String(s);
        return div.innerHTML;
    }

    function escAttr(s) {
        return esc(s).replace(/"/g, '&quot;').replace(/'/g, '&#39;');
    }

    function getNavLinks() {
        return Array.from(document.querySelectorAll('#nav-list a[data-view]'));
    }

    function getViews() {
        const views = {};
        document.querySelectorAll('#main-content .view[id^="view-"]').forEach(el => {
            views[el.id.replace(/^view-/, '')] = el;
        });
        return views;
    }

    function positionIndicator(link) {
        if (!link || !navIndicator) return;
        // Rect-based so the indicator stays aligned even with the new
        // grouped section-label rows between nav items.
        const parent = navIndicator.offsetParent || navIndicator.parentElement;
        if (!parent) return;
        const pr = parent.getBoundingClientRect();
        const lr = link.getBoundingClientRect();
        navIndicator.style.top = (lr.top - pr.top) + 'px';
        navIndicator.style.height = lr.height + 'px';
    }

    function activate(link) {
        getNavLinks().forEach(l => {
            l.classList.remove('text-secondary-container', 'font-bold', 'bg-surface-container-high/50');
            l.classList.add('text-on-surface-variant', 'font-medium', 'opacity-80');
            l.querySelector('.material-symbols-outlined')?.classList.remove('icon-fill');
        });
        link.classList.add('text-secondary-container', 'font-bold', 'bg-surface-container-high/50');
        link.classList.remove('text-on-surface-variant', 'font-medium', 'opacity-80');
        link.querySelector('.material-symbols-outlined')?.classList.add('icon-fill');
        positionIndicator(link);
    }

    // Settings bootstrap is eager; only the advanced editor waits for navigation.
    const deferredPowerScripts = ['js/advanced.js'];
    const loadedScripts = new Map();
    function loadScriptOnce(src) {
        if (loadedScripts.has(src)) return loadedScripts.get(src);
        const loading = new Promise((resolve, reject) => {
            const s = document.createElement('script');
            s.src = window.VM_ASSET_URL(src);
            s.async = false;
            s.dataset.vmLazy = src;
            s.onload = resolve;
            s.onerror = () => {
                s.remove();
                loadedScripts.delete(src);
                reject(new Error('load failed: ' + src));
            };
            document.body.appendChild(s);
        });
        loadedScripts.set(src, loading);
        return loading;
    }
    function ensurePowerScripts() {
        return deferredPowerScripts.reduce(
            (p, src) => p.then(() => loadScriptOnce(src)), Promise.resolve())
            .then(() => { window.__voltPowerScriptsLoaded = true; });
    }
    function needsPowerScripts(name) {
        return name === 'power' || name === 'system'
            || name === 'power-plans' || name === 'system-tools';
    }
    // Reorg shell navigates without showView — still pull power scripts on demand.
    window.__voltEnsurePowerScripts = ensurePowerScripts;
    document.addEventListener('viewchange', (e) => {
        if (needsPowerScripts(e.detail && e.detail.view)) ensurePowerScripts().catch(() => {});
    });
    document.addEventListener('voltuiviewchanged', (e) => {
        if (needsPowerScripts(e.detail && e.detail.view)) ensurePowerScripts().catch(() => {});
    });

    let viewTransitionEpoch = 0;

    function showView(name) {
        const requestId = ++viewTransitionEpoch;
        const views = getViews();
        if (!views[name]) return;
        const show = () => {
            if (requestId !== viewTransitionEpoch) return;
            Object.entries(views).forEach(([key, el]) => el.classList.toggle('hidden', key !== name));
            const route = window.VoltViewLifecycle?.route?.() || { subviews: {} };
            window.VoltViewLifecycle?.transition({ view: name, subviews: route.subviews || {} });
            document.dispatchEvent(new CustomEvent('viewchange', { detail: { view: name } }));
        };
        // The fallback shell still initializes its legacy controls before showing them.
        if (needsPowerScripts(name)) {
            ensurePowerScripts().then(show).catch(err => { console.error(err); show(); });
        } else {
            show();
        }
    }

    // Power Management sub-nav: switch which .vm-acc-item panel is shown.
    function activatePowerPanel(key) {
        const view = document.getElementById('view-power');
        if (!view || !key) return;
        view.querySelectorAll('.pm-seg').forEach(seg => {
            const on = seg.dataset.pm === key;
            seg.classList.toggle('active', on);
            seg.setAttribute('aria-selected', on ? 'true' : 'false');
        });
        view.querySelectorAll('.vm-acc-item[data-pm]').forEach(item => {
            const on = item.dataset.pm === key;
            item.classList.toggle('pm-active', on);
            item.dataset.open = on ? 'true' : 'false';
        });
        const route = window.VoltViewLifecycle?.route?.() || { view: 'power', subviews: {} };
        window.VoltViewLifecycle?.transition({
            view: route.view || 'power',
            subviews: { ...(route.subviews || {}), power: key }
        });
    }

    function mountSystemTab() {
        if (!navList || document.querySelector('#nav-list a[data-view="system"]')) return;
        // Place the System item under the CONTROL group (right after Power).
        const powerLi = document.querySelector('#nav-list a[data-view="power"]')?.parentElement;
        const item = document.createElement('li');
        item.innerHTML = '<a class="nav-item flex items-center gap-3 text-on-surface-variant font-medium px-4 py-3 opacity-80 hover:bg-white/5 hover:text-secondary-fixed rounded-lg active:scale-[0.98]" data-view="system" href="#"><span class="material-symbols-outlined">power_settings_new</span><span class="text-body-md system-nav-label"></span></a>';
        if (powerLi) powerLi.parentElement.insertBefore(item, powerLi.nextSibling);
        else navList.appendChild(item);

        const settingsView = document.getElementById('view-settings');
        const section = document.createElement('section');
        section.className = 'view flex-1 flex-col hidden';
        section.id = 'view-system';
        section.innerHTML = systemViewHtml();
        if (settingsView) settingsView.parentElement.insertBefore(section, settingsView);
        else mainContent.appendChild(section);
        cleanScheduleDraft = scheduleDraftValues();
        refreshSystemLabels();
        document.dispatchEvent(new CustomEvent('navmounted'));
    }

    function schedulePanelHtml() {
        return `<section class="glass-panel rounded-xl p-lg" id="schedule-panel">
            <h3 class="text-title-lg system-schedule-title"></h3>
            <div class="schedule-feedback-row">
                <p id="schedule-feedback" role="status" aria-atomic="true"></p>
                <button id="btn-check-schedule" type="button" class="hidden schedule-secondary" data-schedule-label="checkSchedule"></button>
            </div>
            <div id="schedule-active" class="hidden">
                <span class="material-symbols-outlined schedule-state-icon" aria-hidden="true">schedule</span>
                <div class="schedule-active-body">
                    <p id="schedule-active-label" class="schedule-label"></p>
                    <h4 id="schedule-active-text"></h4>
                    <p id="schedule-active-when"></p>
                    <p id="schedule-active-countdown" aria-live="off"></p>
                </div>
                <div class="schedule-actions">
                    <button id="btn-edit-schedule" type="button" class="schedule-secondary" data-schedule-label="editSchedule"></button>
                    <button id="btn-cancel-schedule" type="button" class="schedule-quiet" data-schedule-label="cancelSchedule"></button>
                </div>
            </div>
            <form id="schedule-editor" novalidate>
                <fieldset id="schedule-inputs">
                    <label class="schedule-field"><span class="schedule-label system-action"></span>
                        <select id="scheduled-power-action" required>
                            <option value="" hidden data-schedule-label="chooseAction"></option>
                            <option value="shutdown" selected class="sys-opt-shutdown"></option>
                            <option value="restart" class="sys-opt-restart" hidden disabled></option>
                            <option value="sleep" class="sys-opt-sleep"></option>
                        </select>
                    </label>
                    <div class="schedule-mode-tabs" id="schedule-mode-tabs" role="tablist">
                        <button type="button" class="schedule-mode-tab schedule-mode-relative" id="schedule-tab-relative" data-mode="relative" role="tab" aria-controls="schedule-relative-content" aria-selected="true"></button>
                        <button type="button" class="schedule-mode-tab schedule-mode-daily" id="schedule-tab-daily" data-mode="daily" role="tab" aria-controls="schedule-daily-content" aria-selected="false" tabindex="-1"></button>
                    </div>
                    <div id="schedule-relative-content" role="tabpanel" aria-labelledby="schedule-tab-relative">
                        <span class="schedule-label" id="schedule-duration-label" data-schedule-label="duration"></span>
                        <div id="schedule-presets" role="group" aria-labelledby="schedule-duration-label">${schedulePresets.map(([value, key]) => `<button type="button" data-minutes="${value}" data-schedule-label="${key}" aria-pressed="${value === '30'}"></button>`).join('')}</div>
                        <div id="schedule-custom-fields" class="hidden">
                            <label><span class="schedule-label schedule-hours"></span><input id="schedule-custom-hours" type="number" inputmode="numeric" min="0" max="168" step="1" value="0"></label>
                            <label><span class="schedule-label schedule-minutes"></span><input id="schedule-custom-minutes" type="number" inputmode="numeric" min="0" max="59" step="1" value="30"></label>
                        </div>
                    </div>
                    <div id="schedule-daily-content" role="tabpanel" aria-labelledby="schedule-tab-daily" class="hidden">
                        <label class="schedule-field"><span class="schedule-label" data-schedule-label="localTime"></span><input id="scheduled-power-time" type="time" step="60" value="23:00"></label>
                    </div>
                    <div class="schedule-actions schedule-submit-row">
                        <button id="btn-schedule-action" type="submit" class="schedule-primary"></button>
                        <button id="btn-discard-schedule" type="button" class="schedule-quiet hidden" data-schedule-label="discardSchedule"></button>
                    </div>
                </fieldset>
            </form>
            <footer id="schedule-immediate">
                <h4 class="schedule-label system-immediate-title"></h4>
                <div class="schedule-actions">
                    <button type="button" data-power-action="shutdown" class="schedule-immediate-button system-shutdown-now"><span class="material-symbols-outlined" aria-hidden="true">power_settings_new</span><span data-schedule-label="shutdownNow"></span></button>
                    <button type="button" data-power-action="restart" class="schedule-immediate-button system-restart-now"><span class="material-symbols-outlined" aria-hidden="true">restart_alt</span><span data-schedule-label="restartNow"></span></button>
                </div>
            </footer>
            <p class="text-label-md text-on-surface-variant hidden" id="system-status"></p>
        </section>`;
    }

    function systemViewHtml() {
        return '<div class="max-w-4xl mx-auto space-y-lg relative z-10 w-full">' +
            '<div class="mb-xl"><h2 class="text-headline-lg text-on-surface mb-xs system-title"></h2><p class="text-body-md text-on-surface-variant system-sub"></p></div>' +
            '<div class="grid grid-cols-12 gap-gutter">' +
            '<div class="col-span-12 lg:col-span-6 flex flex-col gap-gutter">' + schedulePanelHtml() + '</div>' +
            // Keep-awake panel
            '<div class="col-span-12 lg:col-span-6">' +
            '<div class="glass-panel rounded-xl p-lg space-y-md"><h3 class="text-title-lg text-on-surface flex items-center gap-xs"><span class="material-symbols-outlined text-secondary-container">bedtime_off</span><span class="system-keepawake-title"></span></h3><p class="text-body-md text-on-surface-variant system-keepawake-sub"></p>' +
            '<div id="keep-awake-mount"></div>' +
            '</div>' +
            '</div>' +
            // Startup apps panel
            '<div class="col-span-12">' +
            '<div class="glass-panel rounded-xl p-lg">' +
            '<div class="flex items-start justify-between gap-md mb-md">' +
            '<div><h3 class="text-title-lg text-on-surface flex items-center gap-xs"><span class="material-symbols-outlined text-secondary-container" aria-hidden="true">apps</span><span class="system-startup-title"></span></h3><p class="text-body-md text-on-surface-variant mt-1 system-startup-sub"></p></div>' +
            '<button class="system-icon-action system-icon-action--neutral system-icon-action--edge system-startup-refresh" id="btn-refresh-startup-apps" type="button"><span class="material-symbols-outlined" aria-hidden="true">refresh</span></button>' +
            '</div>' +
            '<div class="vm-startup-counts grid grid-cols-2 gap-sm mb-md">' +
            '<div class="startup-summary-card" data-tone="on"><div class="startup-summary-icon" aria-hidden="true"><span class="material-symbols-outlined text-[20px]">rocket_launch</span></div><div><p class="text-title-lg text-on-surface" id="startup-enabled-count">--</p><p class="text-label-sm text-on-surface-variant system-startup-enabled"></p></div></div>' +
            '<div class="startup-summary-card" data-tone="off"><div class="startup-summary-icon" aria-hidden="true"><span class="material-symbols-outlined text-[20px]">pause_circle</span></div><div><p class="text-title-lg text-on-surface" id="startup-disabled-count">--</p><p class="text-label-sm text-on-surface-variant system-startup-disabled"></p></div></div>' +
            '</div>' +
            '<input id="startup-search" type="search" class="w-full bg-surface-container-low/50 text-on-surface border border-white/10 rounded-lg py-2.5 px-4 mb-md text-body-md focus:outline-none focus:border-secondary-container" />' +
            '<button class="btn-glow w-full bg-secondary-container text-on-secondary-container text-label-md font-bold px-5 py-3 rounded-lg flex items-center justify-center gap-sm" id="btn-add-startup-app" type="button"><span class="material-symbols-outlined text-[18px]" aria-hidden="true">add</span><span class="system-startup-add"></span></button>' +
            '<p id="startup-status" class="text-body-md" role="status" aria-atomic="true" hidden></p>' +
            '<p id="startup-filter-empty" class="text-body-md text-on-surface-variant" role="status" aria-atomic="true" hidden></p>' +
            '<div class="space-y-lg mt-md" id="startup-groups" hidden>' +
            '<div><h4 class="text-label-md uppercase tracking-wider text-secondary-container mb-sm system-startup-enabled"></h4><div class="space-y-sm" id="startup-enabled-list"></div></div>' +
            '<div><h4 class="text-label-md uppercase tracking-wider text-on-surface-variant mb-sm system-startup-disabled"></h4><div class="space-y-sm" id="startup-disabled-list"></div></div>' +
            '</div></div></div></div></div>';
    }

    function refreshSystemLabels() {
        document.querySelectorAll('.system-nav-label').forEach(el => el.textContent = t('nav'));
        const pairs = [
            ['.system-title','title'], ['.system-sub','sub'],
            ['.system-schedule-title','scheduleTitle'], ['.system-schedule-sub','scheduleSub'],
            ['.system-immediate-title','immediateTitle'], ['.system-immediate-sub','immediateSub'],
            ['.system-action','action'], ['.system-time','time'],
            ['.system-keepawake-title','keepAwakeTitle'], ['.system-keepawake-sub','keepAwakeSub'],
            ['.schedule-mode-relative','relative'], ['.schedule-mode-daily','daily'],
            ['.system-switch-on','on'], ['.system-switch-off','off'],
            ['.schedule-hours','hours'], ['.schedule-minutes','minutes'],
            ['.system-startup-title','startupTitle'], ['.system-startup-sub','startupSub'],
            ['.system-startup-add','add'],
            ['.system-startup-enabled','enabled'], ['.system-startup-disabled','disabled']
        ];
        pairs.forEach(([sel, key]) => document.querySelectorAll(sel).forEach(el => el.textContent = t(key)));
        const iconActions = [
            ['.system-shutdown-now', 'shutdownNow'],
            ['.system-restart-now', 'restartNow'],
            ['.system-startup-refresh', 'refresh']
        ];
        iconActions.forEach(([sel, key]) => document.querySelectorAll(sel).forEach(el => {
            const label = t(key);
            el.setAttribute('aria-label', label);
            el.setAttribute('data-tooltip', label);
        }));
        const startupSearch = document.getElementById('startup-search');
        if (startupSearch) {
            startupSearch.placeholder = t('searchStartup');
            startupSearch.setAttribute('aria-label', t('searchStartup'));
        }
        const opts = { '.sys-opt-shutdown': 'shutdown', '.sys-opt-restart': 'restart', '.sys-opt-sleep': 'sleep' };
        Object.entries(opts).forEach(([sel, key]) => document.querySelectorAll(sel).forEach(el => el.textContent = t(key)));
        const panel = document.getElementById('schedule-panel');
        if (panel) {
            panel.querySelectorAll('[data-schedule-label]').forEach(el => { el.textContent = t(el.dataset.scheduleLabel); });
            scheduleId('schedule-mode-tabs').setAttribute('aria-label', t('scheduleTitle'));
            renderSchedule();
            updateScheduleCountdown();
        }
    }

    // Keep host truth and the editable form separate. The host owns exactly one job.
    const schedulePresets = [['30', 'preset30'], ['45', 'preset45'], ['60', 'preset1h'],
        ['120', 'preset2h'], ['240', 'preset4h'], ['custom', 'custom']];
    const scheduleId = id => document.getElementById(id);
    const validDailyTime = value => /^([01]\d|2[0-3]):[0-5]\d$/.test(value || '');
    let currentScheduleState = null;
    let scheduleKnown = false;
    let scheduleVersion = 0;
    let scheduleReading = false;
    let scheduleReadId = 0;
    let schedulePending = false;
    let scheduleEditing = false;
    let scheduleMode = 'relative';
    let schedulePreset = '30';
    let draftActions = { relative: 'shutdown', daily: 'shutdown' };
    let cleanScheduleDraft;
    let scheduleNotice = { key: '', detail: '', error: false };
    let scheduleCountdownTimer = null;
    let scheduleRouteVisible = false;

    function parseScheduleState(state) {
        if (!state || typeof state.enabled !== 'boolean') return null;
        if (!state.enabled) return { enabled: false };
        const mode = String(state.mode || '').toLowerCase();
        const action = String(state.action || '').toLowerCase();
        if (!['shutdown', 'sleep', 'restart', 'hibernate'].includes(action)) return null;
        if (mode === 'daily' && validDailyTime(state.dailyTime))
            return { enabled: true, mode, action, dailyTime: state.dailyTime };
        const executeAt = state.executeAtUtc ? Date.parse(state.executeAtUtc) : NaN;
        if (mode === 'relative' && Number.isFinite(executeAt))
            return { enabled: true, mode, action, executeAt, delayMinutes: state.delayMinutes };
        return null;
    }

    function sameSchedule(a, b) {
        return a && b && a.enabled === b.enabled && a.action === b.action && a.mode === b.mode &&
            a.dailyTime === b.dailyTime && a.executeAt === b.executeAt;
    }

    function scheduleMatchesRequest(state, request) {
        if (!request) return state?.enabled === false;
        return state?.enabled && state.action === request.action && state.mode === request.mode &&
            (request.mode === 'daily' ? state.dailyTime === request.time : state.delayMinutes === request.delayMinutes);
    }

    function stopScheduleCountdownTimer() {
        clearTimeout(scheduleCountdownTimer);
        scheduleCountdownTimer = null;
    }

    // One deadline-driven wake, only on the visible schedule page. No ticking live region.
    function updateScheduleCountdown() {
        stopScheduleCountdownTimer();
        const el = scheduleId('schedule-active-countdown');
        if (!el) return;
        if (!scheduleKnown || currentScheduleState?.mode !== 'relative') {
            el.textContent = '';
            return;
        }
        if (!scheduleRouteVisible || document.hidden || window.VoltResourceProfile?.uiVisible === false) return;
        const ms = currentScheduleState.executeAt - Date.now();
        if (ms <= 0) {
            // The deadline alone cannot prove execution. Only the host can clear an active job.
            el.textContent = t('awaitingHost');
            return;
        }
        const total = Math.ceil(ms / 60000);
        const unit = (value, name) => new Intl.NumberFormat(I18n.getLocale(), {
            style: 'unit', unit: name, unitDisplay: 'short',
        }).format(value);
        const parts = [];
        if (total >= 60) parts.push(unit(Math.floor(total / 60), 'hour'));
        if (total < 60 || total % 60) parts.push(unit(total % 60, 'minute'));
        el.textContent = t('remaining') + ' ' + parts.join(' ');
        scheduleCountdownTimer = setTimeout(updateScheduleCountdown, ms - (total - 1) * 60000);
    }

    window.VoltViewLifecycle?.register('schedule-countdown', {
        matches: route => route.view === 'system' ||
            (route.view === 'automations' && route.subviews.automations === 'scheduled'),
        init() {
            document.addEventListener('visibilitychange', updateScheduleCountdown);
            document.addEventListener('resourceprofilechange', updateScheduleCountdown);
        },
        activate() { scheduleRouteVisible = true; updateScheduleCountdown(); },
        deactivate() { scheduleRouteVisible = false; stopScheduleCountdownTimer(); },
        dispose() {
            stopScheduleCountdownTimer();
            document.removeEventListener('visibilitychange', updateScheduleCountdown);
            document.removeEventListener('resourceprofilechange', updateScheduleCountdown);
        }
    });

    function renderSchedule() {
        const panel = scheduleId('schedule-panel');
        if (!panel) return;
        const state = currentScheduleState;
        const active = state?.enabled === true;
        const blocked = !scheduleKnown || schedulePending;
        const editor = scheduleId('schedule-editor');
        editor.classList.toggle('hidden', active && !scheduleEditing);
        editor.setAttribute('aria-busy', String(schedulePending));
        // Overview observes this exact class, which represents the host's job, never the draft.
        scheduleId('schedule-active').classList.toggle('hidden', !active);
        if (active) {
            scheduleId('schedule-active-label').textContent = t(scheduleKnown ? 'activeTitle' : 'lastConfirmed');
            scheduleId('schedule-active-text').textContent = t(state.action);
            const when = state.mode === 'daily' ? state.dailyTime :
                I18n.date(state.executeAt, null, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
            scheduleId('schedule-active-when').textContent = t(state.mode) + ' · ' + when;
        }
        scheduleId('btn-edit-schedule').classList.toggle('hidden', scheduleEditing);
        scheduleId('btn-edit-schedule').disabled = blocked || !active || scheduleEditing;
        scheduleId('btn-cancel-schedule').disabled = blocked || !active;
        const discard = scheduleId('btn-discard-schedule');
        discard.classList.toggle('hidden', !scheduleEditing || !active);
        discard.disabled = schedulePending || !scheduleEditing || !active;
        scheduleId('schedule-inputs').disabled = schedulePending;
        const submit = scheduleId('btn-schedule-action');
        submit.disabled = blocked;
        submit.textContent = t(active ? 'replaceSchedule' : 'confirm');
        const daily = scheduleMode === 'daily';
        scheduleId('schedule-relative-content').classList.toggle('hidden', daily);
        scheduleId('schedule-daily-content').classList.toggle('hidden', !daily);
        panel.querySelectorAll('#schedule-mode-tabs [data-mode]').forEach(tab => {
            const selected = tab.dataset.mode === scheduleMode;
            tab.classList.toggle('active', selected);
            tab.setAttribute('aria-selected', String(selected));
            tab.tabIndex = selected ? 0 : -1;
        });
        panel.querySelectorAll('#schedule-presets [data-minutes]').forEach(button => {
            button.setAttribute('aria-pressed', String(button.dataset.minutes === schedulePreset));
        });
        scheduleId('schedule-custom-fields').classList.toggle('hidden', schedulePreset !== 'custom');
        const action = scheduleId('scheduled-power-action');
        const restart = action.querySelector('[value="restart"]');
        restart.hidden = restart.disabled = !daily;
        if (action.value !== draftActions[scheduleMode]) action.value = draftActions[scheduleMode];

        let message = scheduleNotice.key ? t(scheduleNotice.key) : scheduleNotice.detail;
        if (!scheduleKnown) message = t(scheduleReading && Host.available ? 'awaitingHost' : 'stateUnavailable');
        else if (schedulePending && !message) message = t('awaitingHost');
        const feedback = scheduleId('schedule-feedback');
        const error = scheduleKnown ? scheduleNotice.error : !scheduleReading;
        if (feedback.textContent !== message) feedback.textContent = message;
        feedback.classList.toggle('err', error);
        const retry = scheduleId('btn-check-schedule');
        const canCheck = !scheduleKnown && !scheduleReading && !schedulePending && Host.available;
        retry.classList.toggle('hidden', !canCheck);
        retry.disabled = !canCheck;
        // The global search opens the first focusable control. In a pending state the message,
        // not an obscured control or immediate power button, is the useful landing point.
        feedback.tabIndex = schedulePending || (!scheduleKnown && !canCheck) ? 0 : -1;
    }

    function scheduleFocus(id) {
        const target = scheduleId(id);
        if (target && !target.disabled && target.getClientRects().length) target.focus({preventScroll: true});
    }

    function scheduleFeedback(key = '', detail = '', error = false) {
        scheduleNotice = { key, detail, error };
    }

    function showScheduleState(state) {
        const previous = currentScheduleState;
        const activeElement = document.activeElement;
        const wasEditing = scheduleEditing;
        currentScheduleState = state;
        scheduleKnown = true;
        ++scheduleVersion;
        if (!state.enabled) {
            // Cancel/expiry removes the host job, not an unsaved edit. Never revive a
            // discarded draft or promote the previous job's untouched defaults.
            if (previous?.enabled && (!wasEditing || !hasScheduleDraftEdits())) seedScheduleDraft();
            scheduleEditing = false;
        } else if (!previous?.enabled && hasScheduleDraftEdits()) {
            // A first read or tray push can arrive while a new action is being composed.
            // Keep that form in place; only an explicit Replace may change the host job.
            scheduleEditing = true;
        }
        if (!sameSchedule(previous, state)) {
            if (!schedulePending && (wasEditing || scheduleEditing))
                scheduleFeedback('scheduleChanged');
            else if (!scheduleNotice.error)
                scheduleFeedback();
        }
        renderSchedule();
        updateScheduleCountdown();
        // An external change can hide the control the keyboard user was on.
        if (activeElement && !schedulePending) {
            if (activeElement.id === 'btn-check-schedule' || activeElement.id === 'schedule-feedback')
                scheduleFocus(state.enabled && !scheduleEditing ? 'btn-edit-schedule' : 'scheduled-power-action');
            else if (scheduleId('schedule-editor')?.contains(activeElement) && state.enabled && !scheduleEditing)
                scheduleFocus('btn-edit-schedule');
            else if (!state.enabled && (scheduleId('schedule-active')?.contains(activeElement) ||
                    activeElement.id === 'btn-discard-schedule'))
                scheduleFocus('scheduled-power-action');
        }
    }

    async function readSchedule() {
        const version = scheduleVersion; // A newer push wins, including a push of "no job".
        const readId = ++scheduleReadId;
        scheduleReading = true;
        renderSchedule();
        try {
            const state = parseScheduleState(await Host.call('getScheduledPowerAction'));
            if (version !== scheduleVersion || readId !== scheduleReadId) return;
            if (state) showScheduleState(state);
            else scheduleKnown = false;
        } catch {
            if (version === scheduleVersion && readId === scheduleReadId) scheduleKnown = false;
        } finally {
            if (readId === scheduleReadId) {
                scheduleReading = false;
                renderSchedule();
            }
        }
    }

    function validDelayPart(input, max) {
        if (input.validity.badInput || !/^\d*$/.test(input.value)) return NaN;
        const n = Number(input.value); // A blank component is zero, but blank + blank is invalid.
        return Number.isInteger(n) && n >= 0 && n <= max ? n : NaN;
    }

    function invalidSchedule(key, field) {
        scheduleFeedback(key, '', true);
        renderSchedule();
        field.setAttribute('aria-invalid', 'true');
        field.setAttribute('aria-describedby', 'schedule-feedback');
        field.focus();
        return null;
    }

    function clearScheduleValidation() {
        scheduleId('schedule-editor').querySelectorAll('[aria-invalid]').forEach(el => {
            el.removeAttribute('aria-invalid');
            el.removeAttribute('aria-describedby');
        });
    }

    function schedulePayload() {
        clearScheduleValidation();
        const select = scheduleId('scheduled-power-action');
        const action = select.value;
        const allowed = scheduleMode === 'daily' ? ['shutdown', 'sleep', 'restart'] : ['shutdown', 'sleep'];
        if (!allowed.includes(action)) return invalidSchedule('chooseAction', select);
        if (scheduleMode === 'daily') {
            const field = scheduleId('scheduled-power-time');
            return validDailyTime(field.value) ? { mode: 'daily', action, time: field.value } :
                invalidSchedule('invalidTime', field);
        }
        let minutes = Number(schedulePreset);
        if (schedulePreset === 'custom') {
            const h = scheduleId('schedule-custom-hours'), m = scheduleId('schedule-custom-minutes');
            const hours = validDelayPart(h, 168), remainder = validDelayPart(m, 59);
            if (!Number.isInteger(hours)) return invalidSchedule('invalidDuration', h);
            minutes = hours * 60 + remainder;
            if (!Number.isInteger(minutes) || minutes < 1 || minutes > 10080)
                return invalidSchedule('invalidDuration', m);
        }
        return { mode: 'relative', action, delayMinutes: minutes };
    }

    function scheduleDraftValues() {
        return [scheduleMode, schedulePreset, draftActions.relative, draftActions.daily,
            scheduleId('schedule-custom-hours').value, scheduleId('schedule-custom-minutes').value,
            scheduleId('scheduled-power-time').value];
    }

    function hasScheduleDraftEdits() {
        return cleanScheduleDraft && scheduleDraftValues().some((value, i) => value !== cleanScheduleDraft[i]);
    }

    function seedScheduleDraft(state) {
        clearScheduleValidation();
        scheduleMode = state?.mode || 'relative';
        draftActions = {relative: 'shutdown', daily: 'shutdown'};
        if (state) {
            // Tray/legacy jobs can use actions not available here; never silently substitute.
            draftActions[scheduleMode] = state.action === 'hibernate' || (scheduleMode === 'relative' && state.action === 'restart')
                ? '' : state.action;
        }
        let minutes = 30;
        if (state?.mode === 'relative') {
            minutes = Number.isInteger(state.delayMinutes) ? state.delayMinutes :
                Math.ceil((state.executeAt - Date.now()) / 60000);
        }
        const valid = minutes >= 1 && minutes <= 10080;
        schedulePreset = schedulePresets.some(([value]) => value === String(minutes)) ? String(minutes) : 'custom';
        scheduleId('schedule-custom-hours').value = valid ? Math.floor(minutes / 60) : '';
        scheduleId('schedule-custom-minutes').value = valid ? minutes % 60 : '';
        scheduleId('scheduled-power-time').value = state?.dailyTime || '23:00';
        cleanScheduleDraft = scheduleDraftValues();
    }

    function openScheduleDraft() {
        if (!scheduleKnown || !currentScheduleState?.enabled || schedulePending) return;
        scheduleEditing = true;
        seedScheduleDraft(currentScheduleState);
        scheduleFeedback();
        renderSchedule();
        scheduleFocus('scheduled-power-action');
    }

    async function changeSchedule(request) {
        if (schedulePending || !scheduleKnown || !Host.available) return;
        const version = scheduleVersion;
        const origin = document.activeElement;
        let nextFocus = request ? 'btn-schedule-action' : 'btn-cancel-schedule';
        schedulePending = true;
        scheduleFeedback();
        renderSchedule();
        try {
            // Replacement is one native ScheduleAfter/ScheduleDaily operation; never cancel first.
            const reply = request ? await Host.call('schedulePowerAction', request) :
                await Host.call('cancelScheduledPowerAction');
            const result = parseScheduleState(reply);
            if (!result) {
                scheduleFeedback('unconfirmedChange', '', true);
                scheduleKnown = false;
                await readSchedule();
            } else {
                if (version === scheduleVersion) showScheduleState(result);
                if (sameSchedule(result, currentScheduleState) && scheduleMatchesRequest(result, request)) {
                    scheduleEditing = false;
                    scheduleFeedback(request ? 'scheduled' : 'cancelled');
                    nextFocus = request ? 'btn-edit-schedule' : 'scheduled-power-action';
                } else {
                    scheduleFeedback('scheduleChanged');
                }
            }
        } catch (error) {
            if (/timeout/i.test(error?.message || '') || error?.code === 'timeout') {
                // A timeout doesn't say whether the OS accepted the job. Fetch; never retry the write.
                scheduleFeedback('unconfirmedChange', '', true);
                scheduleKnown = false;
                await readSchedule();
            } else {
                scheduleFeedback('', error?.message || t('stateUnavailable'), true);
            }
        } finally {
            schedulePending = false;
            renderSchedule();
            updateScheduleCountdown();
            if (document.activeElement === document.body || document.activeElement === origin)
                scheduleFocus(scheduleKnown ? nextFocus : 'btn-check-schedule');
        }
    }

    function wireScheduleUi() {
        const panel = scheduleId('schedule-panel');
        if (!panel) return;
        const editor = scheduleId('schedule-editor');
        editor.addEventListener('submit', event => {
            event.preventDefault();
            if (schedulePending || !scheduleKnown || (currentScheduleState?.enabled && !scheduleEditing)) return;
            const request = schedulePayload();
            if (request) changeSchedule(request);
        });
        scheduleId('scheduled-power-action').addEventListener('change', event => {
            draftActions[scheduleMode] = event.target.value;
        });
        panel.addEventListener('click', event => {
            if (schedulePending) return;
            const target = event.target.closest('button');
            if (!target) return;
            if (target.dataset.mode) {
                scheduleMode = target.dataset.mode;
                renderSchedule();
            } else if (target.dataset.minutes) {
                schedulePreset = target.dataset.minutes;
                renderSchedule();
                if (schedulePreset === 'custom') scheduleFocus('schedule-custom-hours');
            } else if (target.id === 'btn-edit-schedule') {
                openScheduleDraft();
            } else if (target.id === 'btn-discard-schedule') {
                scheduleEditing = false;
                scheduleFeedback();
                renderSchedule();
                scheduleFocus('btn-edit-schedule');
            } else if (target.id === 'btn-cancel-schedule' && currentScheduleState?.enabled) {
                changeSchedule(null);
            } else if (target.id === 'btn-check-schedule' && !scheduleReading && Host.available) {
                readSchedule().then(() => {
                    if (document.activeElement === document.body || document.activeElement === target)
                        scheduleFocus(scheduleKnown && currentScheduleState?.enabled && !scheduleEditing
                            ? 'btn-edit-schedule' : scheduleKnown ? 'btn-schedule-action' : 'btn-check-schedule');
                });
            }
        });
        scheduleId('schedule-mode-tabs').addEventListener('keydown', event => {
            if (schedulePending || !['ArrowRight','ArrowLeft','Home','End'].includes(event.key)) return;
            event.preventDefault();
            scheduleMode = event.key === 'Home' ? 'relative' : event.key === 'End' ? 'daily' :
                scheduleMode === 'daily' ? 'relative' : 'daily';
            renderSchedule();
            scheduleFocus('schedule-tab-' + scheduleMode);
        });
    }

    function setSystemStatus(text, isError) {
        var el = document.getElementById('system-status');
        if (!el) return;
        el.textContent = text;
        el.classList.remove('hidden', 'ok', 'err');
        el.classList.add(isError ? 'err' : 'ok');
        if (text) {
            setTimeout(function() {
                if (el.textContent === text) el.classList.add('hidden');
            }, 4000);
        }
    }

    function setStartupStatus(text, isError, source = 'write') {
        const status = document.getElementById('startup-status');
        if (!status) return;
        status.dataset.source = source;
        status.textContent = text;
        status.hidden = !text;
        status.classList.remove('err', 'ok');
        if (text) status.classList.add(isError ? 'err' : 'ok');
    }

    function confirmStartupWrite(result) {
        if (result?.success !== true) throw new Error(result?.message || t('startupUnconfirmed'));
    }

    function wireSystemUi() {
        if (systemWired) return;

        document.addEventListener('click', async function(e) {
            var immediateBtn = e.target.closest('[data-power-action]');
            if (immediateBtn && Host.available) {
                if (immediateBtn.disabled) return;
                var immediateAction = immediateBtn.dataset.powerAction;
                var confirmKey = immediateAction === 'restart' ? 'confirmRestart' : 'confirmShutdown';
                if (!window.confirm(t(confirmKey))) return;
                immediateBtn.disabled = true;
                try {
                    await Host.call('executePowerAction', { action: immediateAction });
                } catch (err) {
                    setSystemStatus(err.message, true);
                } finally {
                    immediateBtn.disabled = false;
                }
                return;
            }

            var refresh = e.target.closest('#btn-refresh-startup-apps');
            if (refresh) { await loadStartupApps(true); return; }

            var add = e.target.closest('#btn-add-startup-app');
            if (add && Host.available) {
                add.disabled = true;
                try {
                    var picked = await Host.call('pickStartupExecutable');
                    if (picked && picked.path) {
                        confirmStartupWrite(await Host.call('addStartupApp', { path: picked.path }));
                        setStartupStatus(t('added'), false);
                        await loadStartupApps(true);
                    }
                } catch (err) { setStartupStatus(t('addErr') + err.message, true); }
                finally { add.disabled = false; }
                return;
            }

            var startupToggle = e.target.closest('[data-toggle-startup-id]');
            if (startupToggle && Host.available) {
                startupToggle.disabled = true;
                try {
                    var result = await Host.call('setStartupAppEnabled', {
                        id: startupToggle.dataset.toggleStartupId,
                        enabled: startupToggle.dataset.toggleStartupEnabled === 'true',
                    });
                    confirmStartupWrite(result);
                    setStartupStatus(t('toggled'), false);
                    await loadStartupApps(true);
                } catch (err) { setStartupStatus(t('toggleErr') + err.message, true); }
                finally { startupToggle.disabled = false; }
                return;
            }

            var remove = e.target.closest('[data-remove-startup-id]');
            if (remove && Host.available) {
                remove.disabled = true;
                try {
                    var result = await Host.call('removeStartupApp', { id: remove.dataset.removeStartupId });
                    confirmStartupWrite(result);
                    setStartupStatus(t('removed'), false);
                    await loadStartupApps(true);
                } catch (err) { setStartupStatus(t('removeErr') + err.message, true); }
                finally { remove.disabled = false; }
            }
        });

        document.addEventListener('input', function(e) {
            if (e.target.id === 'startup-search') filterStartupApps(e.target.value);
        });

        systemWired = true;
    }

    async function loadStartupApps(force) {
        if ((startupLoaded || startupLoading) && !force) return;
        const enabledList = document.getElementById('startup-enabled-list');
        const disabledList = document.getElementById('startup-disabled-list');
        const groups = document.getElementById('startup-groups');
        if (!enabledList || !disabledList || !groups) return;

        const read = ++startupReadVersion;
        startupLoaded = false;
        startupLoading = true;
        groups.hidden = true;
        updateStartupCounters(null, null);
        if (document.getElementById('startup-status')?.dataset.source === 'read') setStartupStatus('', false);
        setStartupInventoryMessage(Host.available ? t('loading') : '');
        try {
            if (!Host.available) {
                setStartupStatus(t('startupUnavailable'), true, 'read');
                return;
            }
            const data = await Host.call('getStartupApps');
            if (read !== startupReadVersion) return;
            if (!Array.isArray(data?.enabled) || !Array.isArray(data?.disabled)) {
                setStartupStatus(t('startupUnavailable'), true, 'read');
                setStartupInventoryMessage('');
                return;
            }
            renderStartupList(enabledList, data.enabled, true);
            renderStartupList(disabledList, data.disabled, false);
            updateStartupCounters(data.enabled.length, data.disabled.length);
            startupLoaded = true;
            filterStartupApps(document.getElementById('startup-search')?.value || '');
        } catch (err) {
            if (read !== startupReadVersion) return;
            setStartupStatus(t('loadErr') + err.message, true, 'read');
            setStartupInventoryMessage('');
        } finally {
            if (read === startupReadVersion) startupLoading = false;
        }
    }

    function updateStartupCounters(enabled, disabled) {
        const enabledCount = document.getElementById('startup-enabled-count');
        const disabledCount = document.getElementById('startup-disabled-count');
        if (enabledCount) enabledCount.textContent = enabled == null ? '--' : String(enabled);
        if (disabledCount) disabledCount.textContent = disabled == null ? '--' : String(disabled);
    }

    function setStartupInventoryMessage(text) {
        const message = document.getElementById('startup-filter-empty');
        if (!message) return;
        if (message.textContent !== text) message.textContent = text;
        message.hidden = !text;
    }

    function filterStartupApps(query) {
        if (!startupLoaded) return; // Input must not replace a loading or failure message.
        const normalized = String(query || '').trim().toLowerCase();
        let total = 0, visible = 0;
        for (const id of ['startup-enabled-list', 'startup-disabled-list']) {
            const list = document.getElementById(id);
            let matches = 0;
            for (const card of list.children) {
                card.hidden = normalized !== '' && !card.dataset.searchText.includes(normalized);
                if (!card.hidden) ++matches;
            }
            list.parentElement.hidden = matches === 0;
            visible += matches;
            total += list.childElementCount;
        }
        document.getElementById('startup-groups').hidden = visible === 0;
        setStartupInventoryMessage(visible ? '' : t(total ? 'startupNoMatches' : 'empty'));
    }

    function renderStartupList(container, apps, fallbackEnabled) {
        container.innerHTML = apps.map(app => {
            const isEnabled = typeof app.enabled === 'boolean' ? app.enabled : !!fallbackEnabled;
            const state = isEnabled ? 'on' : 'off';
            const name = app.name || t('unknown');
            const source = app.source || '';
            const command = app.path || app.command || '';
            const nextEnabled = !isEnabled;
            const searchText = (name + ' ' + source + ' ' + command).toLowerCase();
            const managedBadge = app.isManaged
                ? '<span class="startup-managed-badge"><span class="material-symbols-outlined text-[13px]" aria-hidden="true">verified</span>' + esc(t('managed')) + '</span>'
                : '';
            const statusChip = '<span class="startup-status-chip">' + esc(isEnabled ? t('active') : t('inactive')) + '</span>';
            const toggleButton = '<button class="startup-switch" data-state="' + state + '" aria-pressed="' + (isEnabled ? 'true' : 'false') + '" aria-label="' + escAttr((isEnabled ? t('disableStartup') : t('enableStartup')) + ' ' + name) + '" title="' + escAttr(t('switchHint')) + '" data-toggle-startup-id="' + escAttr(app.id) + '" data-toggle-startup-enabled="' + (nextEnabled ? 'true' : 'false') + '" type="button">' +
                '<span class="startup-switch__track" aria-hidden="true"><span class="startup-switch__label startup-switch__label-on">' + esc(t('on')) + '</span><span class="startup-switch__label startup-switch__label-off">' + esc(t('off')) + '</span><span class="startup-switch__knob"><span class="material-symbols-outlined startup-switch__icon startup-switch__icon-on">check</span><span class="material-symbols-outlined startup-switch__icon startup-switch__icon-off">close</span></span></span>' +
                '</button>';
            const removeButton = app.isManaged
                ? '<button class="startup-remove-btn" data-remove-startup-id="' + escAttr(app.id) + '" aria-label="' + escAttr(t('remove') + ' ' + name) + '" title="' + escAttr(t('remove')) + '" type="button"><span class="material-symbols-outlined text-[18px]" aria-hidden="true">delete</span></button>'
                : '';
            return '<article class="startup-card" data-state="' + state + '" data-search-text="' + escAttr(searchText) + '">' +
                '<div class="startup-card__accent"></div>' +
                '<div class="startup-card__header"><div class="startup-card__title-wrap"><div class="startup-card__app-icon" aria-hidden="true"><span class="material-symbols-outlined">apps</span></div><div class="startup-card__meta"><p class="startup-card__name">' + esc(name) + '</p><div class="startup-card__badges">' + statusChip + managedBadge + '</div></div></div>' +
                '<div class="startup-actions">' + toggleButton + removeButton + '</div></div>' +
                '<div class="startup-card__details">' +
                '<div class="startup-detail-line"><span class="startup-detail-label">' + esc(t('source')) + '</span><span class="startup-detail-value">' + esc(source) + '</span></div>' +
                '<div class="startup-detail-line"><span class="startup-detail-label">' + esc(t('command')) + '</span><span class="startup-detail-value" title="' + escAttr(command) + '">' + esc(command) + '</span></div>' +
                '</div></article>';
        }).join('');
    }

    navList.addEventListener('click', (e) => {
        const link = e.target.closest('a[data-view]');
        if (!link || !navList.contains(link)) return;
        e.preventDefault();
        activate(link);
        showView(link.dataset.view);
    });

    document.addEventListener('click', (e) => {
        const seg = e.target.closest('#view-power .pm-seg');
        if (!seg) return;
        activatePowerPanel(seg.dataset.pm);
    });

    const initialLink = getNavLinks()[0];
    if (initialLink) positionIndicator(initialLink);

    document.addEventListener('navmounted', () => {
        const activeLink = document.querySelector('#nav-list a.text-secondary-container[data-view]') || getNavLinks()[0];
        if (activeLink) positionIndicator(activeLink);
    });

    let resizeIndicatorRaf = 0;
    window.addEventListener('resize', () => {
        if (resizeIndicatorRaf) return;
        resizeIndicatorRaf = requestAnimationFrame(() => {
            resizeIndicatorRaf = 0;
            const activeLink = document.querySelector('#nav-list a.text-secondary-container[data-view]');
            if (activeLink) positionIndicator(activeLink);
        });
    }, { passive: true });

    document.getElementById('btn-minimize-tray').addEventListener('click', () => {
        Host.call('minimizeToTray').catch(() => {});
    });

    const _sidebarReposition = () => {
        const activeLink = document.querySelector('#nav-list a.text-secondary-container[data-view]') || getNavLinks()[0];
        if (activeLink) positionIndicator(activeLink);
    };
    (function wireSidebarCollapse() {
        const KEY = 'volt.sidebarCollapsed';
        const nav = document.getElementById('side-nav');
        const toggleBtn = document.getElementById('btn-sidebar-toggle');
        if (!nav || !toggleBtn) return;

        let collapsed = false;

        function apply(nextCollapsed, shouldPersist) {
            collapsed = !!nextCollapsed;
            document.body.classList.toggle('sidebar-collapsed', collapsed);
            nav.dataset.collapsed = collapsed ? 'true' : 'false';
            toggleBtn.setAttribute('aria-expanded', collapsed ? 'false' : 'true');
            const label = collapsed ? 'Espandi barra laterale' : 'Comprimi barra laterale';
            toggleBtn.title = label;
            toggleBtn.setAttribute('aria-label', label);
            if (shouldPersist) {
                try { localStorage.setItem(KEY, collapsed ? '1' : '0'); } catch (_) {}
            }
            _sidebarReposition();
        }

        try { collapsed = localStorage.getItem(KEY) === '1'; } catch (_) {}
        apply(collapsed, false);

        toggleBtn.addEventListener('click', event => {
            if (window.matchMedia?.('(max-width: 900px)')?.matches) return;
            apply(!collapsed, true);
            window.VoltUiReorg?.feedbackSidebarToggle?.(toggleBtn, collapsed, event);
        });
    })();

    async function boot() {
        if (!Host.available) return;
        try {
            const info = await Host.call('getSystemInfo');
            window.VoltSystemInfo = info;
            document.dispatchEvent(new CustomEvent('systeminfoloaded', { detail: info }));
            document.getElementById('cpu-name').textContent = info.cpuName;
            document.getElementById('gpu-name').textContent = info.gpuName;
            document.getElementById('info-cpu').textContent = info.cpuName;
            document.getElementById('info-gpu').textContent = info.gpuName;
            document.getElementById('info-ram').textContent = info.ramTotalGb + ' GB';
            document.getElementById('info-os').textContent = info.osVersion;
            document.getElementById('info-version').textContent = 'v' + info.appVersion;
            document.getElementById('sidebar-version').textContent = 'VOLT MANAGER v' + info.appVersion;
            document.getElementById('version-badge').textContent = I18n.t('set_updates_curr') + 'v' + info.appVersion;
        } catch (err) {
            console.error('getSystemInfo failed', err);
        }
    }

    // --- Monitoring Toggle Logic ---
    const btnMonitoring = document.getElementById('btn-monitoring-toggle');
    const monitoringDot = document.getElementById('monitoring-dot');
    const monitoringLabel = document.getElementById('monitoring-label');

    function renderMonitoringState() {
        if (!window.__voltSettings || !btnMonitoring) return;
        const settings = window.__voltSettings.get();
        if (gamingModeActive) {
            monitoringDot.className = 'w-2 h-2 rounded-full bg-secondary-container monitoring-live shadow-[0_0_8px_var(--vm-accent)]';
            monitoringLabel.dataset.i18n = 'nav_gaming_mode';
            monitoringLabel.textContent = I18n.t('nav_gaming_mode');
            return;
        }

        // It's active only if master automation is on AND no manual override is active
        const isPaused = !settings.masterAutomationEnabled || !!settings.override;
        
        if (!isPaused) {
            monitoringDot.className = 'w-2 h-2 rounded-full bg-secondary-container monitoring-live shadow-[0_0_8px_var(--vm-accent)]';
            monitoringLabel.dataset.i18n = 'nav_monitoring';
            monitoringLabel.textContent = I18n.t('nav_monitoring');
        } else {
            monitoringDot.className = 'w-2 h-2 rounded-full bg-on-surface-variant';
            monitoringLabel.dataset.i18n = 'nav_monitoring_paused';
            monitoringLabel.textContent = I18n.t('nav_monitoring_paused');
        }
    }

    if (btnMonitoring) {
        btnMonitoring.addEventListener('click', async () => {
            if (!window.__voltSettings || !Host.available) return;
            if (gamingModeActive) {
                try {
                    await setGamingMode(false);
                } catch (e) {
                    console.error('Failed to disable gaming mode', e);
                }
                return;
            }

            const settings = window.__voltSettings.get();
            const isPaused = !settings.masterAutomationEnabled || !!settings.override;
            
            if (!isPaused) {
                // Currently active -> Ask user how long to pause
                if (window.openOverrideModal) {
                    window.openOverrideModal('balanced');
                }
            } else {
                // Currently paused -> Resume monitoring
                settings.masterAutomationEnabled = true;
                const masterToggle = document.getElementById('master-toggle');
                if (masterToggle) masterToggle.checked = true;

                try {
                    await Host.call('clearManualOverride');
                } catch (e) {
                    console.error('Failed to clear manual override', e);
                }
                
                renderMonitoringState();
                window.__voltSettings.save();
            }
        });
    }

    mountSystemTab();
    wireScheduleUi();
    wireSystemUi();
    boot();

    if (Host.available) {
        Host.on('gamingModeChanged', applyGamingModeState);
        Host.call('getGamingMode').then(applyGamingModeState).catch(() => {});

        Host.on('scheduledPowerActionChanged', data => {
            const state = parseScheduleState(data);
            if (state) showScheduleState(state);
        });
        readSchedule();

        Host.on('automationStateChanged', () => {
            // Re-fetch settings since they changed
            Host.call('getSettings').then(res => {
                if (res && res.settings && window.__voltSettings) {
                    // Update local copy
                    Object.assign(window.__voltSettings.get(), res.settings);
                    renderMonitoringState();
                }
            }).catch(() => {});
        });

        Host.on('manualOverrideChanged', () => {
            Host.call('getSettings').then(res => {
                if (res && res.settings && window.__voltSettings) {
                    Object.assign(window.__voltSettings.get(), res.settings);
                    renderMonitoringState();
                }
            }).catch(() => {});
        });
    }

    document.addEventListener('settingsloaded', () => {
        mountSystemTab();
        renderMonitoringState();
    });

    document.addEventListener('viewchange', (e) => {
        if (e.detail && e.detail.view === 'system') {
            mountSystemTab();
            loadStartupApps(false);
        }
    });

    document.addEventListener('langchanged', () => {
        refreshSystemLabels();
        renderMonitoringState();
        if (startupLoaded) loadStartupApps(true);
    });

})();

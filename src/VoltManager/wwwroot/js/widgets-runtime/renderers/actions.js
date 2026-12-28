import { esc, reflectKeepAwake, setText, translate } from '../chrome.js';

const TIMER_PRESETS = [30, 60, 120];

export function createActionsWidget(ctx) {
    const { doc, win, state, Host, mount, timers } = ctx;
    const t = (key, fallback) => translate(win, key, fallback);

    let gamingActive = false;
    let settingGaming = false;
    let scheduleState = null;
    let scheduleTimer = null;

    function actionTile(id, icon, key, fallback, toggle) {
        const label = esc(t(key, fallback));
        return '<button class="action-tile" id="action-' + id + '" type="button" data-action="' + id + '"' +
            (toggle ? ' aria-pressed="false"' : '') + ' title="' + label + '" aria-label="' + label + '">' +
            '<span class="material-symbols-outlined">' + icon + '</span>' +
            (ctx.size === 'mini' ? '' : '<span class="action-label" data-i18n="' + key + '">' + label + '</span>') +
            '</button>';
    }

    function flashState(btn, ok) {
        if (!btn) return;
        btn.dataset.state = ok ? 'launched' : 'error';
        timers.setTimeout(() => {
            if (btn.dataset.state !== 'launching') delete btn.dataset.state;
        }, ok ? 1400 : 2400);
    }

    function reflectGaming() {
        const btn = doc.getElementById('action-gaming');
        if (!btn) return;
        btn.dataset.on = gamingActive ? 'true' : 'false';
        btn.setAttribute('aria-pressed', gamingActive ? 'true' : 'false');
    }

    function applyGamingState(next) {
        gamingActive = !!(next && next.active);
        reflectGaming();
    }

    function scheduleRemainingSeconds() {
        if (!scheduleState || !scheduleState.enabled) return 0;
        const DateCtor = ctx.Date || Date;
        const at = scheduleState.executeAtUtc ? new DateCtor(scheduleState.executeAtUtc).getTime() : Number.NaN;
        if (Number.isFinite(at)) return Math.max(0, Math.floor((at - DateCtor.now()) / 1000));
        return Math.max(0, Math.floor(Number(scheduleState.remainingSeconds) || 0));
    }

    function formatCountdown(seconds) {
        const h = Math.floor(seconds / 3600);
        const m = Math.floor((seconds % 3600) / 60);
        const sec = seconds % 60;
        const pad = (n) => (n < 10 ? '0' : '') + n;
        return h > 0 ? h + ':' + pad(m) + ':' + pad(sec) : m + ':' + pad(sec);
    }

    function scheduleLabel(action) {
        const normalized = String(action || '').toLowerCase();
        if (normalized === 'sleep') return t('widget_action_sleep_in', 'Sleep in');
        if (normalized === 'restart') return t('widget_action_restart_in', 'Restart in');
        return t('widget_action_timer', 'Shut down in');
    }

    function renderSchedule() {
        if (scheduleTimer != null) timers.clearInterval(scheduleTimer);
        scheduleTimer = null;
        const box = doc.getElementById('action-timer');
        const controls = doc.getElementById('action-timer-controls');
        if (!box || !controls) return;
        const active = !!(scheduleState && scheduleState.enabled && !scheduleState.expired);
        box.dataset.on = active ? 'true' : 'false';
        setText(doc, 'action-timer-label', active ? scheduleLabel(scheduleState.action) : t('widget_action_timer', 'Shut down in'));
        if (!active) {
            controls.innerHTML = TIMER_PRESETS.map((minutes) =>
                '<button class="timer-chip" type="button" data-timer="' + minutes + '">' +
                (minutes >= 60 ? (minutes / 60) + 'h' : minutes + 'm') + '</button>').join('');
            return;
        }
        const daily = String(scheduleState.mode || '').toLowerCase() === 'daily';
        const cancel = esc(t('widget_action_timer_cancel', 'Cancel timer'));
        controls.innerHTML =
            '<strong class="timer-countdown" id="action-timer-countdown">' +
            (daily ? esc(scheduleState.dailyTime || '--:--') : formatCountdown(scheduleRemainingSeconds())) + '</strong>' +
            '<button class="timer-chip timer-cancel" type="button" data-timer="cancel" title="' + cancel + '" aria-label="' + cancel + '">' +
            '<span class="material-symbols-outlined">close</span></button>';
        if (daily || doc.hidden) return;
        scheduleTimer = timers.setInterval(() => {
            const remaining = scheduleRemainingSeconds();
            setText(doc, 'action-timer-countdown', formatCountdown(remaining));
            if (remaining <= 0 && scheduleTimer != null) {
                timers.clearInterval(scheduleTimer);
                scheduleTimer = null;
            }
        }, 1000);
    }

    function applySchedule(next) {
        scheduleState = next && typeof next === 'object' ? next : null;
        renderSchedule();
    }

    async function runAction(action) {
        if (action === 'open') {
            Host.call('showMainWindow').catch(() => {});
        } else if (action === 'awake') {
            if (state.settingKeepAwake) return;
            state.settingKeepAwake = true;
            const target = !state.keepAwake;
            state.keepAwake = target;
            reflectKeepAwake(doc, state.keepAwake);
            try {
                const reply = await Host.call('setKeepAwake', { enabled: target });
                state.keepAwake = !!(reply && reply.enabled);
            } catch {
                state.keepAwake = !target;
            } finally {
                state.settingKeepAwake = false;
                reflectKeepAwake(doc, state.keepAwake);
            }
        } else if (action === 'gaming') {
            if (settingGaming) return;
            settingGaming = true;
            const target = !gamingActive;
            gamingActive = target;
            reflectGaming();
            try {
                await Host.call('setGamingMode', { enabled: target });
                applyGamingState(await Host.call('getGamingMode'));
            } catch {
                gamingActive = !target;
                reflectGaming();
                flashState(doc.getElementById('action-gaming'), false);
            } finally {
                settingGaming = false;
            }
        }
    }

    async function runTimerAction(value) {
        try {
            if (value === 'cancel') {
                applySchedule(await Host.call('cancelScheduledPowerAction'));
                return;
            }
            const minutes = Number.parseInt(value, 10);
            if (!TIMER_PRESETS.includes(minutes)) return;
            applySchedule(await Host.call('schedulePowerAction', { mode: 'relative', action: 'shutdown', delayMinutes: minutes }));
        } catch {
            Host.call('getScheduledPowerAction').then(applySchedule).catch(() => {});
        }
    }

    function start() {
        const timer = ctx.size === 'mini' ? '' :
            '<div class="action-timer" id="action-timer" data-on="false">' +
            '<span class="material-symbols-outlined" aria-hidden="true">timer</span>' +
            '<span class="action-timer-label" id="action-timer-label">' + esc(t('widget_action_timer', 'Shut down in')) + '</span>' +
            '<div class="action-timer-controls" id="action-timer-controls"></div>' +
            '</div>';
        mount(
            '<div class="action-grid" id="action-grid">' +
            actionTile('awake', 'bedtime_off', 'power_group_keepawake', 'Keep PC awake', true) +
            actionTile('gaming', 'sports_esports', 'widget_action_gaming', 'Gaming mode', true) +
            actionTile('open', 'open_in_new', 'widget_action_open', 'Open VoltManager', false) +
            timer + '</div>'
        );

        doc.getElementById('action-grid')?.addEventListener('click', (e) => {
            const target = e.target?.closest ? e.target.closest('[data-action],[data-timer]') : null;
            if (!target) return;
            if (target.dataset.timer) void runTimerAction(target.dataset.timer);
            else void runAction(target.dataset.action);
        });

        reflectKeepAwake(doc, state.keepAwake);
        reflectGaming();
        renderSchedule();

        Host.on('gamingModeChanged', applyGamingState);
        Host.on('scheduledPowerActionChanged', applySchedule);

        if (!Host.available) return;
        Host.call('getKeepAwakeState').then((reply) => {
            state.keepAwake = !!(reply && reply.enabled);
            reflectKeepAwake(doc, state.keepAwake);
        }).catch(() => {});
        Host.call('getGamingMode').then(applyGamingState).catch(() => {});
        if (ctx.size !== 'mini') Host.call('getScheduledPowerAction').then(applySchedule).catch(() => {});
    }

    return {
        start,
        onVisibilityChange: renderSchedule,
        onLocaleChange() {
            if (win?.I18n?.apply) win.I18n.apply();
            renderSchedule();
        },
        dispose() {
            if (scheduleTimer != null) timers.clearInterval(scheduleTimer);
            scheduleTimer = null;
        },
    };
}

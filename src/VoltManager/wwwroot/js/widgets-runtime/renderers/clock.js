export function createClockWidget(ctx) {
    const { doc, state, mount, timers } = ctx;
    let clockTimer = null;
    let timeEl = null;
    let dateEl = null;
    let timeFormat = null;
    let dateFormat = null;

    function rebuildFormatters() {
        const IntlCtor = ctx.Intl || Intl;
        timeFormat = new IntlCtor.DateTimeFormat(state.locale, { hour: '2-digit', minute: '2-digit' });
        dateFormat = new IntlCtor.DateTimeFormat(state.locale, { weekday: 'long', day: '2-digit', month: 'long' });
    }

    function tick() {
        const DateCtor = ctx.Date || Date;
        const now = new DateCtor();
        if (timeEl) timeEl.textContent = timeFormat.format(now);
        if (dateEl) dateEl.textContent = dateFormat.format(now);
    }

    function scheduleTick() {
        if (clockTimer != null) timers.clearTimeout(clockTimer);
        clockTimer = null;
        if (doc.hidden) return;
        tick();
        const DateCtor = ctx.Date || Date;
        const now = new DateCtor();
        const next = (Math.floor(now.getTime() / 60000) + 1) * 60000;
        clockTimer = timers.setTimeout(scheduleTick, next - now.getTime());
    }

    function start() {
        mount('<div class="widget-value" id="clock-time">--:--</div>' +
            (ctx.size === 'mini' ? '' : '<div class="widget-muted" id="clock-date">--</div>'));
        timeEl = doc.getElementById('clock-time');
        dateEl = doc.getElementById('clock-date');
        rebuildFormatters();
        scheduleTick();
    }

    return {
        start,
        onVisibilityChange() {
            scheduleTick();
        },
        onLocaleChange() {
            // Re-format in place without rebuilding chrome or spawning a duplicate timer.
            rebuildFormatters();
            tick();
        },
        dispose() {
            if (clockTimer != null) timers.clearTimeout(clockTimer);
            clockTimer = null;
        },
    };
}

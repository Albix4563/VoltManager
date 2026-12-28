export function createCalendarWidget(ctx) {
    const { doc, state, mount, timers } = ctx;
    let dateTimer = null;

    function renderMini() {
        const IntlCtor = ctx.Intl || Intl;
        const DateCtor = ctx.Date || Date;
        const now = new DateCtor();
        const wd = doc.getElementById('calendar-mini-weekday');
        const dy = doc.getElementById('calendar-mini-day');
        const mo = doc.getElementById('calendar-mini-month');
        if (wd) wd.textContent = new IntlCtor.DateTimeFormat(state.locale, { weekday: 'long' }).format(now);
        if (dy) dy.textContent = new IntlCtor.DateTimeFormat(state.locale, { day: '2-digit' }).format(now);
        if (mo) mo.textContent = new IntlCtor.DateTimeFormat(state.locale, { month: 'long', year: 'numeric' }).format(now);
    }

    function renderFull() {
        const IntlCtor = ctx.Intl || Intl;
        const DateCtor = ctx.Date || Date;
        const now = new DateCtor();
        const title = doc.getElementById('calendar-title');
        const head = doc.getElementById('calendar-head');
        const grid = doc.getElementById('calendar-grid');
        if (!title || !head || !grid) return;

        title.textContent = new IntlCtor.DateTimeFormat(state.locale, { month: 'long', year: 'numeric' }).format(now);

        const monday = new DateCtor(2026, 0, 5);
        head.innerHTML = '';
        const wdFmt = new IntlCtor.DateTimeFormat(state.locale, { weekday: 'short' });
        for (let i = 0; i < 7; i++) {
            const d = new DateCtor(monday);
            d.setDate(monday.getDate() + i);
            const span = doc.createElement('span');
            span.textContent = wdFmt.format(d).slice(0, 2);
            head.appendChild(span);
        }

        const first = new DateCtor(now.getFullYear(), now.getMonth(), 1);
        const offset = (first.getDay() + 6) % 7;
        const start = new DateCtor(first);
        start.setDate(first.getDate() - offset);
        grid.innerHTML = '';
        for (let i = 0; i < 42; i++) {
            const d = new DateCtor(start);
            d.setDate(start.getDate() + i);
            const cell = doc.createElement('div');
            cell.className = 'calendar-day';
            if (d.getMonth() !== now.getMonth()) cell.classList.add('is-muted');
            if (d.toDateString() === now.toDateString()) cell.classList.add('is-today');
            cell.textContent = d.getDate();
            grid.appendChild(cell);
        }
    }

    function tick() {
        if (ctx.size === 'mini') renderMini();
        else renderFull();
    }

    function scheduleTick() {
        if (dateTimer != null) timers.clearTimeout(dateTimer);
        dateTimer = null;
        if (doc.hidden) return;
        tick();
        const DateCtor = ctx.Date || Date;
        const now = new DateCtor();
        const next = new DateCtor(now.getFullYear(), now.getMonth(), now.getDate() + 1).getTime();
        dateTimer = timers.setTimeout(scheduleTick, next - now.getTime());
    }

    function start() {
        if (ctx.size === 'mini') {
            mount('<div class="calendar-mini"><div class="widget-muted" id="calendar-mini-weekday">--</div><div class="calendar-mini-day" id="calendar-mini-day">--</div><div class="widget-muted" id="calendar-mini-month">--</div></div>');
        } else {
            mount('<div class="widget-muted" id="calendar-title"></div><div class="calendar-head" id="calendar-head"></div><div class="calendar-grid" id="calendar-grid"></div>');
        }
        scheduleTick();
    }

    return {
        start,
        onVisibilityChange: scheduleTick,
        onLocaleChange: tick,
        dispose() {
            if (dateTimer != null) timers.clearTimeout(dateTimer);
            dateTimer = null;
        },
    };
}

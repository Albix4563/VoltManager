import { esc, mb, pct } from '../chrome.js';

export function renderProcesses(list, { doc = document, win = typeof window !== 'undefined' ? window : null, size = 'medium' } = {}) {
    const host = doc.getElementById('proc-list');
    if (!host) return;
    const rows = Array.isArray(list) ? list : [];
    if (rows.length === 0) {
        host.innerHTML = '<p class="widget-muted" data-i18n="widget_processes_empty">Waiting for process data.</p>';
        if (win?.I18n?.apply) win.I18n.apply();
        return;
    }
    const cpus = rows.map((p) => pct(p.cpuPercent));
    host.innerHTML = rows.map((p) => {
        const cpu = pct(p.cpuPercent);
        const name = (p.name || '?') + (p.instances > 1 ? ' ×' + p.instances : '');
        return '<div class="proc-row" role="listitem">' +
            '<span class="proc-name" title="' + esc(name) + '">' + esc(name) + '</span>' +
            (size === 'mini' ? '' : '<span class="proc-ram">' + mb(p.ramMb) + '</span>') +
            '<strong class="proc-cpu">' + (cpu < 10 ? cpu.toFixed(1) : Math.round(cpu)) + '%</strong>' +
            '<div class="proc-bar" aria-hidden="true"><span></span></div>' +
            '</div>';
    }).join('');
    const bars = host.querySelectorAll('.proc-bar > span');
    cpus.forEach((cpu, index) => {
        if (bars[index]) bars[index].style.width = cpu + '%';
    });
}

export function createProcessesWidget(ctx) {
    const { doc, win, Host, mount, polling, size } = ctx;

    async function poll() {
        const count = size === 'mini' ? 3 : size === 'large' ? 8 : 5;
        renderProcesses(await Host.call('getTopProcesses', { count }), { doc, win, size });
    }

    return {
        start() {
            mount('<div class="proc-list" id="proc-list" role="list"></div>');
            polling.sync();
        },
        poll,
        onLocaleChange() {
            if (win?.I18n?.apply) win.I18n.apply();
        },
    };
}

import { pct } from '../chrome.js';

function statHtml(label, id) {
    return '<div class="widget-stat"><label>' + label + '</label><strong id="' + id + '">--</strong><div class="widget-bar"><span id="' + id + '-bar"></span></div></div>';
}

export function createUsageWidget(ctx) {
    const { doc, Host, mount } = ctx;

    function setStat(id, value) {
        const valueEl = doc.getElementById(id);
        const bar = doc.getElementById(id + '-bar');
        if (!valueEl || !bar) return;
        if (value == null) {
            if (valueEl.textContent !== 'N/D') valueEl.textContent = 'N/D';
            if (bar.style.width !== '0%') bar.style.width = '0%';
            return;
        }
        const v = pct(value);
        const text = Math.round(v) + '%';
        const width = v + '%';
        if (valueEl.textContent !== text) valueEl.textContent = text;
        if (bar.style.width !== width) bar.style.width = width;
    }

    function render(m) {
        if (!m) return;
        setStat('usage-cpu', m.cpu);
        setStat('usage-gpu', m.gpuAvailable ? m.gpu : null);
        setStat('usage-ram', m.ramPct);
        setStat('usage-disk', m.disk);
    }

    return {
        start() {
            mount(
                '<div class="widget-grid">' +
                statHtml('CPU', 'usage-cpu') +
                statHtml('RAM', 'usage-ram') +
                (ctx.size === 'mini' ? '' : statHtml('GPU', 'usage-gpu') + statHtml('Disk', 'usage-disk')) +
                '</div>'
            );
            Host.on('metrics', render);
        },
    };
}

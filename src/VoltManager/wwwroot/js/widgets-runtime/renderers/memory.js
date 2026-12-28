import { gb, pct, setText } from '../chrome.js';

export function createMemoryWidget(ctx) {
    const { doc, win, Host, mount, polling, size } = ctx;

    function render(m) {
        if (!m) return;
        const used = pct(m.inUsePct);
        const standby = Math.min(100 - used, pct(m.standbyPct));
        setText(doc, 'memory-pct', Math.round(used) + '%');
        setText(doc, 'memory-detail', gb(m.inUseGb) + ' / ' + gb(m.totalGb));
        setText(doc, 'memory-standby', gb(m.standbyGb));
        setText(doc, 'memory-free', gb(m.freeGb));
        const bar = doc.getElementById('memory-bar');
        const standbyBar = doc.getElementById('memory-standby-bar');
        if (bar) bar.style.width = used + '%';
        if (standbyBar) standbyBar.style.width = standby + '%';
    }

    async function poll() {
        render(await Host.call('getMemoryStatus'));
    }

    return {
        start() {
            mount(
                '<div class="memory-head"><strong class="memory-pct" id="memory-pct">--</strong>' +
                '<span class="widget-muted memory-detail" id="memory-detail">--</span></div>' +
                '<div class="memory-bar" aria-hidden="true"><span class="memory-used" id="memory-bar"></span><span class="memory-standby" id="memory-standby-bar"></span></div>' +
                (size === 'mini' ? '' :
                    '<div class="power-row"><span class="widget-muted memory-key memory-key-standby" data-i18n="widget_memory_standby">Standby</span><strong id="memory-standby">--</strong></div>' +
                    (size === 'large' ? '<div class="power-row"><span class="widget-muted memory-key" data-i18n="widget_memory_free">Free</span><strong id="memory-free">--</strong></div>' : ''))
            );
            polling.sync();
        },
        poll,
        onLocaleChange() {
            if (win?.I18n?.apply) win.I18n.apply();
        },
    };
}

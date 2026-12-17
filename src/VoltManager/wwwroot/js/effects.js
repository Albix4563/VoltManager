// Draw the latest sample once. No count-up loop, compositor promotion or pointer tracking.
(function () {
    function number(el, value, { suffix = '', decimals = 0, signed = false } = {}) {
        if (!el) return;
        const text = (signed && value > 0 ? '+' : '') + value.toFixed(decimals) + suffix;
        if (el.textContent !== text) el.textContent = text;
    }
    function bar(el, value) {
        if (!el) return;
        const width = Math.max(0, Math.min(100, value)) + '%';
        if (el.style.width !== width) el.style.width = width;
    }
    function ring(el, label, value) {
        if (!el) return;
        const pct = Math.max(0, Math.min(100, value));
        const offset = (251.2 * (1 - pct / 100)).toFixed(1);
        if (el.style.strokeDashoffset !== offset) el.style.strokeDashoffset = offset;
        const stroke = pct >= 90 ? 'var(--vm-load-high)' : pct >= 72 ? 'var(--vm-load-mid)' : 'var(--vm-accent)';
        if (el.style.stroke !== stroke) el.style.stroke = stroke;
        number(label, pct, { suffix: '%' });
    }
    window.VoltFx = { animateNumber: number, animateBar: bar, animateRing: ring };
})();

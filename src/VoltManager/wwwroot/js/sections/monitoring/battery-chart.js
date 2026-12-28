/**
 * Battery history sparkline and source-strip renderer using pooled DOM slots.
 * Avoids rebuilding up to 2,880 HTML string spans on every update.
 */
(function () {
    const VIEWBOX_W = 100;
    const VIEWBOX_H = 32;
    const PAD_Y = 2;

    const stripPool = [];
    let lastLinePath = '';
    let lastAreaPath = '';
    let lastWattPath = '';

    function t(key) {
        return window.I18n && I18n.t ? I18n.t(key) : key;
    }

    function setText(el, value) {
        if (el && el.textContent !== value) el.textContent = value;
    }

    function setAttr(el, name, value) {
        if (el && el.getAttribute(name) !== value) el.setAttribute(name, value);
    }

    function getElements() {
        return {
            range: document.getElementById('battery-history-range'),
            current: document.getElementById('battery-history-current'),
            stats: document.getElementById('battery-history-stats'),
            line: document.getElementById('battery-history-line'),
            area: document.getElementById('battery-history-area'),
            wattLine: document.getElementById('battery-history-watt-line'),
            strip: document.getElementById('battery-history-source-strip'),
        };
    }

    function syncSourceStrip(strip, samples) {
        if (!strip) return;
        const needed = samples.length;
        const acLabel = t('battery_history_ac');
        const dcLabel = t('battery_history_dc');

        // Grow pool once with a DocumentFragment so layout runs only once.
        if (stripPool.length < needed) {
            const frag = document.createDocumentFragment();
            for (let i = stripPool.length; i < needed; i++) {
                const slot = document.createElement('span');
                slot.className = 'battery-source-seg';
                slot.setAttribute('role', 'presentation');
                stripPool.push(slot);
                frag.appendChild(slot);
            }
            strip.appendChild(frag);
        }

        // Reuse existing pooled nodes in place, toggling state classes & ARIA titles.
        for (let i = 0; i < stripPool.length; i++) {
            const slot = stripPool[i];
            if (i < needed) {
                const isAc = !!samples[i].ac;
                const label = isAc ? acLabel : dcLabel;
                if (slot.hidden) slot.hidden = false;
                if (slot.classList.contains('is-ac') !== isAc) slot.classList.toggle('is-ac', isAc);
                if (slot.classList.contains('is-dc') === isAc) slot.classList.toggle('is-dc', !isAc);
                if (slot.title !== label) slot.title = label;
                setAttr(slot, 'aria-label', label);
            } else if (!slot.hidden) {
                slot.hidden = true;
            }
        }
    }

    function buildChargePath(pts, mapX, mapY) {
        let d = '';
        for (let i = 0; i < pts.length; i++) {
            const pt = pts[i];
            d += (i === 0 ? 'M' : 'L') + mapX(pt.t).toFixed(2) + ' ' + mapY(pt.pct).toFixed(2) + ' ';
        }
        return d.trim();
    }

    function buildWattPath(pts, mapX, maxAbsW) {
        let path = '';
        let started = false;
        const halfH = VIEWBOX_H / 2;
        const amp = halfH - PAD_Y;
        for (let i = 0; i < pts.length; i++) {
            const sample = pts[i];
            if (sample.w == null) {
                started = false;
                continue;
            }
            const value = Number(sample.w);
            if (!Number.isFinite(value)) {
                started = false;
                continue;
            }
            const yW = halfH - (value / maxAbsW) * amp;
            path += (started ? 'L' : 'M') + mapX(sample.t).toFixed(2) + ' ' + yW.toFixed(2) + ' ';
            started = true;
        }
        return path.trim();
    }

    function computeStats(pts) {
        let min = pts[0].pct;
        let max = pts[0].pct;
        let maxAbsW = 1;
        let dischargeSum = 0;
        let dischargeCount = 0;

        for (let i = 0; i < pts.length; i++) {
            const pt = pts[i];
            if (pt.pct < min) min = pt.pct;
            if (pt.pct > max) max = pt.pct;
            if (pt.w != null) {
                const w = Number(pt.w);
                if (Number.isFinite(w)) {
                    const absW = Math.abs(w);
                    if (absW > maxAbsW) maxAbsW = absW;
                    if (w < 0) {
                        dischargeSum += absW;
                        dischargeCount++;
                    }
                }
            }
        }

        return {
            min,
            max,
            maxAbsW,
            avgDischargeW: dischargeCount ? dischargeSum / dischargeCount : null,
        };
    }

    function render(pts, requestedHours) {
        const els = getElements();
        const t0 = pts[0].t;
        const t1 = pts[pts.length - 1].t;
        const span = Math.max(1, t1 - t0);
        const usableH = VIEWBOX_H - PAD_Y * 2;
        const mapX = (ts) => (ts - t0) / span * VIEWBOX_W;
        const mapY = (pct) => VIEWBOX_H - PAD_Y - (pct / 100) * usableH;

        const stats = computeStats(pts);
        const linePath = buildChargePath(pts, mapX, mapY);
        const areaPath = linePath + ' L' + VIEWBOX_W.toFixed(2) + ' ' + VIEWBOX_H + ' L0 ' + VIEWBOX_H + ' Z';
        const wattPath = buildWattPath(pts, mapX, stats.maxAbsW);

        if (els.line && linePath !== lastLinePath) {
            lastLinePath = linePath;
            els.line.setAttribute('d', linePath);
        }
        if (els.area && areaPath !== lastAreaPath) {
            lastAreaPath = areaPath;
            els.area.setAttribute('d', areaPath);
        }
        if (els.wattLine && wattPath !== lastWattPath) {
            lastWattPath = wattPath;
            els.wattLine.setAttribute('d', wattPath);
        }

        syncSourceStrip(els.strip, pts);

        setText(els.current, pts[pts.length - 1].pct + '%');
        if (els.range) {
            const formatted = window.VoltManagerBatteryHistory?.formatSelectedWindow
                ? window.VoltManagerBatteryHistory.formatSelectedWindow(requestedHours)
                : requestedHours + 'h';
            setText(els.range, t('battery_history_window').replace('{span}', formatted));
        }

        if (els.stats) {
            const avgPart = stats.avgDischargeW != null
                ? ' · ' + t('battery_history_avg_power') + ' ' + stats.avgDischargeW.toFixed(1) + ' W'
                : '';
            setText(
                els.stats,
                t('battery_history_min') + ' ' + stats.min + '% · ' +
                t('battery_history_max') + ' ' + stats.max + '% · ' +
                pts.length + ' ' + t('battery_history_samples') + avgPart
            );
        }
    }

    function reset() {
        lastLinePath = '';
        lastAreaPath = '';
        lastWattPath = '';
        for (let i = 0; i < stripPool.length; i++) {
            stripPool[i].hidden = true;
        }
    }

    window.VoltBatteryChart = { render, reset };
})();

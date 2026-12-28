import { esc, pct, setText, translate } from '../chrome.js';

const POINTER_REFRESH_MIN_MS = 1000;

export function createBrightnessWidget(ctx) {
    const { doc, win, Host, mount, timers } = ctx;
    let brightnessTimer = null;
    let brightnessDragging = false;
    let lastReadAt = 0;

    function reflectBrightness(value) {
        setText(doc, 'brightness-icon', value < 34 ? 'brightness_low' : value < 67 ? 'brightness_medium' : 'brightness_high');
        setText(doc, 'brightness-value', Math.round(value) + '%');
        const slider = doc.getElementById('brightness-slider');
        if (slider && slider.style && typeof slider.style.setProperty === 'function') {
            slider.style.setProperty('--fill', Math.round(value) + '%');
        }
    }

    function applyBrightness(state) {
        const supported = !!(state && state.supported && state.percent != null);
        doc.getElementById('brightness-control')?.classList.toggle('hidden', !supported);
        doc.getElementById('brightness-unsupported')?.classList.toggle('hidden', supported);
        if (!supported || brightnessDragging) return;
        const value = Math.round(pct(state.percent));
        const slider = doc.getElementById('brightness-slider');
        if (slider) slider.value = String(value);
        reflectBrightness(value);
    }

    async function readBrightness() {
        if (brightnessDragging || doc.hidden) return;
        lastReadAt = (ctx.Date || Date).now();
        try {
            applyBrightness(await Host.call('getDisplayBrightness'));
        } catch { }
    }

    function handlePointerEnter() {
        const now = (ctx.Date || Date).now();
        if (now - lastReadAt < POINTER_REFRESH_MIN_MS) return;
        void readBrightness();
    }

    async function commitBrightness() {
        brightnessTimer = null;
        const slider = doc.getElementById('brightness-slider');
        if (!slider) return;
        let state = null;
        try {
            state = await Host.call('setDisplayBrightness', { percent: Number(slider.value) });
        } catch { }
        // A newer drag may have started while the call was in flight.
        if (brightnessTimer != null) return;
        brightnessDragging = false;
        if (state) applyBrightness(state);
        else await readBrightness();
    }

    function start() {
        const label = esc(translate(win, 'widget_brightness', 'Brightness'));
        mount(
            '<div class="brightness-control" id="brightness-control">' +
            '<span class="material-symbols-outlined brightness-icon" id="brightness-icon" aria-hidden="true">brightness_medium</span>' +
            '<input class="brightness-slider" id="brightness-slider" type="range" min="0" max="100" step="1" value="50" aria-label="' + label + '">' +
            '<strong class="brightness-value" id="brightness-value">--</strong>' +
            '</div>' +
            '<p class="widget-muted brightness-unsupported hidden" id="brightness-unsupported" data-i18n="widget_brightness_unsupported">This display does not support brightness control.</p>'
        );

        const slider = doc.getElementById('brightness-slider');
        slider?.addEventListener('input', () => {
            brightnessDragging = true;
            reflectBrightness(Number(slider.value));
            if (brightnessTimer != null) timers.clearTimeout(brightnessTimer);
            brightnessTimer = timers.setTimeout(commitBrightness, 150);
        });
        slider?.addEventListener('change', () => {
            if (brightnessTimer != null) timers.clearTimeout(brightnessTimer);
            void commitBrightness();
        });
        doc.getElementById('brightness-control')?.addEventListener('pointerenter', handlePointerEnter);

        if (Host.available) void readBrightness();
    }

    return {
        start,
        onVisibilityChange() {
            void readBrightness();
        },
        onLocaleChange() {
            if (win?.I18n?.apply) win.I18n.apply();
            const slider = doc.getElementById('brightness-slider');
            if (slider) slider.setAttribute('aria-label', translate(win, 'widget_brightness', 'Brightness'));
        },
        dispose() {
            if (brightnessTimer != null) timers.clearTimeout(brightnessTimer);
            brightnessTimer = null;
        },
    };
}

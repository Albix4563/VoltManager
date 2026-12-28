/**
 * Global keyboard shortcuts settings card and registration status listener.
 */
(function () {
    if (!window.VoltSettingsCore) return;

    const { lt, setToggle } = window.VoltSettingsCore;

    const hotkeyFields = [
        ['powerSaver', 'hotkeySaver'],
        ['balanced', 'hotkeyBalanced'],
        ['performance', 'hotkeyPerformance'],
        ['auto', 'hotkeyAuto'],
        ['keepAwakeToggle', 'hotkeyKeepAwake'],
    ];

    function normalizeGlobalHotkeys(settings) {
        const defaults = {
            enabled: false,
            powerSaver: 'Ctrl+Alt+1',
            balanced: 'Ctrl+Alt+2',
            performance: 'Ctrl+Alt+3',
            auto: 'Ctrl+Alt+0',
            keepAwakeToggle: 'Ctrl+Alt+K',
        };
        if (!settings.globalHotkeys) settings.globalHotkeys = Object.assign({}, defaults);
        const cfg = settings.globalHotkeys;
        cfg.enabled = cfg.enabled === true;
        hotkeyFields.forEach(([field]) => {
            if (!cfg[field] || !String(cfg[field]).trim()) cfg[field] = defaults[field];
            else cfg[field] = String(cfg[field]).trim();
        });
        return cfg;
    }

    function refreshLabels() {
        const title = document.getElementById('global-hotkeys-title');
        const sub = document.getElementById('global-hotkeys-sub');
        const main = document.getElementById('global-hotkeys-enabled-label');
        const mainSub = document.getElementById('global-hotkeys-enabled-sub');
        const hint = document.getElementById('global-hotkeys-hint');
        if (title) title.textContent = lt('hotkeysTitle');
        if (sub) sub.textContent = lt('hotkeysSub');
        if (main) main.textContent = lt('hotkeysEnabled');
        if (mainSub) mainSub.textContent = lt('hotkeysEnabledSub');
        if (hint) hint.textContent = lt('hotkeyHint');
        hotkeyFields.forEach(([field, key]) => {
            const label = document.querySelector('[data-hotkey-label="' + field + '"]');
            if (label) label.textContent = lt(key);
        });
    }

    function renderGlobalHotkeys(settings) {
        const cfg = normalizeGlobalHotkeys(settings);
        const toggle = document.getElementById('toggle-global-hotkeys');
        setToggle(toggle, cfg.enabled);
        toggle?.setAttribute('aria-checked', cfg.enabled ? 'true' : 'false');
        hotkeyFields.forEach(([field]) => {
            const input = document.querySelector('[data-hotkey-field="' + field + '"]');
            if (input && document.activeElement !== input) input.value = cfg[field];
        });
    }

    function capturedGesture(event) {
        const key = String(event.key || '');
        if (['Control', 'Alt', 'Shift', 'Meta'].includes(key)) return null;
        const simple = /^[a-z0-9]$/i.test(key) ? key.toUpperCase() : (/^F(?:[1-9]|1[0-2])$/i.test(key) ? key.toUpperCase() : '');
        if (!simple || !(event.ctrlKey || event.altKey || event.shiftKey || event.metaKey)) return '';
        const parts = [];
        if (event.ctrlKey) parts.push('Ctrl');
        if (event.altKey) parts.push('Alt');
        if (event.shiftKey) parts.push('Shift');
        if (event.metaKey) parts.push('Win');
        parts.push(simple);
        return parts.join('+');
    }

    function mountGlobalHotkeysUi(settings) {
        if (document.getElementById('pref-global-hotkeys')) {
            renderGlobalHotkeys(settings);
            refreshLabels();
            return;
        }

        const target = document.getElementById('vm-settings-shortcuts') || document.getElementById('pref-tray')?.parentElement;
        if (!target) return;
        const rows = hotkeyFields.map(([field]) =>
            '<label class="flex items-center justify-between gap-md rounded-xl border border-white/10 bg-surface-container-low/40 px-3 py-2">' +
            '<span class="text-label-md text-on-surface" data-hotkey-label="' + field + '"></span>' +
            '<input readonly data-hotkey-field="' + field + '" class="w-36 max-w-[45%] bg-surface-container-lowest/70 text-secondary-container font-mono border border-white/10 rounded-lg py-2 px-3 text-label-md text-center focus:outline-none focus:border-secondary-container cursor-pointer" />' +
            '</label>').join('');

        const rowClass = target.id === 'vm-settings-shortcuts' ? 'vm-legacy-embedded vm-settings-row' : 'mt-md';
        target.insertAdjacentHTML('beforeend',
            '<div class="glass-panel rounded-xl p-lg ' + rowClass + '" id="pref-global-hotkeys">' +
            '<div class="flex flex-col sm:flex-row sm:items-start justify-between gap-md">' +
            '<div><h3 class="text-title-lg text-on-surface" id="global-hotkeys-title"></h3><p class="text-label-sm text-on-surface-variant mt-1" id="global-hotkeys-sub"></p></div>' +
            '<div class="mini-toggle shrink-0" id="toggle-global-hotkeys" role="switch" tabindex="0" aria-checked="false"><div class="mini-toggle-knob"></div></div>' +
            '</div>' +
            '<div class="mt-md"><p class="text-body-md text-on-surface" id="global-hotkeys-enabled-label"></p><p class="text-label-sm text-on-surface-variant" id="global-hotkeys-enabled-sub"></p></div>' +
            '<div class="grid grid-cols-1 sm:grid-cols-2 gap-sm mt-md">' + rows + '</div>' +
            '<p class="text-label-sm text-on-surface-variant mt-md" id="global-hotkeys-hint"></p>' +
            '<p class="text-label-sm text-secondary-container mt-xs" id="global-hotkeys-status"></p>' +
            '</div>');

        const toggle = document.getElementById('toggle-global-hotkeys');
        const flip = () => {
            const cfg = normalizeGlobalHotkeys(settings);
            cfg.enabled = !cfg.enabled;
            renderGlobalHotkeys(settings);
            window.__voltSettings?.save?.();
        };
        toggle?.addEventListener('click', flip);
        toggle?.addEventListener('keydown', event => {
            if (event.key !== 'Enter' && event.key !== ' ') return;
            event.preventDefault();
            flip();
        });

        document.querySelectorAll('[data-hotkey-field]').forEach(input => {
            input.addEventListener('keydown', event => {
                event.preventDefault();
                event.stopPropagation();
                const gesture = capturedGesture(event);
                if (gesture == null) return;
                const status = document.getElementById('global-hotkeys-status');
                if (!gesture) {
                    if (status) status.textContent = lt('hotkeyInvalid');
                    return;
                }
                const cfg = normalizeGlobalHotkeys(settings);
                cfg[input.dataset.hotkeyField] = gesture;
                input.value = gesture;
                if (status) status.textContent = '';
                window.__voltSettings?.save?.();
            });
        });

        renderGlobalHotkeys(settings);
        refreshLabels();
    }

    if (window.Host && Host.available && Host.on) {
        Host.on('globalHotkeysChanged', data => {
            const status = document.getElementById('global-hotkeys-status');
            if (!status) return;
            const values = Object.values((data && data.registrations) || {});
            status.textContent = values.length ? values.filter(Boolean).length + '/' + values.length + ' ' + lt('hotkeyRegistered') : '';
        });
    }

    window.VoltSettingsHotkeys = {
        normalizeGlobalHotkeys,
        refreshLabels,
        renderGlobalHotkeys,
        capturedGesture,
        mountGlobalHotkeysUi,
    };
})();

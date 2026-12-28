/**
 * Preset and custom color theme chooser modal with focus trap and live host preview.
 */
(function () {
    if (!window.VoltSettingsCore) return;

    const { tr } = window.VoltSettingsCore;

    const themeLabelKeys = {
        blue: ['set_theme_blue', 'Blu'],
        red: ['set_theme_red', 'Rosso'],
        green: ['set_theme_green', 'Verde'],
        orange: ['set_theme_orange', 'Arancione'],
        purple: ['set_theme_purple', 'Viola'],
        pink: ['set_theme_pink', 'Rosa'],
        gray: ['set_theme_gray', 'Grigio'],
        custom: ['set_theme_custom', 'Personalizzato'],
    };

    const themeChooserState = {
        open: false,
        original: null,
        selection: null,
        lastFocused: null,
        previewSequence: 0,
        saving: false,
    };

    function normalizeThemeColor(settings) {
        const custom = window.VoltTheme && VoltTheme.normalizeCustomColor
            ? VoltTheme.normalizeCustomColor(settings.customThemeColor)
            : null;
        if (custom) {
            settings.customThemeColor = custom;
            settings.themeColor = 'custom';
            return 'custom';
        }

        settings.customThemeColor = null;
        const preset = window.VoltTheme && VoltTheme.normalize
            ? VoltTheme.normalize(settings.themeColor)
            : 'blue';
        settings.themeColor = preset;
        return preset;
    }

    function themeLabel(themeColor, customColor) {
        const entry = themeLabelKeys[themeColor] || themeLabelKeys.blue;
        const label = tr(entry[0], entry[1]);
        return themeColor === 'custom' && customColor ? label + ' · ' + customColor : label;
    }

    function setThemeUi(themeColor, palette, customColor) {
        const normalized = window.VoltTheme && VoltTheme.apply
            ? VoltTheme.apply(themeColor, palette)
            : 'blue';
        const resolvedPalette = palette
            || (window.__voltThemeCatalog && window.__voltThemeCatalog[normalized])
            || null;
        const swatch = document.getElementById('theme-current-swatch');
        if (swatch && resolvedPalette && resolvedPalette.primary) {
            swatch.style.background = resolvedPalette.primary;
        }
        const label = document.getElementById('theme-current-label');
        if (label) label.textContent = themeLabel(normalized, customColor);
        return normalized;
    }

    function cloneThemeState(state) {
        if (!state || !state.palette) return null;
        return {
            themeColor: state.themeColor === 'custom'
                ? 'custom'
                : (window.VoltTheme && VoltTheme.normalize ? VoltTheme.normalize(state.themeColor) : 'blue'),
            customColor: state.customColor || null,
            palette: Object.assign({}, state.palette),
        };
    }

    function currentThemeState(settings) {
        const nativeState = cloneThemeState(window.__voltThemeState);
        if (nativeState) return nativeState;

        const themeColor = normalizeThemeColor(settings);
        const palette = window.__voltThemeCatalog && window.__voltThemeCatalog[themeColor];
        return palette ? { themeColor, customColor: settings.customThemeColor || null, palette: Object.assign({}, palette) } : null;
    }

    function setThemeChooserValidation(valid, normalized, message) {
        const input = document.getElementById('theme-custom-input');
        const status = document.getElementById('theme-custom-status');
        if (input) input.setAttribute('aria-invalid', valid ? 'false' : 'true');
        if (status) {
            status.classList.toggle('is-valid', !!valid);
            status.textContent = message || (valid && normalized
                ? tr('theme_picker_hex_valid', 'Normalizzato: {color}').replace('{color}', normalized)
                : '');
        }
    }

    function syncThemeChooserSelection() {
        const selection = themeChooserState.selection || { themeColor: 'blue', customColor: null };
        document.querySelectorAll('[data-theme-choice]').forEach(button => {
            const selected = selection.themeColor !== 'custom'
                && button.dataset.themeChoice === selection.themeColor;
            button.setAttribute('aria-checked', selected ? 'true' : 'false');
        });
        const customPanel = document.getElementById('theme-custom-panel');
        if (customPanel) customPanel.dataset.selected = selection.themeColor === 'custom' ? 'true' : 'false';
        const customSwatch = document.getElementById('theme-custom-swatch');
        if (customSwatch && selection.customColor) customSwatch.style.background = selection.customColor;
        const apply = document.getElementById('theme-chooser-apply');
        if (apply) apply.disabled = selection.themeColor === 'custom' && !selection.customColor;
    }

    function previewThemeSelection(selection) {
        if (themeChooserState.saving || !window.Host || !Host.available) return;
        themeChooserState.selection = selection;
        syncThemeChooserSelection();
        const requestId = ++themeChooserState.previewSequence;

        if (selection.themeColor !== 'custom') {
            const localPalette = window.__voltThemeCatalog && window.__voltThemeCatalog[selection.themeColor];
            if (localPalette) setThemeUi(selection.themeColor, localPalette, null);
        }

        const payload = selection.themeColor === 'custom'
            ? { themeColor: 'custom', customColor: selection.customColor }
            : { themeColor: selection.themeColor };
        Host.call('previewThemeColor', payload)
            .then(data => {
                if (!themeChooserState.open || requestId !== themeChooserState.previewSequence) return;
                if (!data || !data.themeColor || !data.palette) return;
                themeChooserState.selection = {
                    themeColor: data.themeColor,
                    customColor: data.customColor || null,
                };
                setThemeUi(data.themeColor, data.palette, data.customColor || null);
                syncThemeChooserSelection();
            })
            .catch(error => {
                if (!themeChooserState.open || requestId !== themeChooserState.previewSequence) return;
                console.error('previewThemeColor failed', error);
                if (selection.themeColor === 'custom') {
                    setThemeChooserValidation(false, null, tr('theme_picker_preview_error', 'Impossibile mostrare l’anteprima.'));
                }
            });
    }

    function choosePresetTheme(themeColor) {
        if (themeChooserState.saving) return;
        const normalized = window.VoltTheme && VoltTheme.normalize
            ? VoltTheme.normalize(themeColor)
            : 'blue';
        setThemeChooserValidation(true, null, '');
        previewThemeSelection({ themeColor: normalized, customColor: null });
    }

    function handleCustomThemeInput() {
        if (themeChooserState.saving) return;
        const input = document.getElementById('theme-custom-input');
        if (!input) return;
        const normalized = window.VoltTheme && VoltTheme.normalizeCustomColor
            ? VoltTheme.normalizeCustomColor(input.value)
            : null;
        themeChooserState.selection = { themeColor: 'custom', customColor: normalized };
        syncThemeChooserSelection();
        if (!normalized) {
            themeChooserState.previewSequence++;
            const original = themeChooserState.original;
            if (original) setThemeUi(original.themeColor, original.palette, original.customColor);
            setThemeChooserValidation(false, null, tr('theme_picker_hex_invalid', 'Usa #RGB, #RGBA o #RRGGBB.'));
            return;
        }

        setThemeChooserValidation(true, normalized);
        previewThemeSelection({ themeColor: 'custom', customColor: normalized });
    }

    function closeThemeChooser(restorePreview) {
        const overlay = document.getElementById('theme-chooser-overlay');
        if (!overlay || !themeChooserState.open) return;
        if (restorePreview && themeChooserState.saving) return;
        themeChooserState.open = false;
        themeChooserState.previewSequence++;

        if (restorePreview && themeChooserState.original) {
            const original = themeChooserState.original;
            setThemeUi(original.themeColor, original.palette, original.customColor);
        }

        overlay.classList.remove('is-open');
        overlay.hidden = true;
        const focusTarget = themeChooserState.lastFocused;
        themeChooserState.original = null;
        themeChooserState.selection = null;
        themeChooserState.lastFocused = null;
        if (focusTarget && typeof focusTarget.focus === 'function') focusTarget.focus();
    }

    function openThemeChooser(settings) {
        const overlay = document.getElementById('theme-chooser-overlay');
        if (!overlay || themeChooserState.open) return;
        const state = currentThemeState(settings);
        if (!state) return;

        themeChooserState.open = true;
        themeChooserState.original = cloneThemeState(state);
        themeChooserState.selection = {
            themeColor: state.themeColor,
            customColor: state.customColor || null,
        };
        themeChooserState.lastFocused = document.activeElement;

        const input = document.getElementById('theme-custom-input');
        if (input) input.value = state.customColor || settings.customThemeColor || '';
        setThemeChooserValidation(true, state.customColor || null, '');
        syncThemeChooserSelection();
        overlay.hidden = false;
        overlay.classList.add('is-open');

        const focusTarget = state.themeColor === 'custom'
            ? input
            : overlay.querySelector('[data-theme-choice="' + state.themeColor + '"]');
        (focusTarget || overlay.querySelector('.theme-chooser-close'))?.focus();
    }

    function applyThemeChooser(settings) {
        if (themeChooserState.saving || !window.Host || !Host.available) return;
        const selection = themeChooserState.selection;
        if (!selection) return;
        if (selection.themeColor === 'custom' && !selection.customColor) {
            setThemeChooserValidation(false, null, tr('theme_picker_hex_invalid', 'Usa #RGB, #RGBA o #RRGGBB.'));
            return;
        }

        const apply = document.getElementById('theme-chooser-apply');
        themeChooserState.saving = true;
        if (apply) apply.disabled = true;
        const payload = selection.themeColor === 'custom'
            ? { themeColor: 'custom', customColor: selection.customColor }
            : { themeColor: selection.themeColor };
        Host.call('setThemeColor', payload)
            .then(data => {
                if (!data || !data.themeColor || !data.palette) return;
                window.__voltThemeState = data;
                if (data.themeColor !== 'custom') {
                    window.__voltThemeCatalog = window.__voltThemeCatalog || {};
                    window.__voltThemeCatalog[data.themeColor] = data.palette;
                }
                settings.themeColor = data.themeColor;
                settings.customThemeColor = data.customColor || null;
                setThemeUi(data.themeColor, data.palette, data.customColor || null);
                themeChooserState.saving = false;
                closeThemeChooser(false);
            })
            .catch(error => {
                console.error('setThemeColor failed', error);
                setThemeChooserValidation(false, null, tr('theme_picker_apply_error', 'Impossibile applicare il tema.'));
            })
            .finally(() => {
                themeChooserState.saving = false;
                if (apply && themeChooserState.open) apply.disabled = false;
            });
    }

    function trapThemeChooserFocus(event) {
        if (!themeChooserState.open) return;
        if (event.key === 'Escape') {
            event.preventDefault();
            closeThemeChooser(true);
            return;
        }
        if (event.key !== 'Tab') return;
        const overlay = document.getElementById('theme-chooser-overlay');
        if (!overlay) return;
        const focusable = Array.from(overlay.querySelectorAll(
            'button:not([disabled]), input:not([disabled]), [tabindex]:not([tabindex="-1"])'))
            .filter(element => !element.hidden && element.getAttribute('aria-hidden') !== 'true');
        if (!focusable.length) return;
        const first = focusable[0];
        const last = focusable[focusable.length - 1];
        if (!overlay.contains(document.activeElement)) {
            event.preventDefault();
            (event.shiftKey ? last : first).focus();
            return;
        }
        if (event.shiftKey && document.activeElement === first) {
            event.preventDefault();
            last.focus();
        } else if (!event.shiftKey && document.activeElement === last) {
            event.preventDefault();
            first.focus();
        }
    }

    function ensureThemeListener() {
        if (window.__voltThemeListenerWired || !window.Host || !Host.on) return;
        window.__voltThemeListenerWired = true;
        Host.on('themeChanged', (data) => {
            if (!data || !data.themeColor || !data.palette) return;
            window.__voltThemeState = data;
            window.__voltThemeCatalog = window.__voltThemeCatalog || {};
            if (data.themeColor !== 'custom') window.__voltThemeCatalog[data.themeColor] = data.palette;
            const current = window.__voltSettings && (window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings);
            if (current) {
                current.themeColor = data.themeColor;
                current.customThemeColor = data.customColor || null;
            }
            setThemeUi(data.themeColor, data.palette, data.customColor || null);
        });
    }

    function wireThemeChooser(settings) {
        ensureThemeListener();
        const trigger = document.getElementById('theme-chooser-open');
        const overlay = document.getElementById('theme-chooser-overlay');
        if (!trigger || !overlay) return;

        const state = currentThemeState(settings);
        if (state) setThemeUi(state.themeColor, state.palette, state.customColor);
        if (trigger.dataset.wired === 'true') return;
        trigger.dataset.wired = 'true';

        trigger.addEventListener('click', () => openThemeChooser(settings));
        overlay.querySelectorAll('[data-theme-cancel]').forEach(button =>
            button.addEventListener('click', () => closeThemeChooser(true)));
        overlay.querySelectorAll('[data-theme-choice]').forEach(button =>
            button.addEventListener('click', () => choosePresetTheme(button.dataset.themeChoice)));
        document.getElementById('theme-custom-input')?.addEventListener('input', handleCustomThemeInput);
        document.getElementById('theme-chooser-apply')?.addEventListener('click', () => applyThemeChooser(settings));
        overlay.addEventListener('click', event => {
            if (event.target === overlay) closeThemeChooser(true);
        });
        overlay.addEventListener('keydown', trapThemeChooserFocus);
    }

    function refreshForLang(settings) {
        const state = currentThemeState(settings);
        if (state) setThemeUi(state.themeColor, state.palette, state.customColor);
    }

    window.VoltThemeChooser = {
        normalizeThemeColor,
        themeLabel,
        setThemeUi,
        currentThemeState,
        wireThemeChooser,
        refreshForLang,
        openThemeChooser,
        closeThemeChooser,
        applyThemeChooser,
    };
})();

/**
 * Inline 3-theme segmented selector (Midnight Blue, Black, White) and host sync.
 */
import { Host } from '../../core/bridge.js';
import { currentSettings } from '../../core/state.js';
import { publish } from '../../core/host-globals.js';
import { tr } from './core.js';

const themeOrder = ['blue', 'black', 'white'];
const themeLabelKeys = {
    blue: ['set_theme_blue', 'Blu notte'],
    black: ['set_theme_black', 'Nero'],
    white: ['set_theme_white', 'Bianco'],
};

let applySequence = 0;
const inFlightBySeq = new Map();
let lastConfirmedState = null;

function normalizeThemeKey(value) {
    return window.VoltTheme && typeof window.VoltTheme.normalize === 'function'
        ? window.VoltTheme.normalize(value)
        : (themeOrder.includes(String(value || '').trim().toLowerCase())
            ? String(value).trim().toLowerCase()
            : 'blue');
}

export function normalizeThemeColor(settings) {
    if (!settings) return 'blue';
    if ('customThemeColor' in settings) delete settings.customThemeColor;
    const preset = normalizeThemeKey(settings.themeColor);
    settings.themeColor = preset;
    return preset;
}

export function themeLabel(themeColor) {
    const key = normalizeThemeKey(themeColor);
    const entry = themeLabelKeys[key] || themeLabelKeys.blue;
    return tr(entry[0], entry[1]);
}

function syncSelectorButtons(themeColor) {
    const selectedTheme = normalizeThemeKey(themeColor);
    const buttons = document.querySelectorAll('[data-theme-choice]');
    buttons.forEach(button => {
        const selected = button.dataset.themeChoice === selectedTheme;
        button.setAttribute('aria-checked', selected ? 'true' : 'false');
        button.tabIndex = selected ? 0 : -1;
    });
}

export function setThemeUi(themeColor, palette) {
    const normalized = window.VoltTheme && typeof window.VoltTheme.apply === 'function'
        ? window.VoltTheme.apply(themeColor, palette)
        : normalizeThemeKey(themeColor);
    syncSelectorButtons(normalized);
    return normalized;
}

function cloneThemeState(state) {
    if (!state || !state.palette) return null;
    return {
        themeColor: normalizeThemeKey(state.themeColor),
        palette: Object.assign({}, state.palette),
    };
}

export function currentThemeState(settings) {
    const nativeState = cloneThemeState(window.__voltThemeState);
    if (nativeState) return nativeState;

    const themeColor = normalizeThemeColor(settings);
    const palette = window.__voltThemeCatalog && window.__voltThemeCatalog[themeColor];
    return palette ? { themeColor, palette: Object.assign({}, palette) } : null;
}

function selectTheme(settings, nextTheme) {
    const targetTheme = normalizeThemeKey(nextTheme);
    const previousState = cloneThemeState(lastConfirmedState) || currentThemeState(settings);
    if (!lastConfirmedState && previousState) lastConfirmedState = cloneThemeState(previousState);
    const requestId = ++applySequence;
    const localPalette = window.__voltThemeCatalog && window.__voltThemeCatalog[targetTheme];

    setThemeUi(targetTheme, localPalette);
    if (settings) settings.themeColor = targetTheme;

    if (!Host.available) return;
    inFlightBySeq.set(requestId, targetTheme);
    Host.call('setThemeColor', { themeColor: targetTheme })
        .then(data => {
            const current = currentSettings();
            if ((current && current !== settings) || !data || !data.themeColor || !data.palette) return;
            const confirmedTheme = normalizeThemeKey(data.themeColor);
            const normalizedState = { themeColor: confirmedTheme, palette: Object.assign({}, data.palette) };
            lastConfirmedState = cloneThemeState(normalizedState);
            const catalog = window.__voltThemeCatalog || {};
            catalog[confirmedTheme] = normalizedState.palette;
            publish('__voltThemeCatalog', catalog);
            if (requestId !== applySequence) return;
            publish('__voltThemeState', normalizedState);
            if (settings) {
                settings.themeColor = confirmedTheme;
                if ('customThemeColor' in settings) delete settings.customThemeColor;
            }
            setThemeUi(confirmedTheme, normalizedState.palette);
        })
        .catch(error => {
            if (requestId !== applySequence) return;
            console.error('setThemeColor failed', error);
            const rollbackState = cloneThemeState(lastConfirmedState) || previousState;
            if (rollbackState) {
                if (settings) settings.themeColor = rollbackState.themeColor;
                setThemeUi(rollbackState.themeColor, rollbackState.palette);
            }
        })
        .finally(() => {
            inFlightBySeq.delete(requestId);
        });
}

function handleRadioKeydown(event, settings) {
    const keys = ['ArrowRight', 'ArrowDown', 'ArrowLeft', 'ArrowUp', 'Home', 'End'];
    if (!keys.includes(event.key)) return;
    const selector = document.getElementById('theme-selector');
    if (!selector) return;
    const buttons = Array.from(selector.querySelectorAll('[data-theme-choice]'));
    if (!buttons.length) return;
    const activeIndex = Math.max(0, buttons.indexOf(event.target));
    let nextIndex = activeIndex;
    if (event.key === 'ArrowRight' || event.key === 'ArrowDown') {
        nextIndex = (activeIndex + 1) % buttons.length;
    } else if (event.key === 'ArrowLeft' || event.key === 'ArrowUp') {
        nextIndex = (activeIndex - 1 + buttons.length) % buttons.length;
    } else if (event.key === 'Home') {
        nextIndex = 0;
    } else if (event.key === 'End') {
        nextIndex = buttons.length - 1;
    }
    event.preventDefault();
    const targetButton = buttons[nextIndex];
    if (targetButton && typeof targetButton.focus === 'function') targetButton.focus();
    if (targetButton && targetButton.dataset) selectTheme(settings, targetButton.dataset.themeChoice);
}

export function wireThemeChooser(settings) {
    const selector = document.getElementById('theme-selector');
    if (!selector) return;

    const state = currentThemeState(settings);
    if (state) setThemeUi(state.themeColor, state.palette);
    else syncSelectorButtons(normalizeThemeColor(settings));

    if (selector.dataset.wired === 'true') {
        // A recovered settings snapshot takes precedence over older picker replies.
        applySequence++;
        lastConfirmedState = cloneThemeState(state);
        return;
    }
    selector.dataset.wired = 'true';

    selector.querySelectorAll('[data-theme-choice]').forEach(button => {
        button.addEventListener('click', () => selectTheme(currentSettings() ?? settings, button.dataset.themeChoice));
    });
    selector.addEventListener('keydown', event => handleRadioKeydown(event, currentSettings() ?? settings));
}

export function refreshForLang(settings) {
    const state = currentThemeState(settings);
    if (state) setThemeUi(state.themeColor, state.palette);
    else syncSelectorButtons(normalizeThemeColor(settings));
}

function isSupersededInFlightEcho(themeColor) {
    for (const [seq, target] of inFlightBySeq.entries()) {
        if (seq < applySequence && target === themeColor) return true;
    }
    return false;
}

export function initThemeChooser() {
    applySequence = 0;
    inFlightBySeq.clear();
    lastConfirmedState = cloneThemeState(window.__voltThemeState);
    if (!Host.on) return;
    Host.on('themeChanged', (data) => {
        if (!data || !data.themeColor || !data.palette) return;
        const confirmedTheme = normalizeThemeKey(data.themeColor);
        const normalizedState = { themeColor: confirmedTheme, palette: Object.assign({}, data.palette) };
        lastConfirmedState = cloneThemeState(normalizedState);
        const catalog = window.__voltThemeCatalog || {};
        catalog[confirmedTheme] = normalizedState.palette;
        publish('__voltThemeCatalog', catalog);
        if (isSupersededInFlightEcho(confirmedTheme)) return;
        publish('__voltThemeState', normalizedState);
        const current = currentSettings();
        if (current) {
            current.themeColor = confirmedTheme;
            if ('customThemeColor' in current) delete current.customThemeColor;
        }
        setThemeUi(confirmedTheme, normalizedState.palette);
    });
}

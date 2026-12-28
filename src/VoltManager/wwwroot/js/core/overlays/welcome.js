/**
 * Welcome / onboarding overlay.
 * Multi-step carousel shown only on first launch (settings.welcomeCompleted !== true).
 * Lets the user pick theme, language and local preferences up-front.
 * Re-openable from Settings via openWelcome() or transitional window.__welcome.open().
 */
import { Host } from '../bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId } from '../dom.js';
import { getSettingsStore, currentSettings } from '../state.js';
import { publish } from '../host-globals.js';

let step = 0;
let wired = false;
let overlay = null;
let steps = [];
let dots = [];
let btnBack = null;
let btnNext = null;
let btnStart = null;
let btnSkip = null;

function save() {
    const s = getSettingsStore();
    if (s && s.save) s.save();
}

function saveNow() {
    const s = getSettingsStore();
    if (s && s.saveNow) return s.saveNow();
    if (s && s.save) {
        s.save();
        return Promise.resolve();
    }
    return Promise.resolve();
}

export function isWelcomeOpen() {
    return !!overlay && !overlay.classList.contains('hidden');
}

function isLast(i) {
    return i === steps.length - 1;
}

function render() {
    steps.forEach((el) => {
        const n = Number(el.dataset.step);
        const visible = n === step;
        el.classList.toggle('hidden', !visible);
        el.classList.toggle('flex', visible);
    });
    dots.forEach((d, i) => { d.dataset.active = (i === step) ? 'true' : 'false'; });

    if (btnBack) btnBack.classList.toggle('hidden', step === 0);
    if (btnNext) btnNext.classList.toggle('hidden', isLast(step));
    if (btnStart) {
        btnStart.classList.toggle('hidden', !isLast(step));
        btnStart.classList.toggle('flex', isLast(step));
    }
}

function goto(i) {
    step = Math.max(0, Math.min(steps.length - 1, i));
    render();
}

function next() { goto(step + 1); }
function prev() { goto(step - 1); }

function normThemeColor(val) {
    return window.VoltTheme && window.VoltTheme.normalize ? window.VoltTheme.normalize(val) : 'blue';
}

function updateThemeCards(themeColor) {
    themeColor = normThemeColor(themeColor);
    overlay.querySelectorAll('.welcome-theme-card').forEach(card => {
        const selected = card.dataset.welcomeTheme === themeColor;
        card.dataset.selected = selected ? 'true' : 'false';
        card.setAttribute('aria-pressed', selected ? 'true' : 'false');
    });
}

function applyTheme(val) {
    const themeColor = normThemeColor(val);
    if (window.VoltTheme && window.VoltTheme.apply) window.VoltTheme.apply(themeColor);
    updateThemeCards(themeColor);
}

function setTheme(val) {
    const themeColor = normThemeColor(val);
    applyTheme(themeColor);
    const settings = currentSettings();
    if (settings) {
        settings.themeColor = themeColor;
        Host.call('setThemeColor', { themeColor })
            .then(data => {
                if (data && data.themeColor && data.palette && window.VoltTheme) {
                    window.VoltTheme.apply(data.themeColor, data.palette);
                }
            })
            .catch(error => console.error('setThemeColor failed', error));
    }
}

function normalizeAutoUpdates(settings) {
    if (!settings.autoUpdates) {
        settings.autoUpdates = { enabled: true, silentInstallEnabled: true, updateChannel: 'stable', intervalMinutes: 30, snoozedUntilUtc: null, skippedVersion: null };
    }
    if (typeof settings.autoUpdates.silentInstallEnabled !== 'boolean') {
        settings.autoUpdates.silentInstallEnabled = true;
    }
    return settings.autoUpdates;
}

function syncControlsFromSettings() {
    const settings = currentSettings();

    // Theme color
    updateThemeCards(settings ? normThemeColor(settings.themeColor) : 'blue');

    // Language
    const langSelect = byId('welcome-lang-select');
    if (langSelect) langSelect.value = I18n.getLang();

    // Auto-switch
    const master = byId('welcome-master-toggle');
    if (master && settings) master.checked = settings.masterAutomationEnabled !== false;

    // Silent auto updates
    const silentUpdates = byId('welcome-silent-update-toggle');
    if (silentUpdates && settings) silentUpdates.checked = normalizeAutoUpdates(settings).silentInstallEnabled !== false;

    // Desktop widgets
    const widgetsToggle = byId('welcome-widgets-toggle');
    if (widgetsToggle && settings) {
        const ws = settings.widgets;
        widgetsToggle.checked = !!(ws && ws.enabled);
    }
}

export function openWelcome() {
    if (!overlay) return;
    step = 0;
    syncControlsFromSettings();
    render();
    overlay.classList.remove('hidden');
    overlay.classList.add('flex');
}

export function closeWelcome() {
    if (!overlay) return;
    const wasOpen = isWelcomeOpen();
    overlay.classList.add('hidden');
    overlay.classList.remove('flex');
    if (wasOpen) document.dispatchEvent(new CustomEvent('welcomeclosed'));
}

// Mark welcome as completed and dismiss.
function complete() {
    const settings = currentSettings();
    if (settings) {
        settings.welcomeCompleted = true;
        saveNow().catch(err => console.error('saveSettings failed', err));
    }
    closeWelcome();
}

function wireControls() {
    if (wired) return;
    wired = true;

    // Navigation
    btnNext?.addEventListener('click', next);
    btnBack?.addEventListener('click', prev);
    btnStart?.addEventListener('click', complete);
    btnSkip?.addEventListener('click', complete);
    dots.forEach((d) => {
        d.addEventListener('click', () => goto(Number(d.dataset.go)));
    });

    // Theme
    overlay.querySelectorAll('.welcome-theme-card').forEach(card => {
        card.addEventListener('click', () => setTheme(card.dataset.welcomeTheme));
    });

    // Language
    const langSelect = byId('welcome-lang-select');
    langSelect?.addEventListener('change', (e) => {
        I18n.setLang(e.target.value);
    });

    // Auto-switch
    const master = byId('welcome-master-toggle');
    master?.addEventListener('change', (e) => {
        const settings = currentSettings();
        if (settings) {
            settings.masterAutomationEnabled = e.target.checked;
            save();
        }
        // Keep the Power view master toggle in sync if mounted.
        const powerToggle = byId('master-toggle');
        if (powerToggle) powerToggle.checked = e.target.checked;
    });

    // Silent auto updates
    const silentUpdates = byId('welcome-silent-update-toggle');
    silentUpdates?.addEventListener('change', (e) => {
        const settings = currentSettings();
        if (settings) {
            normalizeAutoUpdates(settings).silentInstallEnabled = e.target.checked;
            save();
        }
        const settingsToggle = byId('toggle-silent-auto-updates');
        if (settingsToggle) settingsToggle.dataset.on = e.target.checked ? 'true' : 'false';
    });

    // Desktop widgets
    const widgetsToggle = byId('welcome-widgets-toggle');
    widgetsToggle?.addEventListener('change', async (e) => {
        const enabled = e.target.checked;
        try {
            await Host.call('setWidgetsMaster', { enabled });
        } catch { /* best-effort */ }
        // Keep the Settings page mini-toggle in sync if mounted.
        const settingsToggle = byId('toggle-widgets-master');
        if (settingsToggle) settingsToggle.dataset.on = enabled ? 'true' : 'false';
    });
}

export function initWelcome() {
    step = 0;
    wired = false;
    overlay = null;
    if (!Host.available) return;

    overlay = byId('welcome-overlay');
    if (!overlay) return;

    steps = Array.from(overlay.querySelectorAll('.welcome-step'));
    dots = Array.from(overlay.querySelectorAll('.welcome-dot'));
    btnBack = byId('welcome-btn-back');
    btnNext = byId('welcome-btn-next');
    btnStart = byId('welcome-btn-start');
    btnSkip = byId('welcome-btn-skip');

    document.addEventListener('settingsloaded', () => {
        wireControls();
        const settings = currentSettings();
        if (settings && settings.welcomeCompleted !== true) openWelcome();
    });

    // Settings → "Show welcome" button (preview only, does not flip welcomeCompleted).
    byId('btn-show-welcome')?.addEventListener('click', () => openWelcome());

    // Re-apply i18n to the welcome overlay when the language changes (controls persist).
    document.addEventListener('langchanged', () => {
        I18n.apply();
    });

    publish('__welcome', { open: openWelcome, close: closeWelcome, isOpen: isWelcomeOpen });
}

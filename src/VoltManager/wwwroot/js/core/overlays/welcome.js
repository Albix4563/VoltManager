/**
 * Welcome / onboarding overlay.
 * Multi-step carousel shown only on first launch (settings.welcomeCompleted !== true).
 * Lets the user pick theme, language and local preferences up-front.
 * Re-openable from Settings via openWelcome().
 */
import { createModalFocus } from './modal-focus.js';
import { Host } from '../bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId } from '../dom.js';
import { currentSettings } from '../state.js';
import { isSettingsLoaded, loadSettings, saveSettings, saveSettingsNow } from '../../sections/overview/settings-store.js';

let step = 0;
let wired = false;
let overlay = null;
let dialog = null;
let steps = [];
let dots = [];
let btnBack = null;
let btnNext = null;
let btnStart = null;
let btnSkip = null;
let btnRetry = null;
let btnContinue = null;
let canContinueWithoutSaving = false;
let dismissedForSession = false;
let completing = false;
let retrying = false;
let unconfirmedCompletion = false;
let errorKey = null;

function canEdit() {
    return isSettingsLoaded() && !completing && !retrying;
}

function refreshFeedback() {
    if (errorKey && isWelcomeOpen()) canContinueWithoutSaving = true;
    const panel = byId('welcome-settings-feedback');
    const message = byId('welcome-settings-error');
    if (panel) panel.hidden = !errorKey && !canContinueWithoutSaving;
    if (message) {
        const text = errorKey ? I18n.t(errorKey) : '';
        message.hidden = !errorKey;
        if (message.textContent !== text) message.textContent = text;
    }
    const hideContinue = !canContinueWithoutSaving;
    const hideRetry = !errorKey || isSettingsLoaded();
    const waiting = completing || retrying;
    const inputs = overlay.querySelectorAll(
        '.welcome-theme-card, #welcome-lang-select, #welcome-master-toggle, #welcome-silent-update-toggle');
    const focused = document.activeElement;
    if ((focused === btnContinue && (hideContinue || completing)) ||
        (focused === btnRetry && (hideRetry || waiting)) ||
        (waiting && (focused === btnStart || focused === btnSkip)) ||
        (!canEdit() && Array.from(inputs).includes(focused))) dialog?.focusPanel();
    if (btnContinue) {
        btnContinue.hidden = hideContinue;
        btnContinue.disabled = completing;
    }
    if (btnRetry) {
        btnRetry.hidden = hideRetry;
        btnRetry.disabled = waiting;
    }
    for (const button of [btnStart, btnSkip])
        if (button) button.disabled = waiting;
    for (const input of inputs) input.disabled = !canEdit();
}

export function isWelcomeOpen() {
    return !!overlay && !overlay.classList.contains('hidden');
}

function isLast(i) {
    return i === steps.length - 1;
}

const stepHeading = () => steps[step]?.querySelector('h1, h2');

function render() {
    steps.forEach((el) => {
        const n = Number(el.dataset.step);
        const visible = n === step;
        el.classList.toggle('hidden', !visible);
        el.classList.toggle('flex', visible);
    });
    dots.forEach((d, i) => { d.dataset.active = (i === step) ? 'true' : 'false'; });
    const heading = stepHeading();
    if (heading) overlay.querySelector('[role="dialog"]')?.setAttribute('aria-labelledby', heading.id);

    if (btnBack) btnBack.classList.toggle('hidden', step === 0);
    if (btnNext) btnNext.classList.toggle('hidden', isLast(step));
    if (btnStart) {
        btnStart.classList.toggle('hidden', !isLast(step));
        btnStart.classList.toggle('flex', isLast(step));
    }
}

function goto(i) {
    const next = Math.max(0, Math.min(steps.length - 1, i));
    if (step === next) return;
    step = next;
    render();
    dialog?.focus(stepHeading());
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
                if (isSettingsLoaded() && currentSettings() === settings &&
                    data && data.themeColor && data.palette && window.VoltTheme) {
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
}

export function openWelcome() {
    if (!dialog || isWelcomeOpen()) return;
    step = 0;
    errorKey = null;
    unconfirmedCompletion = false;
    canContinueWithoutSaving = false;
    syncControlsFromSettings();
    refreshFeedback();
    render();
    dialog.open();
}

function recoveryFocus() {
    const banner = byId('vm-settings-recovery');
    const retry = byId('vm-settings-retry');
    return banner && !banner.hidden && retry && !retry.hidden && !retry.disabled
        ? retry : document.querySelector('#nav-list [aria-current="page"]')
            ?? document.querySelector('#nav-list a[data-view]');
}

export function closeWelcome({ focusRecovery = false } = {}) {
    if (!isWelcomeOpen()) return;
    dialog.close(focusRecovery ? recoveryFocus : undefined);
    document.dispatchEvent(new CustomEvent('welcomeclosed'));
}

function dismissForSession() {
    if (!isWelcomeOpen() || completing) return;
    dismissedForSession = true;
    closeWelcome({ focusRecovery: canContinueWithoutSaving });
}

function continueWithoutSaving() {
    if (canContinueWithoutSaving) dismissForSession();
}

function ownsFocus(origin) {
    return !!origin && dialog?.isTop() && (document.activeElement === origin ||
        document.activeElement === document.body || document.activeElement === overlay.querySelector('[role="dialog"]'));
}

async function complete(event) {
    if (completing || retrying) return;
    const origin = event?.currentTarget;
    const settings = currentSettings();
    if (!isSettingsLoaded() || !settings) {
        errorKey = 'settings_recovery_read';
        refreshFeedback();
        if (ownsFocus(origin)) btnRetry?.focus();
        return;
    }

    completing = true;
    errorKey = null;
    const previous = settings.welcomeCompleted;
    refreshFeedback();
    settings.welcomeCompleted = true;
    try {
        await saveSettingsNow();
        closeWelcome();
    } catch {
        if (currentSettings() === settings) settings.welcomeCompleted = previous;
        unconfirmedCompletion = previous !== true;
        errorKey = 'settings_recovery_save';
    } finally {
        completing = false;
        refreshFeedback();
        if (isWelcomeOpen() && errorKey && btnRetry && !btnRetry.hidden && ownsFocus(origin))
            btnRetry.focus();
    }
}

async function retrySettings() {
    if (!errorKey || completing || retrying || isSettingsLoaded()) return;
    retrying = true;
    refreshFeedback();
    try {
        const loaded = await loadSettings();
        if (!isWelcomeOpen()) return; // Closing for this session also revokes this dialog's focus handoff.
        errorKey = loaded ? null : 'settings_recovery_read';
        if (loaded) {
            if (unconfirmedCompletion && currentSettings()?.welcomeCompleted === true) closeWelcome();
            unconfirmedCompletion = false;
        }
    } finally {
        retrying = false;
        refreshFeedback();
        if (isWelcomeOpen() && ownsFocus(btnRetry))
            (errorKey ? btnRetry : isLast(step) ? btnStart : btnSkip)?.focus();
    }
}

function wireControls() {
    if (wired) return;
    wired = true;

    // Navigation
    btnNext?.addEventListener('click', next);
    btnBack?.addEventListener('click', prev);
    btnStart?.addEventListener('click', complete);
    btnSkip?.addEventListener('click', complete);
    btnRetry?.addEventListener('click', retrySettings);
    btnContinue?.addEventListener('click', continueWithoutSaving);
    dots.forEach((d) => {
        d.addEventListener('click', () => goto(Number(d.dataset.go)));
    });

    // Theme
    overlay.querySelectorAll('.welcome-theme-card').forEach(card => {
        card.addEventListener('click', () => {
            if (canEdit()) setTheme(card.dataset.welcomeTheme);
        });
    });

    // Language
    const langSelect = byId('welcome-lang-select');
    langSelect?.addEventListener('change', (e) => {
        if (canEdit()) I18n.setLang(e.target.value);
        else e.target.value = I18n.getLang();
    });

    // Auto-switch
    const master = byId('welcome-master-toggle');
    master?.addEventListener('change', (e) => {
        if (!canEdit()) { syncControlsFromSettings(); return; }
        const settings = currentSettings();
        if (settings) {
            settings.masterAutomationEnabled = e.target.checked;
            saveSettings();
        }
        // Keep the Power view master toggle in sync if mounted.
        const powerToggle = byId('master-toggle');
        if (powerToggle) powerToggle.checked = e.target.checked;
    });

    // Silent auto updates
    const silentUpdates = byId('welcome-silent-update-toggle');
    silentUpdates?.addEventListener('change', (e) => {
        if (!canEdit()) { syncControlsFromSettings(); return; }
        const settings = currentSettings();
        if (settings) {
            normalizeAutoUpdates(settings).silentInstallEnabled = e.target.checked;
            saveSettings();
        }
        const settingsToggle = byId('toggle-silent-auto-updates');
        if (settingsToggle) settingsToggle.dataset.on = e.target.checked ? 'true' : 'false';
    });
}

export function initWelcome() {
    step = 0;
    wired = false;
    completing = retrying = unconfirmedCompletion = false;
    canContinueWithoutSaving = dismissedForSession = false;
    errorKey = null;
    overlay = null;
    dialog = null;
    if (!Host.available) return;

    overlay = byId('welcome-overlay');
    if (!overlay) return;

    steps = Array.from(overlay.querySelectorAll('.welcome-step'));
    dots = Array.from(overlay.querySelectorAll('.welcome-dot'));
    btnBack = byId('welcome-btn-back');
    btnNext = byId('welcome-btn-next');
    btnStart = byId('welcome-btn-start');
    btnSkip = byId('welcome-btn-skip');
    btnRetry = byId('welcome-settings-retry');
    btnContinue = byId('welcome-settings-continue');
    dialog = createModalFocus(overlay, {
        initialFocus: () => errorKey && btnRetry && !btnRetry.hidden && !btnRetry.disabled ? btnRetry : stepHeading(),
        onEscape: () => { if (!retrying || canContinueWithoutSaving) dismissForSession(); },
    });
    wireControls();

    document.addEventListener('settingsloaded', () => {
        const settings = currentSettings();
        if (isWelcomeOpen()) syncControlsFromSettings();
        else if (!dismissedForSession && settings && settings.welcomeCompleted !== true) openWelcome();
        refreshFeedback();
    });
    document.addEventListener('voltsettingsaccesschanged', event => {
        const problem = isWelcomeOpen() && event.detail?.recoveryKey;
        const focusRetry = problem && !completing && !retrying && overlay.contains(document.activeElement);
        if (problem) errorKey = problem;
        refreshFeedback();
        if (focusRetry) btnRetry?.focus();
    });

    // Settings → "Show welcome" button (preview only, does not flip welcomeCompleted).
    byId('btn-show-welcome')?.addEventListener('click', () => openWelcome());

    // Re-apply i18n to the welcome overlay when the language changes (controls persist).
    document.addEventListener('langchanged', () => {
        I18n.apply();
        refreshFeedback();
    });
}

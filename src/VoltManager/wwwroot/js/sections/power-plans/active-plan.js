/**
 * Active power plan segmented control, manual override modal, power-source toggle,
 * and home gaming-mode shortcut. Shares source state via battery.js exports.
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId } from '../../core/dom.js';
import { ui } from '../../core/ui.js';
import { createModalFocus } from '../../core/overlays/modal-focus.js';
import { reportActionFailure } from '../../core/action-feedback.js';
import { isSettingsLoaded } from '../../shared/settings-store.js';
import { currentSettings, getSettingsStore } from '../../core/state.js';
import { receivePlanSource as receiveBatteryPlanSource, getSourceReceipt } from '../monitoring/battery.js';
import { isGamingModeActive, setGamingMode } from '../../shared/monitoring-actions.js';

const PLAN_ORDER = ['powerSaver', 'balanced', 'performance'];
const PLAN_KEYS = { powerSaver: 'dash_plan_saver', balanced: 'dash_plan_balanced', performance: 'dash_plan_performance' };

let planButtons = [];
let pill = null;
let overrideChip = null;
let overrideLabel = null;
let clearOverrideBtn = null;
let powerSourcePlanHome = null;
let powerSourcePlanHomeToggle = null;
let lowBatteryThresholdInput = null;
let activePlanReasonText = null;
let activePlanReasonIcon = null;
let openPlanHistoryButton = null;
let gamingModeHome = null;
let gamingModeHomeToggle = null;
let overrideOverlay = null;
let overrideDialog = null;
let overridePlanLabel = null;
let overrideWarning = null;
let overrideError = null;
let overrideErrorKey = null;
let overrideModalGeneration = 0;
let dismissApplyNotice = null;
let dismissClearNotice = null;
let overrideConfirm = null;
let overrideCancel = null;
let overrideOptions = [];

let activeOverride = null, overrideTimer = null, switching = false;
let pendingPlan = null, pendingForever = false, pendingHours = null, activePlanReasonState = null;
let powerSourcePlanRevision = 0, powerSwitchRevision = 0;
let lastPowerSourcePlanEvent = null, dashboardSettings = null, planRevision = 0;

const t = key => I18n.t(key);
const planName = plan => (PLAN_KEYS[plan] ? t(PLAN_KEYS[plan]) : plan);

export function receivePlanSource(state) {
    if (typeof state?.powerSourceKnown === 'boolean') receiveBatteryPlanSource(state);
}

const currentSourceReceipt = () => getSourceReceipt();

export function reflectPlan(plan) {
    const index = PLAN_ORDER.indexOf(plan);
    for (const button of planButtons) {
        const selected = index >= 0 && button.dataset.plan === plan;
        button.classList.toggle('text-secondary-container', selected);
        button.classList.toggle('font-semibold', selected);
        button.classList.toggle('text-on-surface-variant', !selected);
        if (button.getAttribute('aria-pressed') !== String(selected))
            button.setAttribute('aria-pressed', String(selected));
    }
    if (!pill) return;
    if (index >= 0) {
        const position = 'translateX(' + (index * 102) + '%)';
        if (pill.style.transform !== position) pill.style.transform = position;
    }
    if (pill.hidden !== (index < 0)) pill.hidden = index < 0;
}

async function readActivePlan() {
    // A newer read or pushed observation owns the display, even if it reports no plan.
    const revision = ++planRevision;
    let observed = null;
    try { observed = (await Host.call('getActivePlan'))?.planId ?? null; }
    catch { /* No observed plan. */ }
    if (revision === planRevision) reflectPlan(observed);
}

export function renderActivePlanReason(state) {
    activePlanReasonState = state || { source: 'system', detail: '' };
    if (!activePlanReasonText) return;
    const source = activePlanReasonState.source || 'system';
    const detail = String(activePlanReasonState.detail || '');
    const lowBatt = detail.startsWith('low_battery');
    const map = {
        manualOverride: ['lock', 'plan_reason_manual'],
        powerSource: [lowBatt ? 'battery_alert' : 'power', lowBatt ? 'plan_reason_low_battery' : 'plan_reason_power_source'],
        appProfile: ['app_shortcut', 'plan_reason_app_profile'],
        heavyApp: ['sports_esports', 'plan_reason_heavy_app'],
        cpuAutomation: ['speed', 'plan_reason_cpu'],
        system: ['settings', 'plan_reason_system'],
    };
    const [icon, key] = map[source] || map.system;
    if (activePlanReasonIcon) activePlanReasonIcon.textContent = icon;
    let text = t(key);
    if ((source === 'appProfile' || source === 'heavyApp') && detail) text += ' · ' + detail;
    activePlanReasonText.textContent = text;
}

function formatRemaining(expiresAtUtc) {
    const ms = Math.max(0, new Date(expiresAtUtc).getTime() - Date.now());
    const totalMinutes = Math.ceil(ms / 60000);
    const hours = Math.floor(totalMinutes / 60);
    return hours > 0 ? hours + 'h ' + (totalMinutes % 60) + 'm' : (totalMinutes % 60) + 'm';
}

export function renderOverrideStatus(override) {
    activeOverride = override || null;
    if (overrideTimer) { clearInterval(overrideTimer); overrideTimer = null; }
    if (!overrideChip) return;
    if (!activeOverride) {
        overrideChip.classList.add('hidden');
        overrideChip.classList.remove('flex');
        return;
    }
    const update = () => {
        overrideChip.classList.remove('hidden');
        overrideChip.classList.add('flex');
        if (!overrideLabel) return;
        overrideLabel.textContent = !activeOverride.expiresAtUtc
            ? t('override_locked_forever')
            : t('override_locked_until') + formatRemaining(activeOverride.expiresAtUtc);
    };
    update();
    if (activeOverride.expiresAtUtc && !document.hidden) overrideTimer = setInterval(update, 30000);
}

function setMiniToggle(el, on) {
    if (!el) return;
    el.dataset.on = on ? 'true' : 'false';
    el.dataset.state = on ? 'on' : 'off';
    el.setAttribute(el.getAttribute?.('role') === 'switch' ? 'aria-checked' : 'aria-pressed', on ? 'true' : 'false');
}

function normalizePowerSourcePlan(settings) {
    if (!settings.powerSourcePlan) {
        settings.powerSourcePlan = { enabled: true, pluggedPlan: 'performance', unpluggedMode: 'previous', lowBatteryThresholdPercent: 20 };
    }
    settings.powerSourcePlan.enabled = settings.powerSourcePlan.enabled !== false;
    const threshold = Number(settings.powerSourcePlan.lowBatteryThresholdPercent);
    settings.powerSourcePlan.lowBatteryThresholdPercent = Number.isFinite(threshold) ? Math.max(5, Math.min(50, Math.round(threshold))) : 20;
    return settings.powerSourcePlan;
}

function renderPowerSourcePlanState(state) {
    const enabled = state ? !!state.enabled : true;
    setMiniToggle(powerSourcePlanHomeToggle, enabled);
    const hasThreshold = state && Number.isFinite(Number(state.lowBatteryThresholdPercent));
    if (lowBatteryThresholdInput && hasThreshold) lowBatteryThresholdInput.value = String(state.lowBatteryThresholdPercent);
    const settings = currentSettings();
    if (settings) {
        const cfg = normalizePowerSourcePlan(settings);
        cfg.enabled = enabled;
        if (hasThreshold) cfg.lowBatteryThresholdPercent = Number(state.lowBatteryThresholdPercent);
    }
}

function renderGamingModeState(data) {
    const state = (data && data.state) || data || { active: false };
    setMiniToggle(gamingModeHomeToggle, !!state.active);
}

async function setGamingModeFromHome(enabled) {
    if (!Host.available || !isSettingsLoaded()) return;
    renderGamingModeState({ active: enabled });
    try {
        const res = await setGamingMode(enabled);
        renderGamingModeState(res);
    } catch (err) {
        renderGamingModeState({ active: !enabled });
        reportActionFailure(err, 'action_gaming_failed');
    }
}

const overrideFailureKey = error => error?.code === 'timeout' ? 'rpc_timeout' : 'action_override_failed';

function showOverrideError(error, generation) {
    const key = overrideFailureKey(error);
    if (generation !== overrideModalGeneration || !overrideError || !overrideOverlay ||
        overrideOverlay.classList.contains('hidden')) {
        dismissApplyNotice = reportActionFailure(error, key);
        return;
    }
    overrideErrorKey = key;
    overrideError.hidden = false;
    overrideError.textContent = t(key);
    Host.fail(error);
}

function clearOverrideError() {
    overrideErrorKey = null;
    if (!overrideError) return;
    overrideError.hidden = true;
    overrideError.textContent = '';
}

function resetOverrideModal() {
    pendingForever = false;
    pendingHours = null;
    clearOverrideError();
    overrideWarning?.classList.add('hidden');
    overrideConfirm?.classList.add('hidden');
    overrideOptions.forEach(option => option.classList.remove('bg-white/10', 'text-secondary-container'));
}

function closeOverrideModal() {
    if (!overrideOverlay) return;
    overrideModalGeneration++;
    overrideOverlay.style.display = 'none';
    overrideDialog?.close();
    pendingPlan = null;
    resetOverrideModal();
}

export function openOverrideModal(plan) {
    if (!overrideOverlay || (Host.available && !isSettingsLoaded())) return;
    overrideModalGeneration++;
    pendingPlan = plan;
    resetOverrideModal();
    if (overridePlanLabel) overridePlanLabel.textContent = planName(plan);
    overrideOverlay.style.display = 'flex';
    overrideDialog?.open();
}

async function applyOverride() {
    if (!pendingPlan || switching || !isSettingsLoaded()) return;
    switching = true;
    clearOverrideError();
    // Closing a dialog cannot undo a message already sent to Windows. Its
    // response may update observed state, but it no longer owns later dialogs.
    const generation = overrideModalGeneration;
    const previousNotice = dismissApplyNotice;
    const revision = planRevision;
    try {
        const payload = pendingForever ? { plan: pendingPlan } : { plan: pendingPlan, hours: pendingHours };
        const res = await Host.call('setManualOverride', payload);
        if (res?.success !== true) throw new Error('setManualOverride was not acknowledged.');
        previousNotice?.();
        if (dismissApplyNotice === previousNotice) dismissApplyNotice = null;
        renderOverrideStatus(res.override);
        if (generation === overrideModalGeneration) closeOverrideModal();
        if (revision === planRevision) {
            // The acknowledgement contains the desired override, not an observed plan.
            reflectPlan(null);
            void readActivePlan();
        }
    } catch (err) {
        showOverrideError(err, generation);
    } finally {
        switching = false;
    }
}

function applyDashboardSettings() {
    const settings = currentSettings();
    if (!settings || settings === dashboardSettings) return;
    const initialSnapshot = dashboardSettings === null;
    dashboardSettings = settings;
    renderOverrideStatus(settings.override);
    renderPowerSourcePlanState(normalizePowerSourcePlan(settings));
    if (initialSnapshot && lastPowerSourcePlanEvent) renderPowerSourcePlanState(lastPowerSourcePlanEvent);
    if (!Host.available) return;
    const revision = powerSourcePlanRevision;
    const receipt = currentSourceReceipt();
    Host.call('getPowerSourcePlanState').then(state => {
        if (!isSettingsLoaded() || dashboardSettings !== settings) return;
        if (receipt === currentSourceReceipt() && typeof state?.powerSourceKnown === 'boolean') receivePlanSource(state);
        if (state && revision === powerSourcePlanRevision) renderPowerSourcePlanState(state);
    }).catch(() => {});
}

export function initActivePlan() {
    planButtons = Array.from(document.querySelectorAll('#plan-control button'));
    pill = byId('plan-pill');
    overrideChip = byId('manual-override-chip');
    overrideLabel = byId('manual-override-label');
    clearOverrideBtn = byId('btn-clear-manual-override');
    powerSourcePlanHome = byId('pref-power-source-plan-home');
    powerSourcePlanHomeToggle = byId('toggle-power-source-plan-home');
    lowBatteryThresholdInput = byId('low-battery-threshold-input');
    activePlanReasonText = byId('active-plan-reason-text');
    activePlanReasonIcon = byId('active-plan-reason-icon');
    openPlanHistoryButton = byId('open-plan-history');
    gamingModeHome = byId('pref-gaming-mode-home');
    gamingModeHomeToggle = byId('toggle-gaming-mode-home');
    overrideOverlay = byId('manual-override-overlay');
    overridePlanLabel = byId('manual-override-plan');
    overrideWarning = byId('manual-override-warning');
    overrideError = byId('manual-override-error');
    overrideConfirm = byId('btn-manual-override-confirm');
    overrideCancel = byId('btn-manual-override-cancel');
    overrideDialog = overrideOverlay && createModalFocus(overrideOverlay, {
        initialFocus: () => overrideCancel,
        onEscape: () => { if (!switching) closeOverrideModal(); },
    });
    overrideOptions = Array.from(document.querySelectorAll('.manual-override-option'));

    activeOverride = null;
    if (overrideTimer) { clearInterval(overrideTimer); overrideTimer = null; }
    switching = false;
    overrideModalGeneration++;
    clearOverrideError();
    pendingPlan = null;
    pendingForever = false;
    pendingHours = null;
    activePlanReasonState = null;
    powerSourcePlanRevision = 0;
    powerSwitchRevision = 0;
    lastPowerSourcePlanEvent = null;
    dashboardSettings = null;
    planRevision++;
    reflectPlan(null);

    openPlanHistoryButton?.addEventListener('click', () => {
        if (ui.activateView && ui.activateSubview) {
            const disclosure = byId('vm-power-history-disclosure');
            if (disclosure) disclosure.open = true;
            ui.activateView('power-plans', true);
            ui.activateSubview('power-plans', 'active');
            disclosure?.scrollIntoView({ block: 'start' });
            return;
        }
        document.querySelector('#nav-list a[data-view="power"]')?.click();
        setTimeout(() => document.querySelector('#view-power .pm-seg[data-pm="history"]')?.click(), 0);
    });

    planButtons.forEach(btn => btn.addEventListener('click', () => { if (!switching) openOverrideModal(btn.dataset.plan); }));
    overrideOptions.forEach(option => option.addEventListener('click', async () => {
        if (!isSettingsLoaded() || switching) return;
        clearOverrideError();
        overrideOptions.forEach(o => o.classList.remove('bg-white/10', 'text-secondary-container'));
        option.classList.add('bg-white/10', 'text-secondary-container');
        pendingForever = option.dataset.forever === 'true';
        pendingHours = pendingForever ? null : Number(option.dataset.hours);
        overrideWarning?.classList.toggle('hidden', !pendingForever);
        overrideConfirm?.classList.toggle('hidden', !pendingForever);
        if (!pendingForever) await applyOverride();
    }));
    overrideConfirm?.addEventListener('click', applyOverride);
    overrideCancel?.addEventListener('click', closeOverrideModal);
    overrideOverlay?.addEventListener('click', e => { if (e.target === overrideOverlay) closeOverrideModal(); });
    clearOverrideBtn?.addEventListener('click', async () => {
        if (!isSettingsLoaded()) return;
        const previousNotice = dismissClearNotice;
        try {
            const result = await Host.call('clearManualOverride');
            if (result?.success !== true) throw new Error('clearManualOverride was not acknowledged.');
            previousNotice?.();
            if (dismissClearNotice === previousNotice) dismissClearNotice = null;
            renderOverrideStatus(result.override);
        } catch (err) { dismissClearNotice = reportActionFailure(err, overrideFailureKey(err)); }
    });

    powerSourcePlanHome?.addEventListener('click', async () => {
        if (!Host.available || !isSettingsLoaded()) return;
        const enable = powerSourcePlanHomeToggle?.dataset.on !== 'true';
        const settings = currentSettings();
        const revision = ++powerSwitchRevision;
        powerSourcePlanRevision++;
        setMiniToggle(powerSourcePlanHomeToggle, enable);
        try {
            const state = await Host.call('setPowerSourcePlanSwitch', { enabled: enable });
            if (state?.enabled !== enable) throw new Error('setPowerSourcePlanSwitch was not acknowledged.');
            if (isSettingsLoaded() && currentSettings() === settings && revision === powerSwitchRevision)
                renderPowerSourcePlanState({ enabled: state.enabled });
        } catch (err) {
            if (isSettingsLoaded() && currentSettings() === settings && revision === powerSwitchRevision) {
                const confirmed = currentSettings()?.powerSourcePlan?.enabled;
                setMiniToggle(powerSourcePlanHomeToggle, typeof confirmed === 'boolean' ? confirmed : !enable);
            }
            reportActionFailure(err, 'action_power_source_failed');
        }
    });

    lowBatteryThresholdInput?.addEventListener('change', () => {
        if (!isSettingsLoaded()) return;
        const value = Math.max(5, Math.min(50, Math.round(Number(lowBatteryThresholdInput.value) || 20)));
        lowBatteryThresholdInput.value = String(value);
        const store = getSettingsStore();
        const settings = currentSettings();
        if (!store || !settings) return;
        powerSourcePlanRevision++;
        normalizePowerSourcePlan(settings).lowBatteryThresholdPercent = value;
        store.save?.();
    });

    gamingModeHome?.addEventListener('click', () => setGamingModeFromHome(gamingModeHomeToggle?.dataset.on !== 'true'));

    Host.on('activePlanChanged', data => { planRevision++; reflectPlan(data?.plan); });
    Host.on('activePlanReasonChanged', renderActivePlanReason);
    Host.on('automationStateChanged', data => renderOverrideStatus(data?.override));
    Host.on('manualOverrideChanged', data => renderOverrideStatus(data?.override));
    Host.on('powerSourcePlanChanged', state => {
        if (typeof state?.powerSourceKnown === 'boolean') receivePlanSource(state);
        if (typeof state?.enabled !== 'boolean') return;
        powerSwitchRevision++;
        powerSourcePlanRevision++;
        lastPowerSourcePlanEvent = state;
        renderPowerSourcePlanState(state);
    });

    document.addEventListener('gamingmodechanged', e => renderGamingModeState(e.detail));
    document.addEventListener('settingsloaded', applyDashboardSettings);
    document.addEventListener('langchanged', () => {
        if (overrideError && overrideErrorKey) overrideError.textContent = t(overrideErrorKey);
        renderOverrideStatus(activeOverride);
        renderActivePlanReason(activePlanReasonState);
    });
    document.addEventListener('visibilitychange', () => {
        if (document.hidden && overrideTimer) { clearInterval(overrideTimer); overrideTimer = null; }
        else if (!document.hidden) renderOverrideStatus(activeOverride);
    });

    renderGamingModeState({ active: isGamingModeActive() });
    applyDashboardSettings();
    if (Host.available) {
        void readActivePlan();
        Host.call('getActivePlanReason').then(renderActivePlanReason).catch(() => renderActivePlanReason(null));
    }
}

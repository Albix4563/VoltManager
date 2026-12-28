/**
 * Shared read-only state helpers. Never initializes window.__voltSettings before getSettings resolves.
 */
import { ui } from './ui.js';

const VALID_PLANS = new Set(['powerSaver', 'balanced', 'performance']);

let resourceProfile = null;

export function getResourceProfile() {
    return resourceProfile;
}

export function setResourceProfile(next) {
    resourceProfile = next || null;
}

export function getSettingsStore() {
    return window.__voltSettings || null;
}

export function currentSettings() {
    const store = window.__voltSettings;
    if (!store) return null;
    try {
        return typeof store.get === 'function' ? store.get() : store;
    } catch (_) {
        return null;
    }
}

export function normalizePlanId(planId, fallback = 'balanced') {
    return VALID_PLANS.has(planId) ? planId : fallback;
}

export function isViewActive(viewName, subviewName = null) {
    const state = ui.state;
    if (!state) return true;
    if (state.view !== viewName) return false;
    return subviewName == null || state.subviews?.[viewName] === subviewName;
}

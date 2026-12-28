/**
 * Shared read-only state helpers. Never initializes window.__voltSettings before getSettings resolves.
 */
const ROOT = typeof globalThis !== 'undefined' ? globalThis : window;
const VALID_PLANS = new Set(['powerSaver', 'balanced', 'performance']);

export function getSettingsStore() {
    return ROOT.__voltSettings || null;
}

export function currentSettings() {
    const store = ROOT.__voltSettings;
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
    const state = ROOT.VoltUiReorg?.state;
    if (!state) return true;
    if (state.view !== viewName) return false;
    return subviewName == null || state.subviews?.[viewName] === subviewName;
}

ROOT.VoltState = { getSettingsStore, currentSettings, normalizePlanId, isViewActive };

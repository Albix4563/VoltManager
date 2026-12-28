/**
 * Shared power-plan catalog coordinator and serialized parameter write queue.
 * Defers listPowerPlans on activePlanChanged while no consumer view is active.
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId } from '../../core/dom.js';
import { publish } from '../../core/host-globals.js';

const consumers = new Map(), activeConsumers = new Set();
let powerPlans = [], activePlanGuid = null, catalogRead = 0;
let catalogReady = false, catalogDirty = true, catalogWaiters = null, unsubscribePlanChanged = null;

const t = key => I18n.t(key);
export const isListed = guid => powerPlans.some(plan => plan.guid === guid);
export const isReady = () => catalogReady;
export const isDirty = () => catalogDirty;
export const getPlans = () => powerPlans;
export const getActiveGuid = () => activePlanGuid;

const planLabel = plan => !plan ? '' : (plan.name || plan.planId || plan.guid || '') + (plan.isActive ? ' · ' + t('power_plan_active') : '');

function ensurePlanListener() {
    if (unsubscribePlanChanged) return;
    const off = Host.on('activePlanChanged', () => {
        if (activeConsumers.size > 0) void refresh();
        else catalogDirty = true;
    });
    if (typeof off === 'function') unsubscribePlanChanged = off;
}

function detachPlanListener() {
    if (!unsubscribePlanChanged) return;
    try { unsubscribePlanChanged(); } catch (_) {}
    unsubscribePlanChanged = null;
}

export function registerConsumer(name, hooks) { consumers.set(name, hooks || {}); ensurePlanListener(); }
export function unregisterConsumer(name) {
    activeConsumers.delete(name);
    consumers.delete(name);
    if (consumers.size === 0) detachPlanListener();
}
export function setConsumerActive(name, active) {
    if (active) { activeConsumers.add(name); ensurePlanListener(); }
    else activeConsumers.delete(name);
}

export function fillPlanSelect(id, selectedGuid, fallbackParams = null) {
    const select = byId(id);
    if (!select) return;
    const wanted = selectedGuid || activePlanGuid || powerPlans[0]?.guid;
    const plans = [...powerPlans];
    if (!plans.length && wanted && fallbackParams?.planGuid === wanted) plans.push({ guid: wanted, name: fallbackParams.planName });
    select.innerHTML = '';
    plans.forEach(plan => {
        const option = document.createElement('option');
        option.value = plan.guid;
        option.textContent = planLabel(plan);
        select.appendChild(option);
    });
    if (wanted) select.value = wanted;
    select.disabled = !catalogReady || !select.options.length;
}

export async function refresh() {
    const revision = ++catalogRead;
    catalogReady = false;
    catalogDirty = false;
    catalogWaiters ??= [];
    consumers.forEach(hooks => hooks.onRefreshStart?.());
    try {
        const plans = await Host.call('listPowerPlans');
        if (revision !== catalogRead) return powerPlans;
        powerPlans = Array.isArray(plans) ? plans : [];
        activePlanGuid = powerPlans.find(p => p && p.isActive)?.guid || null;
        catalogReady = true;
        consumers.forEach(hooks => hooks.onCatalogReady?.(powerPlans, activePlanGuid));
        return powerPlans;
    } catch (err) {
        if (revision !== catalogRead) return powerPlans;
        catalogDirty = true;
        consumers.forEach(hooks => hooks.onCatalogError?.(err));
        console.error('listPowerPlans failed', err);
        return powerPlans;
    } finally {
        if (revision === catalogRead) {
            const waiting = catalogWaiters;
            catalogWaiters = null;
            waiting.forEach(resume => resume());
        }
    }
}

export async function refreshIfDirty() {
    return catalogDirty || !catalogReady ? refresh() : powerPlans;
}

export async function queuePlanWrite(writes, payload, settled) {
    const key = payload.planGuid + ':' + payload.settingKey;
    let lane = writes.get(key);
    if (lane) { lane.latest = payload; return; }
    lane = { latest: payload, failed: false, removed: false };
    writes.set(key, lane);
    for (;;) {
        const sent = lane.latest;
        let success = false;
        try { success = (await Host.call('setPlanParameter', sent, { timeoutMs: 0 }))?.success === true; } catch (_) {}
        if (sent !== lane.latest) {
            while (catalogWaiters) await new Promise(resume => catalogWaiters.push(resume));
            if (catalogReady && !lane.removed) continue;
        }
        lane.failed = !success || sent !== lane.latest;
        writes.delete(key);
        settled(!lane.failed);
        return;
    }
}

export const planWrites = (writes, guid) => [...writes.values()].filter(lane => !guid || lane.latest.planGuid === guid);

export function mergePlanWrites(params, lanes) {
    for (const lane of lanes) {
        const { planGuid, settingKey, acValue, dcValue } = lane.latest;
        if (params.planGuid !== planGuid) continue;
        if (lane.failed) return false;
        const available = v => Number.isInteger(v) && v >= 0 && (settingKey !== 'displayBrightness' || v <= 100);
        if (available(params[settingKey + 'Ac']) && available(params[settingKey + 'Dc'])) {
            params[settingKey + 'Ac'] = acValue;
            params[settingKey + 'Dc'] = dcValue;
        }
    }
    return true;
}

export function formatTimeout(seconds) {
    const value = Math.max(0, Number(seconds) || 0);
    if (value === 0) return t('power_timeout_never');
    if (value % 3600 === 0) {
        const hours = value / 3600;
        return t(hours === 1 ? 'power_timeout_hour' : 'power_timeout_hours').replace('{n}', hours);
    }
    if (value % 60 === 0) {
        const minutes = value / 60;
        return t(minutes === 1 ? 'power_timeout_minute' : 'power_timeout_minutes').replace('{n}', minutes);
    }
    return t('power_timeout_seconds').replace('{n}', value);
}

export function dispose() {
    detachPlanListener();
    activeConsumers.clear();
    consumers.clear();
    catalogDirty = true;
}

export function initPlanCatalog() {
    if (!Host.available) return;
    publish('VoltAdvanced', { ...(window.VoltAdvanced || {}), reloadPowerPlans: refresh });
}

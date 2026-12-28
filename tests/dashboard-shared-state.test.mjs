import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const dashboard = readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/power-plans/active-plan.js', import.meta.url), 'utf8');
const settingsHelpers = dashboard.slice(
    dashboard.indexOf('    function setMiniToggle('),
    dashboard.indexOf('    async function setGamingModeFromHome('),
);
const powerSourceControls = dashboard.slice(
    dashboard.indexOf("    powerSourcePlanHome?.addEventListener('click'"),
    dashboard.indexOf("    gamingModeHome?.addEventListener('click'"),
);
const stateBootstrap = dashboard.slice(
    dashboard.indexOf('    let powerSourcePlanRevision = 0'),
    dashboard.indexOf('    function formatRemaining('),
) + '\n' + dashboard.slice(
    dashboard.indexOf('    function applyDashboardSettings()'),
    dashboard.indexOf("    document.addEventListener('langchanged'"),
) + "\n    if (window.__voltGamingMode?.isActive) renderGamingModeState({ active: window.__voltGamingMode.isActive() });\n    applyDashboardSettings();\n";

function createToggle() {
    return { dataset: {}, setAttribute(name, value) { this[name] = value; } };
}

function createControl() {
    const callbacks = new Map();
    return {
        addEventListener(name, callback) { callbacks.set(name, callback); },
        emit(name) { return callbacks.get(name)?.(); },
    };
}

function createHarness({ loaded = false, gamingActive = false, holdSwitch = false, settings = {
    override: { plan: 'balanced' },
    powerSourcePlan: { enabled: false, lowBatteryThresholdPercent: 30 },
} } = {}) {
    const documentListeners = new Map();
    const hostListeners = new Map();
    const calls = [];
    const pending = [];
    const switchWrites = [];
    const failures = [];
    const renderedOverrides = [];
    let saves = 0;
    const window = {
        __voltGamingMode: { isActive: () => gamingActive },
    };
    function publishSettings() {
        window.__voltSettings = { get: () => settings, save: () => saves++ };
    }
    if (loaded) publishSettings();

    const planToggle = createToggle();
    const gamingToggle = createToggle();
    const planControl = createControl();
    const threshold = { ...createControl(), value: '' };
    const context = vm.createContext({
        window,
        document: { addEventListener(name, handler) { documentListeners.set(name, handler); } },
        Host: {
            available: true,
            on(name, handler) { hostListeners.set(name, handler); },
            call(method, payload) {
                calls.push(method);
                if (method === 'getPowerSourcePlanState')
                    return new Promise((resolve, reject) => pending.push({ resolve, reject }));
                if (method === 'setPowerSourcePlanSwitch' && holdSwitch) {
                    // Capture the state at execution, hold only its already serialized RPC response.
                    const snapshot = { enabled: payload.enabled, lowBatteryThresholdPercent: settings.powerSourcePlan.lowBatteryThresholdPercent };
                    return new Promise((resolve, reject) => switchWrites.push({ snapshot, reply: () => resolve(snapshot), reject }));
                }
                if (method === 'setPowerSourcePlanSwitch')
                    return Promise.resolve({ enabled: payload.enabled, lowBatteryThresholdPercent: settings.powerSourcePlan.lowBatteryThresholdPercent });
                throw new Error('Unexpected RPC: ' + method);
            },
            fail(err) { failures.push(err); },
        },
        powerSourcePlanHome: planControl,
        powerSourcePlanHomeToggle: planToggle,
        lowBatteryThresholdInput: threshold,
        gamingModeHomeToggle: gamingToggle,
        renderOverrideStatus(value) { renderedOverrides.push(value); },
    });
    vm.runInContext(settingsHelpers + powerSourceControls + stateBootstrap, context);
    return {
        window, settings, calls, pending, switchWrites, planToggle, gamingToggle, threshold, planControl,
        failures, renderedOverrides, get saves() { return saves; },
        publishSettings,
        emitDocument(type, detail) { documentListeners.get(type)?.({ detail }); },
        emitHost(type, state) { hostListeners.get(type)?.(state); },
    };
}

const flushPromises = () => new Promise(resolve => setImmediate(resolve));

test('dashboard uses shared settings and gaming mode state without duplicated bootstrap RPCs', async () => {
    assert.doesNotMatch(dashboard, /Host\.call\(['"](?:getSettings|getGamingMode)['"]\)/);
    const h = createHarness({ loaded: true, gamingActive: true });

    assert.deepEqual(h.calls, ['getPowerSourcePlanState']);
    assert.equal(h.renderedOverrides[0], h.settings.override);
    assert.equal(h.planToggle.dataset.on, 'false');
    assert.equal(h.threshold.value, '30');
    assert.equal(h.gamingToggle.dataset.on, 'true', 'gaming event can have fired before dashboard loads');

    h.pending[0].resolve({ enabled: true, lowBatteryThresholdPercent: 25 });
    await flushPromises();
    assert.equal(h.planToggle.dataset.on, 'true');
    assert.equal(h.settings.powerSourcePlan.enabled, true);
    assert.equal(h.threshold.value, '25');

    h.emitDocument('gamingmodechanged', { active: false });
    assert.equal(h.gamingToggle.dataset.on, 'false');
    h.emitDocument('gamingmodechanged', { state: { active: true } });
    assert.equal(h.gamingToggle.dataset.on, 'true');
    h.emitDocument('settingsloaded');
    assert.deepEqual(h.calls, ['getPowerSourcePlanState'], 'repeat settings events must not trigger another RPC');
});

test('dashboard waits for settingsloaded and preserves power-source changes emitted beforehand', async () => {
    const h = createHarness();
    assert.deepEqual(h.calls, []);

    h.emitHost('powerSourcePlanChanged', { enabled: true, lowBatteryThresholdPercent: 37 });
    assert.equal(h.planToggle.dataset.on, 'true');
    h.emitDocument('settingsloaded');
    assert.deepEqual(h.calls, [], 'the event alone is insufficient without the shared settings');

    h.publishSettings();
    h.emitDocument('settingsloaded');
    assert.deepEqual(h.calls, ['getPowerSourcePlanState']);
    assert.equal(h.planToggle.dataset.on, 'true');
    assert.equal(h.threshold.value, '37');
    assert.equal(h.settings.powerSourcePlan.enabled, true);

    h.emitHost('powerSourcePlanChanged', { enabled: false, lowBatteryThresholdPercent: 21 });
    h.pending[0].resolve({ enabled: true, lowBatteryThresholdPercent: 49 });
    await flushPromises();
    assert.equal(h.planToggle.dataset.on, 'false', 'stale state RPC must not override the live event');
    assert.equal(h.settings.powerSourcePlan.lowBatteryThresholdPercent, 21);
});

test('dashboard preserves cached settings if the power-source query rejects', async () => {
    const h = createHarness({ loaded: true });
    h.pending[0].reject(new Error('host offline'));
    await flushPromises();

    assert.equal(h.planToggle.dataset.on, 'false');
    assert.equal(h.threshold.value, '30');
    assert.deepEqual(h.calls, ['getPowerSourcePlanState']);
    assert.deepEqual(h.failures, []);
});

test('dashboard discards an in-flight initial query after local power-source edits', async () => {
    const h = createHarness({ loaded: true });
    await h.planControl.emit('click');
    h.threshold.value = '28';
    h.threshold.emit('change');
    h.pending[0].resolve({ enabled: false, lowBatteryThresholdPercent: 15 });
    await flushPromises();

    assert.equal(h.planToggle.dataset.on, 'true');
    assert.equal(h.threshold.value, '28');
    assert.equal(h.settings.powerSourcePlan.lowBatteryThresholdPercent, 28);
    assert.equal(h.saves, 1);
    assert.deepEqual(h.calls, ['getPowerSourcePlanState', 'setPowerSourcePlanSwitch']);
});

test('late switch replies do not undo a newer host event, user toggle, or threshold edit', async () => {
    const h = createHarness({ loaded: true, holdSwitch: true });
    const first = h.planControl.emit('click');
    assert.equal(h.switchWrites[0].snapshot.enabled, true);
    // Source state can arrive via a host event before the separate Task.Run RPC reply.
    h.emitHost('powerSourcePlanChanged', { enabled: true, lowBatteryThresholdPercent: 30 });
    const second = h.planControl.emit('click');
    assert.equal(h.switchWrites[1].snapshot.enabled, false);
    h.emitHost('powerSourcePlanChanged', { enabled: false, lowBatteryThresholdPercent: 30 });
    h.switchWrites[1].reply(); await second;
    h.switchWrites[0].reply(); await first;
    assert.equal(h.planToggle.dataset.on, 'false', 'host is off; response from first click must not resurrect on');
    assert.equal(h.settings.powerSourcePlan.enabled, false);

    const third = h.planControl.emit('click');
    h.threshold.value = '26'; h.threshold.emit('change');
    h.switchWrites[2].reply(); await third;
    assert.equal(h.planToggle.dataset.on, 'true', 'the switch still commits its own value');
    assert.equal(h.settings.powerSourcePlan.enabled, true);
    assert.equal(h.threshold.value, '26');
    assert.equal(h.settings.powerSourcePlan.lowBatteryThresholdPercent, 26);

    const rejected = h.planControl.emit('click');
    h.emitHost('powerSourcePlanChanged', { enabled: false, lowBatteryThresholdPercent: 26 });
    h.switchWrites[3].reject(new Error('old response')); await rejected;
    assert.equal(h.planToggle.dataset.on, 'false', 'late rejection cannot roll back confirmed state');
    assert.equal(h.settings.powerSourcePlan.enabled, false);
});

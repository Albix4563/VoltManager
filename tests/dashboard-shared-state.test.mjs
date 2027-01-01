import test from 'node:test';
import assert from 'node:assert/strict';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initSettingsStore } from '../src/VoltManager/wwwroot/js/sections/settings/settings-recovery.js';
import { loadSettings, saveSettingsNow } from '../src/VoltManager/wwwroot/js/shared/settings-store.js';
import { applyGamingModeState } from '../src/VoltManager/wwwroot/js/shared/monitoring-actions.js';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';

const flushPromises = () => new Promise(resolve => setImmediate(resolve));

async function createHarness(t, {
    loaded = false,
    gamingActive = false,
    holdSwitch = false,
    caseId,
    settings = {
        override: { plan: 'balanced' },
        powerSourcePlan: { enabled: false, lowBatteryThresholdPercent: 30 },
    },
} = {}) {
    const env = installBrowser({ timers: false });
    t.after(env.restore);
    const { document, window } = env;

    const make = (id, tagName = 'DIV') => document.registerId(new FakeNode({ id, tagName }));
    const planControl = make('pref-power-source-plan-home');
    const planToggle = make('toggle-power-source-plan-home', 'BUTTON');
    planToggle.setAttribute('role', 'switch');
    const threshold = make('low-battery-threshold-input', 'INPUT');
    threshold.value = '';
    const gamingControl = make('pref-gaming-mode-home');
    const gamingToggle = make('toggle-gaming-mode-home', 'BUTTON');
    gamingToggle.setAttribute('role', 'switch');
    const overrideChip = make('manual-override-chip');
    const overrideLabel = make('manual-override-label');

    const pending = [];
    const switchWrites = [];
    const calls = [];
    const failures = [];
    let saves = 0;

    applyGamingModeState({ active: gamingActive });
    async function publishSettings(snapshot = settings) {
        const reading = loadSettings();
        const req = env.sent.findLast(msg => msg.method === 'getSettings');
        env.respond({ id: req.id, ok: true, result: { settings: Object.assign(snapshot, {
            rules: [], masterAutomationEnabled: true, language: 'en',
        }) } });
        const store = await reading;
        store.save = () => saves++;
    }

    installBridge();
    const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {} }) });
    await i18n.ready;

    // Intercept outgoing WebView postMessage to control RPC replies deterministically.
    const origPost = env.window.chrome.webview.postMessage;
    env.window.chrome.webview.postMessage = (msg) => {
        calls.push(msg.method);
        if (msg.method === 'getPowerSourcePlanState') {
            pending.push({
                resolve: result => env.respond({ id: msg.id, ok: true, result }),
                reject: err => env.respond({ id: msg.id, ok: false, error: err.message }),
            });
            return;
        }
        if (msg.method === 'setPowerSourcePlanSwitch' && holdSwitch) {
            const snapshot = {
                enabled: msg.payload.enabled,
                lowBatteryThresholdPercent: settings.powerSourcePlan.lowBatteryThresholdPercent,
            };
            switchWrites.push({
                snapshot,
                reply: () => env.respond({ id: msg.id, ok: true, result: snapshot }),
                reject: err => env.respond({ id: msg.id, ok: false, error: err.message }),
            });
            return;
        }
        if (msg.method === 'setPowerSourcePlanSwitch') {
            env.respond({
                id: msg.id,
                ok: true,
                result: {
                    enabled: msg.payload.enabled,
                    lowBatteryThresholdPercent: settings.powerSourcePlan.lowBatteryThresholdPercent,
                },
            });
            return;
        }
        if (msg.method === 'getActivePlan' || msg.method === 'getActivePlanReason') {
            env.respond({ id: msg.id, ok: true, result: {} });
            return;
        }
        origPost(msg);
    };

    const origConsoleError = console.error;
    console.error = (...args) => failures.push(args);
    t.after(() => { console.error = origConsoleError; });

    initSettingsStore();
    if (loaded) await publishSettings();
    const { initActivePlan } = await import(`../src/VoltManager/wwwroot/js/sections/power-plans/active-plan.js?case=${caseId}`);
    initActivePlan();

    const powerCalls = () => calls.filter(m => !['getActivePlan', 'getActivePlanReason', 'getSettings', 'getSystemInfo'].includes(m));

    return {
        window, settings, pending, switchWrites, planToggle, gamingToggle, threshold, planControl, gamingControl,
        overrideChip, overrideLabel, failures,
        get calls() { return powerCalls(); },
        get saves() { return saves; },
        publishSettings,
        rejectSave() {
            const req = env.sent.findLast(msg => msg.method === 'saveSettings');
            env.respond({ id: req.id, ok: true, result: { success: false } });
        },
        emitDocument(type, detail) { document.dispatchEvent(new env.CustomEvent(type, { detail })); },
        emitHost(event, data) { env.respond({ event, data }); },
    };
}

test('dashboard uses shared settings and gaming mode state without duplicated bootstrap RPCs', async (t) => {
    const h = await createHarness(t, { caseId: 'shared', loaded: true, gamingActive: true });

    assert.deepEqual(h.calls, ['getPowerSourcePlanState']);
    assert.equal(h.overrideChip.classList.contains('hidden'), false);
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

test('dashboard waits for settingsloaded and preserves power-source changes emitted beforehand', async (t) => {
    const h = await createHarness(t, { caseId: 'wait' });
    assert.deepEqual(h.calls, []);

    h.emitHost('powerSourcePlanChanged', { enabled: true, lowBatteryThresholdPercent: 37 });
    assert.equal(h.planToggle.dataset.on, 'true');
    h.emitDocument('settingsloaded');
    assert.deepEqual(h.calls, [], 'the event alone is insufficient without the shared settings');

    await h.publishSettings();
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

test('dashboard preserves cached settings if the power-source query rejects', async (t) => {
    const h = await createHarness(t, { caseId: 'reject', loaded: true });
    h.pending[0].reject(new Error('host offline'));
    await flushPromises();

    assert.equal(h.planToggle.dataset.on, 'false');
    assert.equal(h.threshold.value, '30');
    assert.deepEqual(h.calls, ['getPowerSourcePlanState']);
    assert.deepEqual(h.failures, []);
});

test('dashboard discards an in-flight initial query after local power-source edits', async (t) => {
    const h = await createHarness(t, { caseId: 'discard', loaded: true });
    h.planControl.dispatchEvent({ type: 'click', target: h.planControl });
    await flushPromises();
    h.threshold.value = '28';
    h.threshold.dispatchEvent({ type: 'change', target: h.threshold });
    h.pending[0].resolve({ enabled: false, lowBatteryThresholdPercent: 15 });
    await flushPromises();

    assert.equal(h.planToggle.dataset.on, 'true');
    assert.equal(h.threshold.value, '28');
    assert.equal(h.settings.powerSourcePlan.lowBatteryThresholdPercent, 28);
    assert.equal(h.saves, 1);
    assert.deepEqual(h.calls, ['getPowerSourcePlanState', 'setPowerSourcePlanSwitch']);
});

test('late switch replies do not undo a newer host event, user toggle, or threshold edit', async (t) => {
    const h = await createHarness(t, { caseId: 'late', loaded: true, holdSwitch: true });
    h.planControl.dispatchEvent({ type: 'click', target: h.planControl });
    assert.equal(h.switchWrites[0].snapshot.enabled, true);
    h.emitHost('powerSourcePlanChanged', { enabled: true, lowBatteryThresholdPercent: 30 });
    h.planControl.dispatchEvent({ type: 'click', target: h.planControl });
    assert.equal(h.switchWrites[1].snapshot.enabled, false);
    h.emitHost('powerSourcePlanChanged', { enabled: false, lowBatteryThresholdPercent: 30 });
    h.switchWrites[1].reply();
    h.switchWrites[0].reply();
    await flushPromises();
    assert.equal(h.planToggle.dataset.on, 'false', 'host is off; response from first click must not resurrect on');
    assert.equal(h.settings.powerSourcePlan.enabled, false);

    h.planControl.dispatchEvent({ type: 'click', target: h.planControl });
    h.threshold.value = '26';
    h.threshold.dispatchEvent({ type: 'change', target: h.threshold });
    h.switchWrites[2].reply();
    await flushPromises();
    assert.equal(h.planToggle.dataset.on, 'true', 'the switch still commits its own value');
    assert.equal(h.settings.powerSourcePlan.enabled, true);
    assert.equal(h.threshold.value, '26');
    assert.equal(h.settings.powerSourcePlan.lowBatteryThresholdPercent, 26);

    h.planControl.dispatchEvent({ type: 'click', target: h.planControl });
    h.emitHost('powerSourcePlanChanged', { enabled: false, lowBatteryThresholdPercent: 26 });
    h.switchWrites[3].reject(new Error('old response'));
    await flushPromises();
    assert.equal(h.planToggle.dataset.on, 'false', 'late rejection cannot roll back confirmed state');
    assert.equal(h.settings.powerSourcePlan.enabled, false);
});

test('dashboard recovery does not apply the last pre-failure power event to the fresh snapshot', async (t) => {
    const h = await createHarness(t, { caseId: 'recovery', loaded: true });
    h.emitHost('powerSourcePlanChanged', { enabled: true, lowBatteryThresholdPercent: 37 });
    assert.equal(h.planToggle.dataset.on, 'true');

    const saving = saveSettingsNow();
    h.rejectSave();
    await assert.rejects(saving);

    const fresh = { powerSourcePlan: { enabled: false, lowBatteryThresholdPercent: 24 } };
    await h.publishSettings(fresh);
    assert.equal(h.planToggle.dataset.on, 'false');
    assert.equal(h.threshold.value, '24');
    assert.equal(h.window.__voltSettings.get().powerSourcePlan.enabled, false);

    h.pending[0].resolve({ enabled: true, lowBatteryThresholdPercent: 38 });
    await flushPromises();
    assert.equal(h.planToggle.dataset.on, 'false', 'an old read must not undo the recovered state');
});

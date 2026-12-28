import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { installLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';
import { initSettingsStore } from '../src/VoltManager/wwwroot/js/sections/overview/settings-store.js';
import { initRules } from '../src/VoltManager/wwwroot/js/sections/automations/rules.js';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';

const source = name => readFileSync(new URL('../src/VoltManager/wwwroot/' + name, import.meta.url), 'utf8');
const flush = () => new Promise(resolve => setImmediate(resolve));

async function bootRealSettingsPath(t, { initialLang = 'en' } = {}) {
    const env = installBrowser({ storage: { volt_lang: initialLang } });
    t.after(env.restore);
    const { document, window } = env;

    // Derive controls from the actual markup: fabricated IDs would hide a cleanup regression.
    const nodes = new Map();
    for (const [, id] of source('index.html').matchAll(/<input\b[^>]*\bid="([^"]+)"[^>]*>/g)) {
        const el = new FakeNode({ id, tagName: 'INPUT' });
        document.registerId(el);
        nodes.set(id, el);
    }

    const errors = [];
    const origError = console.error;
    console.error = (...args) => errors.push(args);
    t.after(() => { console.error = origError; });

    installBridge();
    const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {}, power: {} }) });
    await i18n.ready;
    installLifecycle();
    initSettingsStore();
    initRules();

    const loadPromise = window.VoltSettingsStore.loadSettings();
    const getSettingsReq = env.sent.find(m => m.method === 'getSettings');
    assert.ok(getSettingsReq, 'loadSettings must request getSettings from the host');
    return { env, document, window, nodes, errors, i18n, loadPromise, getSettingsReq };
}

test('settings bootstrap exposes __voltSettings only after getSettings resolves and wires rule inputs', async (t) => {
    const ctx = await bootRealSettingsPath(t, { initialLang: 'en' });
    const { env, window, nodes, errors, loadPromise, getSettingsReq } = ctx;

    assert.equal(window.__voltSettings, undefined, '__voltSettings must stay undefined before getSettings resolves');

    const rules = ['saver', 'balanced', 'performance'].map((id, i) => ({
        id, thresholdPct: 10 + i * 20, durationMinutes: i + 1, enabled: true,
    }));
    const settings = { rules, masterAutomationEnabled: true };
    env.respond({ id: getSettingsReq.id, ok: true, result: { settings, startWithWindows: true } });
    await loadPromise;

    assert.deepEqual(errors, [], 'a bootstrap error also disconnects appearance, widgets and app profiles');
    assert.ok(env.documentEvents.some(e => e.type === 'settingsloaded'));
    assert.equal(window.__voltSettings.get(), settings);
    assert.equal(window.__voltSettings.startWithWindows, true);
    assert.equal(settings.language, 'en', 'language must be synced from I18n before exposing settings');

    let saves = 0;
    const expectSave = () => {
        const pending = [...env.timers].filter(([, timer]) => timer.delay === 400);
        assert.equal(pending.length, 1, 'every edit schedules one debounced save');
        env.timers.delete(pending[0][0]);
        saves++;
    };
    for (const rule of rules) {
        const threshold = nodes.get(`rule-${rule.id}-threshold`);
        const minutes = nodes.get(`rule-${rule.id}-minutes`);
        const toggle = nodes.get(`rule-${rule.id}-toggle`);
        assert.equal(threshold.value, rule.thresholdPct);
        assert.equal(minutes.value, rule.durationMinutes);
        assert.equal(toggle.checked, true);
        threshold.value = '42';
        threshold.dispatchEvent({ type: 'change', target: threshold });
        assert.equal(rule.thresholdPct, 42);
        expectSave();
        minutes.value = '7';
        minutes.dispatchEvent({ type: 'change', target: minutes });
        assert.equal(rule.durationMinutes, 7);
        expectSave();
        threshold.value = '100';
        threshold.dispatchEvent({ type: 'change', target: threshold });
        assert.equal(rule.thresholdPct, 42, 'invalid edits preserve the previous value');
        expectSave();
        toggle.checked = false;
        toggle.dispatchEvent({ type: 'change', target: toggle });
        assert.equal(rule.enabled, false);
        expectSave();
    }
    const master = nodes.get('master-toggle');
    master.checked = false;
    master.dispatchEvent({ type: 'change', target: master });
    assert.equal(settings.masterAutomationEnabled, false);
    expectSave();
    assert.equal(saves, 13);
});

test('settings save debounce persists the latest state once with current language', async (t) => {
    const ctx = await bootRealSettingsPath(t, { initialLang: 'en' });
    const { env, window, loadPromise, getSettingsReq } = ctx;

    const rules = ['saver', 'balanced', 'performance'].map((id, i) => ({
        id, thresholdPct: 10 + i * 20, durationMinutes: i + 1, enabled: true,
    }));
    const settings = { rules, masterAutomationEnabled: true, marker: 1 };
    env.respond({ id: getSettingsReq.id, ok: true, result: { settings, startWithWindows: false } });
    await loadPromise;

    settings.language = 'it';
    window.VoltSettingsStore.save();
    settings.marker = 2;
    window.VoltSettingsStore.save();

    const saveTimers = [...env.timers.values()].filter(timer => timer.delay === 400);
    assert.equal(saveTimers.length, 1);
    env.fireFirstDelay(400);
    await flush();

    const saves = env.sent.filter(msg => msg.method === 'saveSettings');
    assert.equal(saves.length, 1);
    assert.equal(saves[0].payload.marker, 2);
    assert.equal(saves[0].payload.language, 'en');
});

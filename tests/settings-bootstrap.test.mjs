import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { installLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';
import { initSettingsStore } from '../src/VoltManager/wwwroot/js/sections/settings/settings-recovery.js';
import { loadSettings, saveSettings, saveSettingsNow, syncMonitoringFromHost } from '../src/VoltManager/wwwroot/js/shared/settings-store.js';
import { initRules } from '../src/VoltManager/wwwroot/js/sections/automations/rules.js';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';

const source = name => readFileSync(new URL('../src/VoltManager/wwwroot/' + name, import.meta.url), 'utf8');
const flush = () => new Promise(resolve => setImmediate(resolve));

async function bootRealSettingsPath(t, { initialLang = 'en', monitoringInitiallyDisabled = false } = {}) {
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

    for (const id of ['vm-settings-recovery', 'vm-settings-recovery-message', 'vm-settings-retry']) {
        const node = new FakeNode({ id, tagName: id.endsWith('retry') ? 'BUTTON' : 'DIV' });
        node.hidden = true;
        document.registerId(node);
        nodes.set(id, node);
    }

    const monitoring = document.registerId(new FakeNode({ id: 'btn-monitoring-toggle', tagName: 'BUTTON' }));
    monitoring.disabled = monitoringInitiallyDisabled;
    monitoring.toggleAttribute = (name, value) => value
        ? monitoring.setAttribute(name, '') : monitoring.removeAttribute(name);
    nodes.set(monitoring.id, monitoring);

    const errors = [];
    const origError = console.error;
    console.error = (...args) => errors.push(args);
    t.after(() => { console.error = origError; });

    installBridge();
    const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {}, power: {} }) });
    await i18n.ready;
    installLifecycle().reset();
    initSettingsStore();
    initRules();

    const loadPromise = loadSettings();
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
    saveSettings();
    settings.marker = 2;
    saveSettings();

    const saveTimers = [...env.timers.values()].filter(timer => timer.delay === 400);
    assert.equal(saveTimers.length, 1);
    env.fireFirstDelay(400);
    await flush();

    const saves = env.sent.filter(msg => msg.method === 'saveSettings');
    assert.equal(saves.length, 1);
    assert.equal(saves[0].payload.marker, 2);
    assert.equal(saves[0].payload.language, 'en');
});


const validSettings = (marker = 1) => ({ rules: [], masterAutomationEnabled: true, language: 'en', marker });

function answerSystemInfo(ctx) {
    const req = ctx.env.sent.find(m => m.method === 'getSystemInfo');
    ctx.env.respond({ id: req.id, ok: true, result: { hasBattery: false } });
}

test('failed bootstrap does not arm a future save before a successful retry', async (t) => {
    const ctx = await bootRealSettingsPath(t);
    const { env, window, nodes, loadPromise, getSettingsReq } = ctx;
    answerSystemInfo(ctx);
    env.respond({ id: getSettingsReq.id, ok: false, error: 'Synthetic read failure' });
    await loadPromise;

    saveSettings();
    await assert.rejects(saveSettingsNow(), /settings/i);
    assert.equal([...env.timers.values()].some(timer => timer.delay === 400), false);
    assert.equal(window.__voltSettings, undefined);
    assert.equal(nodes.get('vm-settings-recovery').hidden, false);

    const retry = nodes.get('vm-settings-retry');
    for (const attempt of [2, 3]) {
        retry.dispatchEvent({ type: 'click', target: retry });
        retry.dispatchEvent({ type: 'click', target: retry });
        const reads = env.sent.filter(req => req.method === 'getSettings');
        assert.equal(reads.length, attempt, 'repeat clicks share one pending read');
        const ok = attempt === 3;
        env.respond({ id: reads.at(-1).id, ok, result: ok ? { settings: {...validSettings(55), language: 'es'}, resolvedLanguage: 'es' } : null,
            error: 'Synthetic retry failure' });
        await flush();
        assert.equal(nodes.get('vm-settings-recovery').hidden, ok);
    }

    assert.equal(window.__voltSettings.get().marker, 55);
    assert.equal(window.__voltSettings.get().language, 'es');
    assert.equal(env.sent.filter(req => ['saveSettings', 'setLanguage'].includes(req.method)).length, 0);
});

for (const preDisabled of [false, true]) {
    test(`monitoring uses native disable without overwriting an independent disable (preexisting=${preDisabled})`, async (t) => {
        const { env, nodes, loadPromise, getSettingsReq } = await bootRealSettingsPath(t, {
            monitoringInitiallyDisabled: preDisabled,
        });
        const monitoring = nodes.get('btn-monitoring-toggle');
        assert.equal(monitoring.disabled, true);
        assert.equal(!!monitoring.inert, false);
        assert.equal(monitoring.getAttribute('data-vm-settings-locked'), '');

        env.respond({ id: getSettingsReq.id, ok: true, result: { settings: {} } });
        await loadPromise;
        assert.equal(monitoring.disabled, true, 'a malformed reply does not authorize monitoring');

        const retry = nodes.get('vm-settings-retry');
        retry.dispatchEvent({ type: 'click', target: retry });
        const read = env.sent.findLast(m => m.method === 'getSettings');
        env.respond({ id: read.id, ok: true, result: { settings: validSettings() } });
        await flush();
        assert.equal(monitoring.disabled, preDisabled);
        assert.equal(monitoring.getAttribute('data-vm-settings-locked'), null);
    });
}

test('first valid reply on Retry migrates the original legacy language even after a host language event', async (t) => {
    const ctx = await bootRealSettingsPath(t, { initialLang: 'it' });
    const { env, window, nodes, loadPromise, getSettingsReq, i18n } = ctx;
    answerSystemInfo(ctx);
    env.respond({ id: getSettingsReq.id, ok: false, error: 'Synthetic read failure' });
    await loadPromise;
    env.respond({ event: 'languageChanged', data: { language: 'es' } });
    await flush();
    assert.equal(i18n.getLang(), 'es');

    const retry = nodes.get('vm-settings-retry');
    retry.dispatchEvent({ type: 'click', target: retry });
    const second = env.sent.findLast(m => m.method === 'getSettings');
    env.respond({ id: second.id, ok: true, result: { settings: {...validSettings(), language: ''}, resolvedLanguage: 'es' } });
    await flush();
    const writes = env.sent.filter(m => m.method === 'setLanguage');
    assert.equal(window.__voltSettings.get().language, 'it');
    assert.deepEqual(writes.map(m => m.payload.language), ['it']);
    assert.equal(env.sent.filter(m => m.method === 'saveSettings').length, 0);
});

test('a malformed reply cannot publish an empty writable settings store', async (t) => {
    const ctx = await bootRealSettingsPath(t);
    ctx.env.respond({ id: ctx.getSettingsReq.id, ok: true, result: { settings: {} } });
    assert.equal(await ctx.loadPromise, null);
    assert.equal(ctx.window.__voltSettings, undefined);
    assert.equal(ctx.nodes.get('vm-settings-recovery').hidden, false);
});

for (const outcome of ['negative acknowledgement', 'lost acknowledgement']) {
    test(`save ${outcome} blocks stale writes until the user fetches authoritative settings`, async (t) => {
        const ctx = await bootRealSettingsPath(t);
        const { env, window, nodes, loadPromise, getSettingsReq } = ctx;
        answerSystemInfo(ctx);
        env.respond({ id: getSettingsReq.id, ok: true, result: { settings: validSettings() } });
        await loadPromise;
        await flush();
        window.__voltSettings.get().marker = 2;
        saveSettings();
        env.fireFirstDelay(400);
        const request = env.sent.filter(m => m.method === 'saveSettings').at(-1);
        const oldRefresh = syncMonitoringFromHost();
        const oldRead = env.sent.filter(req => req.method === 'getSettings').at(-1);

        // A later attempted edit was never acknowledged by the host.
        window.__voltSettings.get().marker = 3;
        saveSettings();
        if (outcome === 'lost acknowledgement') env.fireFirstDelay(120000);
        else env.respond({ id: request.id, ok: true, result: { success: false } });
        await flush();
        assert.equal(nodes.get('vm-settings-recovery').hidden, false);
        assert.equal([...env.timers.values()].some(timer => timer.delay === 400), false);
        saveSettings();
        assert.equal([...env.timers.values()].some(timer => timer.delay === 400), false);

        const retry = nodes.get('vm-settings-retry');
        retry.dispatchEvent({ type: 'click', target: retry });
        const reads = env.sent.filter(req => req.method === 'getSettings');
        assert.equal(reads.length, 3);
        // In the lost-ACK case the host did commit marker 2 before the connection failed.
        const actual = outcome === 'lost acknowledgement' ? 2 : 1;
        env.respond({ id: reads.at(-1).id, ok: true, result: {
            settings: { ...validSettings(actual), language: '' }, resolvedLanguage: 'es',
        } });
        await flush();
        env.respond({ id: oldRead.id, ok: true, result: { settings: validSettings(99) } });
        assert.equal(await oldRefresh, false, 'a stale host refresh must not overwrite recovery');
        assert.equal(window.__voltSettings.get().marker, actual);
        assert.equal(window.__voltSettings.get().language, 'es');
        assert.equal(env.sent.filter(m => m.method === 'setLanguage').length, 0, 'not a first-load migration');
        assert.equal(nodes.get('vm-settings-recovery').hidden, true);
        assert.equal(env.sent.filter(m => m.method === 'saveSettings').length, 1, 'retry never replays a write');
    });
}


test('a queued save must not report success after its settings generation is replaced', async (t) => {
    const { env, window, getSettingsReq, loadPromise } = await bootRealSettingsPath(t);
    const system = env.sent.find(m => m.method === 'getSystemInfo');
    env.respond({ id: system.id, ok: true, result: {} });
    env.respond({ id: getSettingsReq.id, ok: true, result: { settings: validSettings(1) } });
    await loadPromise;
    const writing = saveSettingsNow();
    const write = env.sent.find(m => m.method === 'saveSettings');
    const obsolete = assert.rejects(saveSettingsNow(), /settings/i);
    const obsoleteAck = assert.rejects(writing, /settings/i);

    initSettingsStore();
    const loading = loadSettings();
    const replacement = env.sent.findLast(m => m.method === 'getSettings');
    env.respond({ id: replacement.id, ok: true, result: { settings: validSettings(2) } });
    await loading;
    env.respond({ id: write.id, ok: true, result: { success: true } });
    await Promise.all([obsolete, obsoleteAck]);
    assert.equal(window.__voltSettings.get().marker, 2);
    assert.equal(env.sent.filter(m => m.method === 'saveSettings').length, 1);
});

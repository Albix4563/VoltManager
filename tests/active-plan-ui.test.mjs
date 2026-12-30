import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { event, FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initSettingsStore, loadSettings } from '../src/VoltManager/wwwroot/js/sections/overview/settings-store.js';

const html = readFileSync(new URL('../src/VoltManager/wwwroot/index.html', import.meta.url), 'utf8');
const selectorMarkup = html.slice(html.indexOf('id="plan-control"'), html.indexOf('id="manual-override-chip"'));
const planIds = ['powerSaver', 'balanced', 'performance'];
const settle = () => new Promise(resolve => setImmediate(resolve));
let caseId = 0;

function wireDialogNode(env, node) {
    node.ownerDocument = env.document;
    node.contains = child => {
        while (child) {
            if (child === node) return true;
            child = child.parentElement;
        }
        return false;
    };
    return node;
}

async function setup(t, { withOverride = false } = {}) {
    const env = installBrowser();
    t.after(env.restore);
    installBridge();
    const settings = { language: 'en', masterAutomationEnabled: true, rules: [], welcomeCompleted: true };
    const catalog = createI18n({
        surface: 'dashboard',
        load: async () => ({core: {action_override_failed: 'Synthetic inline feedback'}}),
        storage: env.localStorage, warn() {},
    });
    await catalog.ready;
    const plans = [...selectorMarkup.matchAll(/<button\b([^>]*\bdata-plan="([^"]+)"[^>]*)>/g)].map(([, attrs, plan]) => {
        const node = new FakeNode({tagName:'BUTTON', classes: attrs.match(/\bclass="([^"]*)"/)?.[1].split(' '), dataset: {plan}});
        const pressed = attrs.match(/\baria-pressed="([^"]*)"/)?.[1];
        if (pressed != null) node.setAttribute('aria-pressed', pressed);
        return node;
    });
    const pill = env.document.registerId(new FakeNode({ id: 'plan-pill' }));
    pill.hidden = /<div[^>]*id="plan-pill"[^>]*\bhidden(?=[\s>])/.test(selectorMarkup);
    env.document.registerSelector('#plan-control button', plans);

    const list = method => env.sent.filter(req => req.method === method);
    function reply(method, result, ok = true, index = list(method).length - 1) {
        const request = list(method)[index];
        assert.ok(request, method);
        env.respond({id: request.id, ok, result, error: 'Synthetic active plan failure'});
    }
    const emit = plan => env.respond({event: 'activePlanChanged', data: {plan}});
    let option, error;
    if (withOverride) {
        const overlay = wireDialogNode(env, env.document.body.appendChild(new FakeNode({
            id: 'manual-override-overlay', classes: ['hidden'],
        })));
        const panel = wireDialogNode(env, overlay.appendChild(new FakeNode({tagName: 'DIV'})));
        overlay.registerQuery('[role="dialog"]', panel);
        option = panel.appendChild(new FakeNode({tagName: 'BUTTON', dataset: {hours: '1'}}));
        env.document.registerSelector('.manual-override-option', [option]);
        error = env.document.registerId(new FakeNode({id: 'manual-override-error'}));
        error.hidden = true;
        const oldError = console.error;
        console.error = () => {};
        t.after(() => { console.error = oldError; });
        initSettingsStore();
        const ready = loadSettings();
        reply('getSettings', { settings, resolvedLanguage: 'en', startWithWindows: false });
        await ready;
    }
    const mod = await import('../src/VoltManager/wwwroot/js/sections/power-plans/active-plan.js?case=' + (++caseId));
    mod.initActivePlan();
    return {
        list, reply, emit, pill, error,
        choosePerformance() { mod.openOverrideModal('performance'); option.dispatchEvent(event('click')); },
        assertSelected(plan) {
            const expected = plan ? [plan] : [];
            assert.deepEqual(plans.filter(node => node.classList.contains('text-secondary-container')).map(node => node.dataset.plan), expected);
            assert.deepEqual(plans.map(node => node.getAttribute('aria-pressed')), planIds.map(id => id === plan ? 'true' : 'false'));
            assert.equal(pill.hidden, !plan);
        },
    };
}

test('plan controls have no selected default in the HTML before scripts run', () => {
    assert.match(selectorMarkup, /id="plan-pill"[^>]*\bhidden(?=[\s>])/);
    assert.doesNotMatch(selectorMarkup, /text-secondary-container|font-semibold/);
    assert.equal([...selectorMarkup.matchAll(/aria-pressed="false"/g)].length, 3);
});

for (const [label, reply, ok] of [
    ['explicit null', {planId:null}, true],
    ['missing ID', {}, true],
    ['custom plan', {planId:'synthetic-custom'}, true],
    ['wrong type', {planId: ['balanced']}, true],
    ['failed read', null, false],
]) {
    test('plan selection remains neutral for ' + label, async (t) => {
        const h = await setup(t);
        h.assertSelected();
        h.reply('getActivePlan', reply, ok);
        await settle();
        h.assertSelected();
        assert.equal(h.list('getActivePlan').length, 1);
    });
}

test('read and pushed observations select only their confirmed built-in plan', async (t) => {
    const h = await setup(t);
    h.reply('getActivePlan', {planId:'powerSaver'});
    await settle();
    h.assertSelected('powerSaver');
    h.emit('balanced');
    h.assertSelected('balanced');
    h.emit('performance');
    h.assertSelected('performance');
    h.emit(null);
    h.assertSelected();
});

for (const [plan, ok] of [['performance', true], [null, true], ['powerSaver', false]]) {
    test('late initial read cannot replace newer observation ' + plan + ' / ' + ok, async (t) => {
        const h = await setup(t);
        h.emit(plan);
        h.reply('getActivePlan', {planId:'balanced'}, ok);
        await settle();
        h.assertSelected(plan);
    });
}

test('pending and rejected manual override never select its target and keep the last observation', async (t) => {
    const h = await setup(t, {withOverride:true});
    h.reply('getActivePlan', {planId:'balanced'});
    await settle();
    h.choosePerformance();
    assert.equal(h.list('setManualOverride').length, 1);
    h.assertSelected('balanced');
    h.reply('setManualOverride', {success:false});
    await settle();
    h.assertSelected('balanced');
    assert.equal(h.error.hidden, false);
    assert.equal(h.list('getActivePlan').length, 1);
});

for (const observation of ['powerSaver', null]) {
    test('successful override without event waits for a verified read: ' + observation, async (t) => {
        const h = await setup(t, {withOverride:true});
        h.choosePerformance();
        h.assertSelected();
        h.reply('setManualOverride', {success:true, override:{plan:'performance'}});
        await settle();
        assert.equal(h.list('getActivePlan').length, 2);
        h.reply('getActivePlan', {planId:'balanced'}, true, 0); // Superseded bootstrap read.
        await settle();
        h.assertSelected();
        h.reply('getActivePlan', {planId:observation}, true, 1);
        await settle();
        h.assertSelected(observation);
    });
}

test('a live observation during successful override takes priority and avoids a redundant read', async (t) => {
    const h = await setup(t, {withOverride:true});
    h.choosePerformance();
    h.emit('powerSaver');
    h.reply('setManualOverride', {success:true, override:{plan:'performance'}});
    await settle();
    h.assertSelected('powerSaver');
    assert.equal(h.list('getActivePlan').length, 1);
});

test('after acknowledged change, old selection clears until a fresh observation, not a delayed read', async (t) => {
    const h = await setup(t, {withOverride:true});
    h.reply('getActivePlan', {planId:'balanced'});
    await settle();
    h.choosePerformance();
    h.assertSelected('balanced'); // Last actual observation, not the requested target.
    h.reply('setManualOverride', {success:true, override:{plan:'performance'}});
    await settle();
    h.assertSelected();
    assert.equal(h.list('getActivePlan').length, 2);
    h.emit(null);
    h.reply('getActivePlan', {planId:'performance'});
    await settle();
    h.assertSelected();
});

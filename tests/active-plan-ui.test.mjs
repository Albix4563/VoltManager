import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { event, FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initActionFeedback, reportActionFailure } from '../src/VoltManager/wwwroot/js/core/action-feedback.js';
import { initSettingsStore } from '../src/VoltManager/wwwroot/js/sections/settings/settings-recovery.js';
import { loadSettings } from '../src/VoltManager/wwwroot/js/shared/settings-store.js';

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
    let option, error, warning, foreverOption, confirm, cancel, clear, globalPanel, globalMessage, overlay, chip;
    if (withOverride) {
        overlay = wireDialogNode(env, env.document.body.appendChild(new FakeNode({
            id: 'manual-override-overlay', classes: ['hidden'],
        })));
        const panel = wireDialogNode(env, overlay.appendChild(new FakeNode({tagName: 'DIV'})));
        overlay.registerQuery('[role="dialog"]', panel);
        option = panel.appendChild(new FakeNode({tagName: 'BUTTON', dataset: {hours: '1'}}));
        foreverOption = panel.appendChild(new FakeNode({tagName: 'BUTTON', dataset: {forever: 'true'}}));
        env.document.registerSelector('.manual-override-option', [option, foreverOption]);
        function add(id, options, parent = panel) {
            return env.document.registerId(parent.appendChild(new FakeNode({ id, ...options })));
        }
        error = add('manual-override-error');
        error.hidden = true;
        warning = add('manual-override-warning', {classes: ['hidden']});
        warning.textContent = catalog.t('override_forever_warning');
        confirm = add('btn-manual-override-confirm', {tagName: 'BUTTON', classes: ['hidden']});
        cancel = add('btn-manual-override-cancel', {tagName: 'BUTTON'});
        chip = add('manual-override-chip', {}, env.document.body);
        clear = add('btn-clear-manual-override', {tagName: 'BUTTON'}, chip);
        globalPanel = add('vm-action-feedback', {}, env.document.body);
        globalPanel.hidden = true;
        globalMessage = add('vm-action-feedback-message', {}, globalPanel);
        initActionFeedback();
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
        list, reply, emit, pill, error, warning, globalPanel, globalMessage, catalog, overlay, chip,
        setObservedOverride: mod.renderOverrideStatus,
        open(plan) { mod.openOverrideModal(plan); },
        choosePerformance() { mod.openOverrideModal('performance'); option.dispatchEvent(event('click')); },
        chooseForever() { foreverOption.dispatchEvent(event('click')); },
        confirm() { confirm.dispatchEvent(event('click')); },
        cancel() { cancel.dispatchEvent(event('click')); },
        clear() { clear.dispatchEvent(event('click')); },
        timeout(method) {
            const timeouts = [...env.timers.entries()].filter(([, timer]) => timer.delay === 120000);
            assert.ok(list(method).length, method);
            env.fireTimer(timeouts.at(-1)[0]);
        },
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

test('Dev already keeps the explicit permanent warning separate from a rejected confirmation', async t => {
    const h = await setup(t, {withOverride: true});
    h.open('performance');
    h.chooseForever();
    const warning = h.warning.textContent;
    assert.equal(h.warning.classList.contains('hidden'), false);
    h.confirm();
    h.reply('setManualOverride', undefined, false);
    await settle();
    assert.equal(h.error.hidden, false);
    assert.ok(h.error.textContent);
    assert.equal(h.warning.classList.contains('hidden'), false);
    assert.equal(h.warning.textContent, warning);
    assert.equal(h.globalPanel.hidden, true);
});

test('Dev already directs rejection of the clear on the chip to the visible page alert, not the closed dialog', async t => {
    const h = await setup(t, {withOverride: true});
    h.clear();
    h.reply('clearManualOverride', undefined, false);
    await settle();
    assert.equal(h.overlay.classList.contains('hidden'), true);
    assert.equal(h.error.hidden, true);
    assert.equal(h.globalPanel.hidden, false);
    assert.ok(h.globalMessage.textContent);
});

for (const ok of [true, false]) {
    test('a late apply ' + (ok ? 'success' : 'failure') + ' cannot alter a different override dialog', async t => {
        const h = await setup(t, {withOverride: true});
        h.choosePerformance();
        h.cancel();
        h.open('powerSaver'); // Public entry point also used by the Monitoring topbar.
        assert.equal(h.overlay.classList.contains('hidden'), false);
        h.reply('setManualOverride', { success: true, override: { plan: 'performance' } }, ok);
        await settle();
        assert.equal(h.overlay.classList.contains('hidden'), false);
        assert.equal(h.error.hidden, true);
        assert.equal(h.globalPanel.hidden, ok);
        assert.equal(h.list('setManualOverride').length, 1);
    });
}

test('a timed-out permanent override keeps the warning and explains that its outcome was not confirmed', async t => {
    const h = await setup(t, {withOverride: true});
    h.open('performance');
    h.chooseForever();
    h.confirm();
    h.timeout('setManualOverride');
    await settle();
    assert.equal(h.warning.classList.contains('hidden'), false);
    assert.equal(h.error.hidden, false);
    assert.equal(h.error.textContent, h.catalog.t('rpc_timeout'));
    const copy = h.error.textContent;
    await h.catalog.onHostLanguageChanged({ language: 'es' });
    assert.equal(h.error.textContent, h.catalog.t('rpc_timeout'));
    assert.notEqual(h.error.textContent, copy);
    assert.equal(h.list('setManualOverride').length, 1);
});

test('a timed-out clear goes to the page only, retains the observed chip and never replays', async t => {
    const h = await setup(t, {withOverride: true});
    h.setObservedOverride({ plan: 'performance' });
    h.clear();
    h.timeout('clearManualOverride');
    await settle();
    assert.equal(h.error.hidden, true);
    assert.equal(h.globalPanel.hidden, false);
    assert.equal(h.globalMessage.textContent, h.catalog.t('rpc_timeout'));
    assert.equal(h.chip.classList.contains('hidden'), false);
    const copy = h.globalMessage.textContent;
    await h.catalog.onHostLanguageChanged({ language: 'es' });
    assert.equal(h.globalMessage.textContent, h.catalog.t('rpc_timeout'));
    assert.notEqual(h.globalMessage.textContent, copy);
    h.reply('clearManualOverride', { success: true, override: null }); // Outdated ACK after timeout.
    await settle();
    assert.equal(h.chip.classList.contains('hidden'), false);
    assert.equal(h.list('clearManualOverride').length, 1);
});

test('a settled error from clearing an override does not outlive a new successful, explicit clear', async t => {
    const h = await setup(t, {withOverride: true});
    h.clear();
    h.reply('clearManualOverride', undefined, false);
    await settle();
    assert.equal(h.globalPanel.hidden, false);
    h.clear();
    h.reply('clearManualOverride', { success: true, override: null });
    await settle();
    assert.equal(h.globalPanel.hidden, true);
    assert.equal(h.list('clearManualOverride').length, 2);
});

test('a set retry dismisses only its own prior page failure, and only after a true acknowledgement', async t => {
    const h = await setup(t, {withOverride: true});
    h.choosePerformance();
    h.cancel();
    h.reply('setManualOverride', undefined, false);
    await settle();
    assert.equal(h.globalPanel.hidden, false);

    h.choosePerformance();
    h.reply('setManualOverride', { success: false });
    await settle();
    assert.equal(h.globalPanel.hidden, false);
    h.cancel();

    h.choosePerformance();
    h.reply('setManualOverride', { success: true, override: { plan: 'performance' } });
    await settle();
    assert.equal(h.globalPanel.hidden, true);
    assert.equal(h.list('setManualOverride').length, 3);
});

test('confirmed clear does not dismiss a newer notice from another action with the same copy', async t => {
    const h = await setup(t, {withOverride: true});
    h.clear();
    h.reply('clearManualOverride', undefined, false);
    await settle();
    h.clear();
    reportActionFailure(new Error('Synthetic separate source'), 'action_override_failed');
    h.reply('clearManualOverride', {success:true, override:null});
    await settle();
    assert.equal(h.globalPanel.hidden, false);
    assert.equal(h.globalMessage.textContent, h.catalog.t('action_override_failed'));
});

test('a clear acknowledgement cannot erase a newer error from a parallel clear', async t => {
    const h = await setup(t, {withOverride: true});
    h.clear();
    h.reply('clearManualOverride', undefined, false);
    await settle();
    h.clear();
    h.clear();
    h.reply('clearManualOverride', undefined, false, 2);
    await settle();
    h.reply('clearManualOverride', {success:true, override:null}, true, 1);
    await settle();
    assert.equal(h.globalPanel.hidden, false);
    // The later failed request still owns the banner and can be acknowledged by a later attempt.
    h.clear();
    h.reply('clearManualOverride', {success:true, override:null});
    await settle();
    assert.equal(h.globalPanel.hidden, true);
});

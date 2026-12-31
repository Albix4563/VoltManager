import test from 'node:test';
import assert from 'node:assert/strict';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';

const secret = 'FAKE-PRIVATE-CONTEXT';
const flush = () => new Promise(resolve => setImmediate(resolve));
const bridgeUrl = '../src/VoltManager/wwwroot/js';
async function setup(t, ids = []) {
    const env = installBrowser();
    t.after(env.restore);
    installBridge();
    const i18n = createI18n({ surface: 'dashboard', load: loadSurfaceCatalogs,
        view: env.window, doc: env.document, storage: env.localStorage, Event: env.CustomEvent });
    await i18n.ready;
    const elements = new Map(ids.map(id => [id, env.document.registerId(new FakeNode({ id }))]));
    async function reply(method, payload) {
        const { id } = env.sent.findLast(message => message.method === method);
        env.respond({ id, ...payload });
        await flush();
    }
    function click(id) { elements.get(id).dispatchEvent({ type: 'click' }); }
    return { ...env, i18n, elements, reply, click };
}

test('bridge does not trust raw text even with a known code; new language is used at presentation', async t => {
    const h = await setup(t);
    const pending = h.window.Host.call('fixture');
    const failure = assert.rejects(pending, e =>
        e.code === 'updateOfferExpired' && !e.message.includes(secret) && e.detail === undefined);
    await h.reply('fixture', { ok: false, code: 'updateOfferExpired', error: secret });
    await failure;
    const observed = await pending.catch(e => e);

    const notices = new Set();
    for (const language of ['it', 'en', 'es', 'zh']) {
        await h.i18n.onHostLanguageChanged({ language });
        const notice = h.window.Host.fail(observed);
        assert.equal(notice, h.i18n.t('rpc_updateOfferExpired'));
        notices.add(notice);
    }
    assert.equal(notices.size, 4);

    const unknown = h.window.Host.call('fixture');
    const generic = assert.rejects(unknown, e =>
        e.code === 'operationFailed' && e.message === h.i18n.t('rpc_operationFailed'));
    await h.reply('fixture', { ok: false, code: 'constructor', error: secret });
    await generic;
});

test('manual update check preserves offline, throttled, failed and successful statuses without host prose', async t => {
    const h = await setup(t, ['btn-check-updates', 'update-status']);
    const { initUpdatesSection } = await import(`${bridgeUrl}/sections/settings/updates-section.js?localized-status`);
    initUpdatesSection();
    const button = h.elements.get('btn-check-updates');
    const status = h.elements.get('update-status');
    for (const [result, key, failed] of [
        [{ status: 'offline' }, 'changelog_offline', true],
        [{ status: 'ratelimited' }, 'changelog_ratelimited', true],
        [{ status: 'error' }, 'msg_check_err', true],
        [{ status: 'ok' }, 'upd_status_no_release', false],
        [{ status: 'ok', latestVersion: '1.0.0' }, 'upd_status_current', false],
        [{ status: 'ok', latestVersion: '2.0.0-beta', updateAvailable: true }, 'upd_status_no_package', false],
    ]) {
        h.click('btn-check-updates');
        assert.equal(button.getAttribute('aria-disabled'), 'true');
        assert.equal(button.getAttribute('aria-busy'), 'true');
        const sent = h.sent.length;
        h.click('btn-check-updates');
        assert.equal(h.sent.length, sent, 'duplicate activation must not launch another check');
        await h.reply('checkForUpdates', { ok: true, result: { ...result, message: secret } });
        assert.equal(status.classList.contains('err'), failed);
        assert.equal(button.disabled, false);
        assert.equal(button.getAttribute('aria-disabled'), null);
        assert.equal(button.getAttribute('aria-busy'), null);
        const expected = h.i18n.format(h.i18n.t(key), { version: 'v2.0.0-beta' });
        assert.equal(status.textContent, expected);
    }
    const checks = h.sent.length;
    await h.i18n.onHostLanguageChanged({ language: 'es' });
    assert.equal(status.textContent, h.i18n.format(h.i18n.t('upd_status_no_package'), { version: 'v2.0.0-beta' }));
    assert.equal(h.sent.length, checks);
});

test('changelog shows local offline and failure copy, retries explicitly, and keeps no-release commits', async t => {
    const h = await setup(t, ['changelog-list', 'changelog-status', 'btn-refresh-changelog']);
    const { initChangelog } = await import(`${bridgeUrl}/core/overlays/changelog.js?localized-status`);
    initChangelog();
    h.click('btn-refresh-changelog');
    await h.reply('getReleaseHistory', { ok: false, error: secret });
    const status = h.elements.get('changelog-status');
    assert.equal(status.textContent, h.i18n.t('changelog_error'));
    h.click('btn-refresh-changelog');
    await h.reply('getReleaseHistory', { ok: true, result: { status: 'offline', message: secret } });
    assert.equal(status.textContent, h.i18n.t('changelog_offline'));
    h.click('btn-refresh-changelog');
    await h.reply('getReleaseHistory', { ok: true, result: {
        status: 'norelease', commits: [{ sha: 'abc123', message: 'Fixture commit', author: 'Fixture' }], message: secret,
    } });
    await h.i18n.onHostLanguageChanged({ language: 'en' });
    assert.equal(status.textContent, h.i18n.t('changelog_commits_only'));
    assert.match(h.elements.get('changelog-list').innerHTML, /Fixture commit/);
    assert.equal(h.sent.filter(m => m.method === 'getReleaseHistory').length, 3);
});

test('immediate power RPC failure relocalizes without executing, replaying, or resetting the expiry', async t => {
    const h = await setup(t, ['system-status']);
    h.window.confirm = () => true;
    const { initScheduled } = await import(`${bridgeUrl}/sections/automations/scheduled.js?localized-status`);
    initScheduled();
    await h.reply('getScheduledPowerAction', { ok: true, result: { enabled: false } });
    const btn = new FakeNode({ dataset: { powerAction: 'restart' } });
    const fire = () => h.document.dispatchEvent({
        type: 'click', target: { closest: selector => selector === '[data-power-action]' ? btn : null },
    });
    fire();
    await h.reply('executePowerAction', { ok: false, code: 'invalidPowerAction', error: secret });
    const notice = h.elements.get('system-status');
    const [[expiry, timer]] = [...h.timers.entries()].filter(([, entry]) => entry.delay === 4000);
    assert.equal(notice.textContent, h.i18n.t('rpc_invalidPowerAction'));
    assert.equal(notice.classList.contains('hidden'), false);
    assert.equal(btn.disabled, false);
    await h.i18n.onHostLanguageChanged({ language: 'zh' });
    assert.equal(notice.textContent, h.i18n.t('rpc_invalidPowerAction'));
    assert.match(notice.textContent, /电源/);
    assert.equal(h.timers.get(expiry), timer);
    assert.equal(h.sent.filter(m => m.method === 'executePowerAction').length, 1);
    h.fireTimer(expiry);
    await h.i18n.onHostLanguageChanged({ language: 'es' });
    assert.equal(notice.classList.contains('hidden'), true);
    assert.equal(notice.textContent, '');
});

test('update check never removes an independent native disabled state before or during a request', async t => {
    const h = await setup(t, ['btn-check-updates', 'update-status']);
    const { initUpdatesSection } = await import(`${bridgeUrl}/sections/settings/updates-section.js?independent-disabled`);
    initUpdatesSection();
    const button = h.elements.get('btn-check-updates');
    button.disabled = true;
    h.click('btn-check-updates');
    assert.equal(h.sent.length, 0);
    button.disabled = false;
    h.click('btn-check-updates');
    button.disabled = true; // An independent owner locks the button while the host is busy.
    await h.reply('checkForUpdates', { ok: false, code: 'operationFailed' });
    assert.equal(button.disabled, true);
    assert.equal(button.getAttribute('aria-busy'), null);
    assert.equal(button.getAttribute('aria-disabled'), null);
    h.click('btn-check-updates');
    assert.equal(h.sent.length, 1);
    button.disabled = false;
    h.click('btn-check-updates');
    assert.equal(h.sent.length, 2, 'only a new, explicit activation retries');
    await h.reply('checkForUpdates', { ok: true, result: { status: 'ok' } });
});

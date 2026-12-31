import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { initBridgeStatus } from '../src/VoltManager/wwwroot/js/core/bridge-feedback.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';

const markup = readFileSync(new URL('../src/VoltManager/wwwroot/index.html', import.meta.url), 'utf8');

test('shell wires one persistent, polite advisory and opts only explicit maintenance buttons into visible progress text', () => {
    const status = markup.match(/<div\b[^>]*\bid="vm-bridge-status"[^>]*>/g);
    assert.equal(status?.length, 1);
    for (const attr of ['class="sr-only"', 'role="status"', 'aria-live="polite"', 'aria-atomic="true"']) {
        assert.ok(status[0].includes(attr), attr);
    }
    const optedIn = [...markup.matchAll(/<button\b([^>]*)>([\s\S]*?)<\/button>/g)]
        .filter(([, , html]) => html.includes('data-vm-progress'));
    assert.deepEqual(optedIn.map(([, attrs]) => attrs.match(/\bid="([^"]+)"/)[1]).sort(),
        ['btn-export-diagnostics', 'btn-export-settings', 'btn-import-settings', 'btn-open-logs']);
    for (const [, , html] of optedIn) {
        assert.match(html, /data-vm-progress data-i18n="bridge_pending" hidden/);
        assert.match(html, /data-i18n="set_[^"]+"/); // Keep the original action label.
    }
});

test('one advisory follows the local snapshot, relocalizes in place and announces recovery without replay or focus changes', async t => {
    const env = installBrowser();
    t.after(env.restore);
    installBridge();
    const i18n = createI18n({ surface: 'dashboard' });
    await i18n.ready;
    const host = env.window.Host;
    const status = env.document.registerId(new FakeNode({ id: 'vm-bridge-status', classes: ['sr-only'] }));
    env.document.activeElement = new FakeNode();
    const focus = env.document.activeElement;
    initBridgeStatus();
    assert.equal(status.textContent, '');
    for (let n = 1; n <= 3; n++) {
        const response = host.call('readFixture', {}, { timeoutMs: 10 }).catch(error => error.code);
        env.fireFirstDelay(10);
        assert.equal(await response, 'timeout');
        assert.equal(status.classList.contains('sr-only'), false);
        assert.equal(status.textContent, i18n.t(n === 3 ? 'bridge_degraded' : 'bridge_unresponsive'));
    }
    const translated = new Set();
    for (const language of ['it', 'en', 'es', 'zh']) {
        await i18n.onHostLanguageChanged({ language });
        translated.add(status.textContent);
        assert.equal(status.textContent, i18n.t('bridge_degraded'));
        assert.notEqual(i18n.t('bridge_pending'), 'bridge_pending');
    }
    assert.equal(translated.size, 4);
    env.document.dispatchEvent({ type: 'bridge:healthChanged', detail: 'healthy' });
    assert.equal(status.textContent, i18n.t('bridge_degraded'));
    env.fireFirstDelay(1000);
    env.respond({ id: env.sent.at(-1).id, ok: true, result: { alive: true } });
    assert.equal(status.classList.contains('sr-only'), true);
    assert.equal(status.textContent, i18n.t('bridge_recovered'));
    assert.equal(env.document.activeElement, focus);
    assert.deepEqual(env.sent.map(m => m.method), ['readFixture', 'readFixture', 'readFixture', 'bridge.ping', 'bridge.requestFreshState']);
});

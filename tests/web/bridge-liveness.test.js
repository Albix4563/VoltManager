const test = require('node:test');
const assert = require('node:assert/strict');
const { pathToFileURL } = require('node:url');
const path = require('node:path');

let installBridge;
let installBrowser;

test.before(async () => {
    const bridgeMod = await import(pathToFileURL(path.join(__dirname, '../../src/VoltManager/wwwroot/js/core/bridge.js')).href);
    const envMod = await import(pathToFileURL(path.join(__dirname, '../helpers/browser-env.mjs')).href);
    installBridge = bridgeMod.installBridge;
    installBrowser = envMod.installBrowser;
});

function createBridge(t, session = 'session-a') {
    const env = installBrowser({ sessionId: session });
    t.after(env.restore);
    installBridge();
    return env;
}

async function timeoutCall(bridge, method = 'backgroundWork') {
    const promise = bridge.window.Host.call(method, {}, { timeoutMs: 10, background: true });
    bridge.fireFirstDelay(10);
    await assert.rejects(promise, err => err?.code === 'timeout' && !err.message.includes(method));
}

test('request ids are unique across page sessions', (t) => {
    const first = createBridge(t, 'page-one');
    first.window.Host.call('getSettings');

    const second = createBridge(t, 'page-two');
    second.window.Host.call('getSettings');

    assert.equal(first.sent[0].id, 'rpc-page-one-1');
    assert.equal(second.sent[0].id, 'rpc-page-two-1');
    assert.notEqual(first.sent[0].id, second.sent[0].id);
});

test('stale response from a previous page session is ignored', async (t) => { const bridge = createBridge(t, 'current-page');
    const pending = bridge.window.Host.call('getSettings');
    const id = bridge.sent[0].id;

    bridge.respond({ id: 'rpc-previous-page-1', ok: true, result: 'stale' });
    bridge.respond({ id, ok: true, result: 'fresh' });

    assert.equal(await pending, 'fresh');
});

test('three consecutive rpc timeouts enter degraded and background work fails fast', async (t) => { const bridge = createBridge(t);

    await timeoutCall(bridge);
    await timeoutCall(bridge);
    await timeoutCall(bridge);
    const sentBefore = bridge.sent.length;

    await assert.rejects(
        bridge.window.Host.call('getTopProcesses', { count: 8 }),
        error => error && error.code === 'bridge_degraded');
    assert.equal(bridge.sent.length, sentBefore);

    const userAction = bridge.window.Host.call('setKeepAwake', { enabled: true }, { timeoutMs: 10 });
    assert.equal(bridge.sent.at(-1).method, 'setKeepAwake');
    bridge.respond({ id: bridge.sent.at(-1).id, ok: true, result: { enabled: true } });
    assert.deepEqual(await userAction, { enabled: true });
});

test('successful response resets consecutive timeout count', async (t) => { const bridge = createBridge(t);
    await timeoutCall(bridge);
    await timeoutCall(bridge);

    const healthy = bridge.window.Host.call('getSettings', {}, { timeoutMs: 10 });
    bridge.respond({ id: bridge.sent.at(-1).id, ok: true, result: {} });
    await healthy;

    await timeoutCall(bridge);
    await timeoutCall(bridge);
    const before = bridge.sent.length;
    const background = bridge.window.Host.call('getTopProcesses', { count: 8 }, { timeoutMs: 10 });
    assert.equal(bridge.sent.length, before + 1);
    bridge.respond({ id: bridge.sent.at(-1).id, ok: true, result: [] });
    assert.deepEqual(await background, []);
});

test('degraded probes use 1s 2s 5s backoff sequence', async (t) => { const bridge = createBridge(t);
    await timeoutCall(bridge);
    await timeoutCall(bridge);
    await timeoutCall(bridge);

    bridge.fireFirstDelay(1000);
    assert.equal(bridge.sent.at(-1).method, 'bridge.ping');
    bridge.fireFirstDelay(2000);
    await Promise.resolve();
    assert.ok([...bridge.timers.values()].some(timer => timer.delay === 2000));

    bridge.fireFirstDelay(2000);
    assert.equal(bridge.sent.at(-1).method, 'bridge.ping');
    bridge.fireFirstDelay(2000);
    await Promise.resolve();
    assert.ok([...bridge.timers.values()].some(timer => timer.delay === 5000));

    bridge.fireFirstDelay(5000);
    assert.equal(bridge.sent.at(-1).method, 'bridge.ping');
});

test('probe recovery emits reconnected once and requests fresh host state', async (t) => { const bridge = createBridge(t);
    let reconnects = 0;
    bridge.window.Host.on('bridge:reconnected', () => reconnects++);
    await timeoutCall(bridge);
    await timeoutCall(bridge);
    await timeoutCall(bridge);

    bridge.fireFirstDelay(1000);
    const ping = bridge.sent.at(-1);
    assert.equal(ping.method, 'bridge.ping');
    bridge.respond({ id: ping.id, ok: true, result: { alive: true } });
    await Promise.resolve();

    assert.equal(reconnects, 1);
    assert.equal(bridge.sent.at(-1).method, 'bridge.requestFreshState');
    const fresh = bridge.sent.at(-1);
    bridge.respond({ id: fresh.id, ok: true, result: { published: true } });

    const normal = bridge.window.Host.call('getSettings');
    bridge.respond({ id: bridge.sent.at(-1).id, ok: true, result: {} });
    await normal;
    assert.equal(reconnects, 1);
    assert.equal(
        bridge.documentEvents.filter(event => event.type === 'bridge:reconnected').length,
        1);
});

test('late response after timeout is ignored', async (t) => { const bridge = createBridge(t);
    const old = bridge.window.Host.call('oldMethod', {}, { timeoutMs: 10 });
    const oldId = bridge.sent.at(-1).id;
    bridge.fireFirstDelay(10);
    await assert.rejects(old, err => err?.code === 'timeout');

    bridge.respond({ id: oldId, ok: true, result: 'too-late' });
    const current = bridge.window.Host.call('newMethod');
    bridge.respond({ id: bridge.sent.at(-1).id, ok: true, result: 'current' });
    assert.equal(await current, 'current');
});

test('javascript error forwarding is limited to 20 per minute plus one summary', (t) => { const bridge = createBridge(t);

    for (let i = 0; i < 30; i++)
        bridge.emitWindow('error', { message: `boom-${i}`, error: new Error(`boom-${i}`) });

    const logs = bridge.sent.filter(message => message.method === 'logError');
    assert.equal(logs.length, 21);
    assert.match(logs.at(-1).payload.message, /rate limit reached/);

    bridge.setNow(62_000);
    bridge.emitWindow('error', { message: 'new-window', error: new Error('new-window') });
    assert.equal(
        bridge.sent.filter(message => message.method === 'logError').length,
        22);
});

test('the browser log boundary sends only runtime type and location, not arbitrary detail', t => {
    const bridge = createBridge(t);
    const secret = 'fixture-local-path-and-token';
    bridge.emitWindow('error', { filename: secret, message: secret, error: new TypeError(secret), lineno: 23, colno: 9 });
    bridge.emitWindow('unhandledrejection', { reason: { name: secret, message: secret, stack: secret } });
    const logs = bridge.sent.filter(message => message.method === 'logError').map(message => message.payload);
    assert.deepEqual(logs, [
        { message: 'JS runtime error: TypeError at line 23:9' },
        { message: 'Unhandled JS rejection: unclassified' },
    ]);
});

test('tracked timeouts publish health transitions; a correlated reply clears the outage without replay', async t => {
    const bridge = createBridge(t);
    const host = bridge.window.Host;
    const observed = [];
    host.on('bridge:healthChanged', state => observed.push(state));
    const first = host.call('openLogFolder').catch(e => e.code);
    const original = bridge.sent.at(-1);
    bridge.fireFirstDelay(120000);
    assert.equal(await first, 'timeout');
    assert.deepEqual(observed, ['unresponsive']);
    await timeoutCall(bridge);
    await timeoutCall(bridge);
    assert.equal(host.health, 'degraded');
    bridge.respond({ id: original.id, ok: true });
    assert.equal(host.health, 'degraded');
    bridge.fireFirstDelay(1000);
    const ping = bridge.sent.at(-1);
    assert.equal(ping.method, 'bridge.ping');
    bridge.respond({ id: ping.id, ok: true });
    assert.deepEqual(observed, ['unresponsive', 'degraded', 'healthy']);
    assert.equal(bridge.sent.filter(m => m.method === original.method).length, 1);
});

test('send failure with a WebView reports disconnection; it does not discard an outstanding picker', async t => {
    const bridge = createBridge(t);
    const host = bridge.window.Host;
    const picker = host.call('exportSettings', {}, { timeoutMs: 0 });
    const pickerId = bridge.sent[0].id;
    const send = bridge.window.chrome.webview.postMessage;
    bridge.window.chrome.webview.postMessage = () => { throw Error('private fixture'); };
    await assert.rejects(host.call('openLogFolder'), e => !e.message.includes('private fixture'));
    assert.equal(host.health, 'disconnected');
    bridge.window.chrome.webview.postMessage = send;
    bridge.respond({ id: pickerId, ok: true, result: { cancelled: true } });
    assert.deepEqual(await picker, { cancelled: true });
    assert.equal(host.health, 'healthy');
    assert.deepEqual(bridge.sent.map(m => m.method), ['exportSettings', 'bridge.requestFreshState']);
});

test('one probe owns each outage: a retired probe cannot heal a later outage, even with repeated send failures', async t => {
    const bridge = createBridge(t);
    const host = bridge.window.Host;
    const transport = bridge.window.chrome.webview;
    const send = transport.postMessage;
    async function failSend() {
        transport.postMessage = () => { throw Error('fixture'); };
        try { await assert.rejects(host.call('action'), { code: 'bridge_disconnected' }); }
        finally { transport.postMessage = send; }
    }
    await failSend();
    bridge.fireFirstDelay(1000);
    const old = bridge.sent.at(-1);
    assert.equal(old.method, 'bridge.ping');
    await failSend();
    await failSend();
    assert.deepEqual([...bridge.timers.values()].map(timer => timer.delay), [2000]);

    const live = host.call('readFixture');
    bridge.respond({ id: bridge.sent.at(-1).id, ok: false });
    await assert.rejects(live, { code: 'operationFailed' }); // Live application rejection proves transport only.
    assert.equal(host.health, 'healthy');
    const fresh = bridge.sent.at(-1);
    assert.equal(fresh.method, 'bridge.requestFreshState');

    await failSend();
    bridge.respond({ id: old.id, ok: true });
    bridge.respond({ id: fresh.id, ok: true });
    bridge.respond({ event: 'bridge:healthChanged', data: 'healthy' });
    assert.equal(host.health, 'disconnected');
    assert.deepEqual([...bridge.timers.values()].map(timer => timer.delay), [1000]);

    bridge.fireFirstDelay(1000);
    const current = bridge.sent.at(-1);
    bridge.respond({ id: current.id, ok: 'invalid' });
    assert.equal(host.health, 'disconnected');
    bridge.respond({ id: current.id, ok: true });
    bridge.respond({ id: current.id, ok: true });
    assert.equal(host.health, 'healthy');
    assert.equal(bridge.sent.filter(m => m.method === 'bridge.requestFreshState').length, 2);
});

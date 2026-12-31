import assert from 'node:assert/strict';
import test from 'node:test';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { installBrowser } from './helpers/browser-env.mjs';

function loadBridge(t) {
  const env = installBrowser();
  t.after(env.restore);
  installBridge();
  return env;
}

test('bridge clears a resolved RPC timeout immediately', async (t) => {
  const bridge = loadBridge(t);
  const result = bridge.window.Host.call('getSettings');

  assert.equal(bridge.timers.size, 1);
  bridge.respond({ id: bridge.sent[0].id, ok: true, result: { language: 'it' } });

  assert.deepEqual(await result, { language: 'it' });
  assert.equal(bridge.timers.size, 0);
});

test('bridge clears a rejected RPC timeout immediately', async (t) => {
  const bridge = loadBridge(t);
  const result = bridge.window.Host.call('getSettings');

  bridge.respond({ id: bridge.sent[0].id, ok: false, error: 'failure' });

  await assert.rejects(result, error => error?.code === 'operationFailed' && !error.message.includes('failure'));
  assert.equal(bridge.timers.size, 0);
});

test('bridge resolves concurrent RPC replies by id even when replies arrive out of order', async (t) => {
  const bridge = loadBridge(t);
  const first = bridge.window.Host.call('firstMethod');
  const second = bridge.window.Host.call('secondMethod');

  bridge.respond({ id: bridge.sent[1].id, ok: true, result: 'second' });
  bridge.respond({ id: bridge.sent[0].id, ok: true, result: 'first' });

  assert.equal(await first, 'first');
  assert.equal(await second, 'second');
  assert.equal(bridge.timers.size, 0);
});

test('la conferma nativa senza scadenza non crea timer e riceve comunque la risposta', async (t) => {
  const bridge = loadBridge(t);
  const result = bridge.window.Host.call('confirmLauncherRemoval', {}, { timeoutMs: 0 });
  assert.equal(bridge.timers.size, 0);
  bridge.respond({ id: bridge.sent[0].id, ok: true, result: { confirmed: false } });
  assert.deepEqual(await result, { confirmed: false });
  assert.equal(bridge.timers.size, 0);
});

test('bridge event subscriptions stop receiving events after unsubscribe', (t) => {
  const bridge = loadBridge(t);
  const received = [];
  const unsubscribe = bridge.window.Host.on('themeChanged', data => received.push(data.themeColor));

  bridge.respond({ event: 'themeChanged', data: { themeColor: 'black' } });
  unsubscribe();
  bridge.respond({ event: 'themeChanged', data: { themeColor: 'white' } });

  assert.deepEqual(received, ['black']);
});

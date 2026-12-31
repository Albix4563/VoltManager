import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { installLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';

let caseId = 0;

async function createHarness(t, {
  startWithWindows = false,
  startMaximized = false,
  closeToTray = true,
  callHandler = async () => ({ success: true }),
  realBridge = false,
} = {}) {
  const env = installBrowser({ timers: realBridge });
  t.after(env.restore);
  const { window, document, localStorage, CustomEvent } = env;

  const ids = [
    ['pref-autostart'],
    ['autostart-status'],
    ['autostart-retry'],
    ['toggle-autostart', false],
    ['pref-start-maximized'],
    ['toggle-start-maximized', false],
    ['pref-tray'],
    ['toggle-tray', true],
    ['btn-export-settings'],
    ['btn-import-settings'],
    ['btn-export-diagnostics'],
    ['btn-open-logs'],
    ['update-status'],
    ['vm-backup-status'],
    ['vm-diagnostics-status'],
  ];
  const elements = new Map();
  for (const [id, initialOn] of ids) {
    const node = new FakeNode({
      id,
      dataset: initialOn === undefined ? {} : { on: initialOn ? 'true' : 'false' },
    });
    const origTrigger = node.dispatchEvent.bind(node);
    node.trigger = async (type, event = {}) => {
      origTrigger({ type, target: node, ...event });
      await new Promise(resolve => setImmediate(resolve));
      await new Promise(resolve => setImmediate(resolve));
    };
    document.registerId(node);
    elements.set(id, node);
  }

  let reloads = 0;
  window.location.reload = () => { reloads++; };

  installBridge();
  const i18n = createI18n({
    surface: 'dashboard',
    load: loadSurfaceCatalogs,
    view: window,
    doc: document,
    storage: localStorage,
    Event: CustomEvent,
  });
  await i18n.ready;

  const calls = [];
  if (!realBridge) window.Host.call = async (method, payload) => {
    const normalizedPayload = payload === undefined ? undefined : JSON.parse(JSON.stringify(payload));
    calls.push({ method, payload: normalizedPayload });
    return callHandler(method, normalizedPayload);
  };

  const settings = { startWithWindows, startMaximized, closeToTray };
  window.__voltSettings = {
    get: () => settings,
    startWithWindows,
  };

  let registered = null;
  const lifecycle = installLifecycle();
  lifecycle.reset();
  const originalRegister = lifecycle.register.bind(lifecycle);
  lifecycle.register = (id, descriptor) => {
    registered = { id, ...descriptor };
    return originalRegister(id, descriptor);
  };
  t.after(() => { lifecycle.register = originalRegister; lifecycle.reset(); });

  const { initPreferencesTools } = await import(
    `../src/VoltManager/wwwroot/js/sections/settings/preferences-tools.js?case=${++caseId}`
  );
  initPreferencesTools();
  assert.ok(registered, 'settings-preferences-tools must register with the shared lifecycle');
  assert.equal(registered.id, 'settings-preferences-tools');
  assert.equal(registered.matches({ view: 'settings' }), true);
  assert.equal(registered.matches({ view: 'overview' }), false);

  registered.init();
  registered.activate();

  return {
    env,
    window,
    document,
    settings,
    elements,
    i18n,
    calls,
    registered,
    getReloads: () => reloads,
    isErrorStatus: () => elements.get('update-status').classList.contains('err'),
  };
}

test('pref-autostart updates both __voltSettings and settings and persists across re-sync', async (t) => {
  const h = await createHarness(t, {
    startWithWindows: false,
    callHandler: async (_method, payload) => ({ success: true, enabled: payload.enabled }),
  });

  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'false');

  await h.elements.get('pref-autostart').trigger('click');

  assert.deepEqual(h.calls[0], {
    method: 'setStartWithWindows',
    payload: { enabled: true },
  });
  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'true');
  assert.equal(h.window.__voltSettings.startWithWindows, true);
  assert.equal(h.settings.startWithWindows, true);

  h.registered.activate();
  h.document.dispatchEvent({ type: 'settingsloaded' });
  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'true');

  await h.elements.get('pref-autostart').trigger('click');

  assert.deepEqual(h.calls[1], {
    method: 'setStartWithWindows',
    payload: { enabled: false },
  });
  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'false');
  assert.equal(h.window.__voltSettings.startWithWindows, false);
  assert.equal(h.settings.startWithWindows, false);

  h.registered.activate();
  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'false');
});

test('pref-autostart rolls back and aligns state when host returns success: false', async (t) => {
  const h = await createHarness(t, {
    startWithWindows: true,
    callHandler: async () => ({ success: false, enabled: true, message: 'Access denied' }),
  });

  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'true');

  await h.elements.get('pref-autostart').trigger('click');

  assert.deepEqual(h.calls[0], {
    method: 'setStartWithWindows',
    payload: { enabled: false },
  });
  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'true');
  assert.equal(h.window.__voltSettings.startWithWindows, true);
  assert.equal(h.settings.startWithWindows, true);
  assert.notEqual(h.elements.get('autostart-status').textContent, '');

  h.registered.activate();
  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'true');
});

test('lost reply keeps the saved state without claiming the toggle state', async (t) => {
  const h = await createHarness(t, {
    startWithWindows: false,
    callHandler: async () => {
      throw new Error('bridge unavailable');
    },
  });

  await h.elements.get('pref-autostart').trigger('click');

  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'unknown');
  assert.equal(h.elements.get('autostart-retry').hidden, false);
  assert.equal(h.window.__voltSettings.startWithWindows, null);
  assert.equal(h.settings.startWithWindows, false);
  assert.notEqual(h.elements.get('autostart-status').textContent, '');
  assert.equal(h.elements.get('autostart-status').textContent, h.i18n.t('rpc_operationFailed'));
  await h.i18n.onHostLanguageChanged({ language: 'es' });
  assert.equal(h.elements.get('autostart-status').textContent, h.i18n.t('rpc_operationFailed'));
  assert.equal(h.calls.length, 1);
});

test('unverified readback preserves the saved preference; retry only reads and restores the control', async (t) => {
  const h = await createHarness(t, { startWithWindows: true, callHandler: async method =>
    method === 'getSettings' ? { startWithWindows: true } : { success: false, enabled: null, noticeCode: 'statusUnknown', message: 'FAKE-PRIVATE-STARTUP' } });
  await h.elements.get('pref-autostart').trigger('click');
  assert.equal(h.elements.get('toggle-autostart').hidden, true);
  assert.equal(h.elements.get('autostart-retry').hidden, false);
  assert.equal(h.elements.get('autostart-status').textContent, h.i18n.t('startup_status_unknown'));
  await h.i18n.onHostLanguageChanged({ language: 'zh' });
  assert.equal(h.elements.get('autostart-status').textContent, h.i18n.t('startup_status_unknown'));
  assert.match(h.elements.get('autostart-status').textContent, /Windows/);
  assert.equal(h.calls.length, 1);
  assert.equal(h.settings.startWithWindows, true);
  h.registered.activate();
  await h.elements.get('pref-autostart').trigger('click');
  assert.deepEqual(h.calls.map(c => c.method), ['setStartWithWindows', 'getSettings']);
  assert.equal(h.elements.get('toggle-autostart').dataset.on, 'true');
  assert.equal(h.elements.get('toggle-autostart').hidden, false);
  assert.equal(h.elements.get('autostart-retry').hidden, true);
});

test('pref-start-maximized syncs initial value, persists clicks, and rolls back on failure', async (t) => {
  let shouldFail = false;
  const h = await createHarness(t, {
    startMaximized: true,
    callHandler: async () => {
      if (shouldFail) throw new Error('disk full');
      return { success: true };
    },
  });

  assert.equal(h.elements.get('toggle-start-maximized').dataset.on, 'true');

  await h.elements.get('pref-start-maximized').trigger('click');

  assert.deepEqual(h.calls[0], {
    method: 'setStartMaximized',
    payload: { enabled: false },
  });
  assert.equal(h.elements.get('toggle-start-maximized').dataset.on, 'false');
  assert.equal(h.settings.startMaximized, false);

  h.registered.activate();
  h.document.dispatchEvent({ type: 'settingsloaded' });
  assert.equal(h.elements.get('toggle-start-maximized').dataset.on, 'false');

  shouldFail = true;
  await h.elements.get('pref-start-maximized').trigger('click');

  assert.deepEqual(h.calls[1], {
    method: 'setStartMaximized',
    payload: { enabled: true },
  });
  assert.equal(h.elements.get('toggle-start-maximized').dataset.on, 'false');
  assert.equal(h.settings.startMaximized, false);
  assert.equal(h.isErrorStatus(), true);
  assert.equal(h.elements.get('update-status').textContent, h.i18n.t('rpc_operationFailed'));
});

test('dispose removes preference click listeners cleanly', async (t) => {
  const h = await createHarness(t);
  h.registered.dispose();

  await h.elements.get('pref-autostart').trigger('click');
  await h.elements.get('pref-start-maximized').trigger('click');

  assert.equal(h.calls.length, 0);
});

// Replies have the native SettingsRpcHandler/MonitoringRpcHandler shape. A missing
// result is a failure, not a cancelled dialog or a report successfully written.
test('maintenance replies only update their originating live region; import reloads only on success', async (t) => {
  let reply;
  const h = await createHarness(t, {
    callHandler: async () => { if (reply instanceof Error) throw reply; return reply; },
  });
  h.elements.get('update-status').textContent = 'Current release up to date';
  for (const [button, method, result, pattern, region] of [
    ['btn-export-settings', 'exportSettings', { success: true, path: 'test.json' }, /test\.json/, 'backup'],
    ['btn-export-settings', 'exportSettings', { success: false, cancelled: true }, /annull|cancel/i, 'backup'],
    ['btn-export-settings', 'exportSettings', null, /impossibil|could not/i, 'backup'],
    ['btn-import-settings', 'importSettings', { success: false, cancelled: true }, /annull|cancel/i, 'backup'],
    ['btn-import-settings', 'importSettings', Object.assign(new Error('synthetic private detail'), { code: 'invalidBackupFile' }), /backup/, 'backup'],
    ['btn-export-diagnostics', 'exportDiagnostics', { success: true, path: 'test.txt' }, /test\.txt/, 'diagnostics'],
    ['btn-export-diagnostics', 'exportDiagnostics', undefined, /impossibil|could not/i, 'diagnostics'],
    ['btn-open-logs', 'openLogFolder', { success: false, error: 'Synthetic folder error' }, /log/i, 'diagnostics'],
  ]) {
    reply = result;
    await h.elements.get(button).trigger('click');
    assert.equal(h.calls.at(-1).method, method);
    assert.match(h.elements.get(`vm-${region}-status`).textContent, pattern, method);
    assert.equal(h.elements.get('update-status').textContent, 'Current release up to date');
    assert.equal(h.getReloads(), 0);
  }
  assert.doesNotMatch(h.elements.get('vm-backup-status').textContent, /synthetic private detail/);
  assert.doesNotMatch(h.elements.get('vm-diagnostics-status').textContent, /Synthetic folder error/);
  reply = { success: true };
  await h.elements.get('btn-import-settings').trigger('click');
  assert.equal(h.getReloads(), 1);
});


test('real bridge accepts import success, cancellation and error after the normal RPC deadline', async (t) => {
  const h = await createHarness(t, { realBridge: true });
  const flush = () => new Promise(resolve => setImmediate(resolve));
  let expectedReloads = 0;
  for (const [response, addsReload, status] of [
    [{ ok: true, result: { success: false, cancelled: true } }, false, /annull|cancel/i],
    [{ ok: false, code: 'invalidBackupFile', error: 'Synthetic invalid backup' }, false, /backup/],
    [{ ok: true, result: { success: true } }, true],
  ]) {
    const ordinary = assert.rejects(h.window.Host.call('getSettings'), error => error?.code === 'timeout' && !error.message.includes('getSettings'));
    await h.elements.get('btn-import-settings').trigger('click');
    const rpc = h.env.sent.at(-1);
    assert.equal(rpc.method, 'importSettings');

    // Simulate the chooser still open after ordinary bridge calls have expired.
    for (const [id, timer] of [...h.env.timers]) {
      if (timer.delay === 120000) h.env.fireTimer(id);
    }
    await ordinary;
    assert.equal(h.getReloads(), expectedReloads);
    h.env.respond({ ...response, id: rpc.id });
    await flush();
    if (addsReload) expectedReloads++;
    assert.equal(h.getReloads(), expectedReloads);
    if (status) assert.match(h.elements.get('vm-backup-status').textContent, status);
  }
  assert.equal(h.getReloads(), 1);
});

test('native export pickers have no deadline while opening the log folder still does', async (t) => {
  const h = await createHarness(t, { realBridge: true });
  for (const [button, method, expectsDeadline] of [
    ['btn-export-settings', 'exportSettings', false],
    ['btn-export-diagnostics', 'exportDiagnostics', false],
    ['btn-open-logs', 'openLogFolder', true],
  ]) {
    await h.elements.get(button).trigger('click');
    const rpc = h.env.sent.at(-1);
    assert.equal(rpc.method, method);
    assert.equal([...h.env.timers.values()].some(timer => timer.delay === 120000), expectsDeadline);
    h.env.respond({ id: rpc.id, ok: true, result: { success: false, cancelled: true } });
    await new Promise(resolve => setImmediate(resolve));
  }
});

test('other native file pickers opt out at their actual call sites', () => {
  for (const [file, method] of [
    ['monitoring/battery.js', 'exportBatteryHistory'],
    ['automations/app-profiles.js', 'pickAppPowerProfileExecutable'],
    ['automations/detection.js', 'pickAppPowerProfileExecutable'],
  ]) {
    const source = readFileSync(new URL('../src/VoltManager/wwwroot/js/sections/' + file, import.meta.url), 'utf8');
    assert.match(source, new RegExp(`Host\\.call\\('${method}', undefined, \\{ timeoutMs: 0 \\}\\)`));
  }
});

test('a pending maintenance action marks only its own button and does not send repeated activation', async t => {
  const h = await createHarness(t, { realBridge: true });
  const button = h.elements.get('btn-open-logs');
  const other = h.elements.get('btn-import-settings');
  await button.trigger('click');
  const request = h.env.sent.at(-1);
  assert.equal(request.method, 'openLogFolder');
  assert.equal(button.getAttribute('aria-busy'), 'true');
  assert.notEqual(other.getAttribute('aria-busy'), 'true');
  await button.trigger('click');
  assert.equal(h.env.sent.length, 1);
  h.env.respond({ id: request.id, ok: true, result: { success: true } });
  await new Promise(resolve => setImmediate(resolve));
  assert.notEqual(button.getAttribute('aria-busy'), 'true');
});

test('local timeout feedback stays unconfirmed after reconnection; open pickers and unrelated disabled states survive', async t => {
  const h = await createHarness(t, { realBridge: true });
  const button = h.elements.get('btn-open-logs');
  const picker = h.elements.get('btn-import-settings');
  const other = h.elements.get('btn-export-settings');
  other.disabled = true;
  await picker.trigger('click');
  const importId = h.env.sent.at(-1).id;
  await button.trigger('click');
  const logId = h.env.sent.at(-1).id;
  h.env.fireFirstDelay(120000);
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(h.window.Host.health, 'unresponsive');
  assert.equal(button.getAttribute('aria-busy'), null);
  assert.equal(picker.getAttribute('aria-busy'), 'true');
  h.env.respond({ id: logId, ok: true, result: { success: true } });
  h.env.respond({ id: importId, ok: true, result: { cancelled: true } });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(h.window.Host.health, 'healthy');
  assert.equal(picker.getAttribute('aria-busy'), null);
  assert.equal(other.disabled, true);
  await other.trigger('click');
  assert.deepEqual(h.env.sent.map(m => m.method), ['importSettings', 'openLogFolder']);
  for (const language of ['it', 'en', 'es', 'zh']) {
    await h.i18n.onHostLanguageChanged({ language });
    assert.equal(h.elements.get('vm-diagnostics-status').textContent, h.i18n.t('rpc_timeout'));
  }
  assert.equal(h.getReloads(), 0);
});

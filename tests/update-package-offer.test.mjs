import test from 'node:test';
import assert from 'node:assert/strict';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';

let run = 0;
async function scenario(t, reply) {
  const env = installBrowser();
  t.after(env.restore);
  installBridge();
  const i18n = createI18n({ surface: 'dashboard', load: loadSurfaceCatalogs, view: env.window,
    doc: env.document, storage: env.localStorage, Event: env.CustomEvent });
  await i18n.ready;
  const ids = ['update-modal-overlay', 'upd-modal-btn-install', 'upd-modal-btn-close', 'update-modal-title',
    'upd-modal-progress-wrap', 'upd-modal-prog-label', 'upd-modal-state-msg'];
  const nodes = new Map(ids.map(id => [id, env.document.registerId(new FakeNode({ id, classes: ['hidden'] }))]));
  const calls = [];
  const windows = [];
  env.window.Host.call = async (method, args) => {
    calls.push([method, args]);
    if (reply instanceof Error) throw reply;
    return reply;
  };
  env.window.open = url => windows.push(url);
  const { initUpdatesModal, openUpdateModal } = await import('../src/VoltManager/wwwroot/js/sections/settings/updates-modal.js?test=' + ++run);
  initUpdatesModal();
  env.document.dispatchEvent({ type: 'DOMContentLoaded' });
  function offer(downloadUrl, downloadKind) { openUpdateModal({ downloadUrl, downloadKind, currentVersion: '1.0', latestVersion: '2.0' }); }
  async function click() { nodes.get('upd-modal-btn-install').dispatchEvent({ type: 'click' }); await new Promise(resolve => setImmediate(resolve)); }
  return { offer, click, calls, windows, nodes, openUpdateModal, i18n };
}

const base = 'https://github.com/Albix4563/VoltManager/releases/download/v2.0.0/';

test('portable offers only the selected ZIP and never calls the installer RPC', async t => {
  const h = await scenario(t);
  const url = base + 'VoltManager-portable-2.0.0-win-x64.zip';
  h.offer(url, 'portableZip');
  assert.match(h.nodes.get('upd-modal-btn-install').innerHTML, /ZIP/);
  assert.equal(h.nodes.get('upd-modal-btn-install').hidden, false);
  assert.equal(h.nodes.get('upd-modal-btn-install').classList.contains('hidden'), false);
  await h.click();
  assert.deepEqual(h.windows, [url]);
  assert.deepEqual(h.calls, []);
  h.offer('https://unrelated.invalid/VoltManager-portable-2.0.0-win-x64.zip', 'portableZip');
  await h.click();
  assert.deepEqual(h.windows, [url]);
  assert.deepEqual(h.calls, []);
  h.offer(url, 'portableZip');
  await h.i18n.setLang('es');
  assert.match(h.nodes.get('upd-modal-btn-install').innerHTML, /Descargar ZIP portable/);
  h.offer(null, 'none');
  assert.equal(h.nodes.get('upd-modal-btn-install').hidden, true);
  assert.equal(h.nodes.get('upd-modal-btn-install').classList.contains('flex'), false);
  await h.click();
  assert.deepEqual(h.windows, [url]);
});

test('legacy result is an explicit manual offer, not successful installation or automatic navigation', async t => {
  const url = base + 'VoltManagerSetup-2.0.0.exe';
  const h = await scenario(t, { success: false, manual: true, url, downloadKind: 'manualInstaller', message: 'Manual install required' });
  h.offer(url, 'inApp');
  await h.click();
  assert.deepEqual(h.calls, [['downloadUpdate', { url }]]);
  assert.deepEqual(h.windows, []);
  assert.equal(h.nodes.get('upd-modal-state-msg').textContent, h.i18n.t('upd_modal_setup_notice'));
  await h.i18n.onHostLanguageChanged({ language: 'es' });
  assert.equal(h.nodes.get('upd-modal-state-msg').textContent, h.i18n.t('upd_modal_setup_notice'));
  assert.match(h.nodes.get('upd-modal-state-msg').textContent, /manual/);
  assert.equal(h.nodes.get('upd-modal-btn-install').disabled, false);
  await h.click();
  assert.deepEqual(h.calls, [['downloadUpdate', { url }]]);
  assert.deepEqual(h.windows, [url]);
});

test('installer rejection displays localized copy, not raw diagnostic details, and restores retry', async t => {
  const hint = 'FAKE-PRIVATE-CONTEXT';
  const h = await scenario(t, new Error(hint));
  await h.i18n.onHostLanguageChanged({ language: 'es' });
  h.offer(base + 'VoltManagerSetup-2.0.0.exe', 'inApp');
  await h.click();
  const status = h.nodes.get('upd-modal-state-msg').textContent;
  assert.match(status, /descarga|actualizaci[oó]n|instal/i);
  assert.doesNotMatch(status, new RegExp(hint));
  assert.equal(h.nodes.get('upd-modal-btn-install').disabled, false);
  await h.i18n.onHostLanguageChanged({ language: 'zh' });
  assert.match(h.nodes.get('upd-modal-state-msg').textContent, /更新/);
  assert.notEqual(h.nodes.get('upd-modal-state-msg').textContent, status);
  await h.click();
  assert.equal(h.calls.length, 2);
  assert.deepEqual(h.windows, []);
});

test('only the known update deferral reason names the running apps', async t => {
  const unknown = await scenario(t, { success: false, deferred: true, reason: 'future', message: 'FAKE-PRIVATE' });
  await unknown.i18n.onHostLanguageChanged({ language: 'es' });
  unknown.offer(base + 'VoltManagerSetup-2.0.0.exe', 'inApp');
  await unknown.click();
  const status = unknown.nodes.get('upd-modal-state-msg');
  assert.equal(status.textContent, unknown.i18n.t('upd_status_postponed'));
  assert.doesNotMatch(status.textContent, /En ejecución|FAKE-PRIVATE/);
  assert.equal(unknown.nodes.get('upd-modal-btn-install').disabled, false);
  assert.deepEqual(unknown.windows, []);

  for (const [apps, expected] of [[['Strata', 'A$&B'], /^En ejecución: Strata, A\$&B\./], [[], /^Hay una aplicación exigente/]]) {
    const known = await scenario(t, { success: false, deferred: true, reason: 'heavyAppActive', apps, message: 'FAKE-PRIVATE' });
    await known.i18n.onHostLanguageChanged({ language: 'es' });
    known.offer(base + 'VoltManagerSetup-2.0.0.exe', 'inApp');
    await known.click();
    assert.match(known.nodes.get('upd-modal-state-msg').textContent, expected);
    assert.equal(known.calls.length, 1);
    assert.deepEqual(known.windows, []);
  }
});

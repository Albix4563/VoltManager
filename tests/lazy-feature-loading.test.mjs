import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { createRouter } from '../src/VoltManager/wwwroot/js/core/router.js';
import { createPowerScriptLoader, ensurePowerScripts, isPowerScriptsLoaded, reloadPowerPlans } from '../src/VoltManager/wwwroot/js/shared/power-editor-loader.js';
import { initShell } from '../src/VoltManager/wwwroot/js/sections/overview/shell.js';

function text(path) {
  return readFileSync(new URL('../' + path, import.meta.url), 'utf8');
}

test('shared settings bootstrap loads at startup before its consumers, while advanced stays deferred', () => {
  const html = text('src/VoltManager/wwwroot/index.html');
  const htmlScripts = [...html.matchAll(/<script\b[^>]*\bsrc="js\/([^"?]+)(?:\?[^"]*)?"[^>]*><\/script>/g)].map(match => match[1]);
  const mainJs = text('src/VoltManager/wwwroot/js/main.js');
  const startupBlock = mainJs.match(/const startup = \[([\s\S]*?)\];/)?.[1] || '';
  const entries = [...startupBlock.matchAll(/\binit\w+\b/g)].map(match => match[0]);
  assert.equal(htmlScripts.includes('sections/power-plans/advanced-params.js'), false);
  assert.equal(entries.filter(name => name === 'initRules').length, 1);
  for (const consumer of ['initMetrics', 'initWelcome']) {
    assert.ok(entries.indexOf(consumer) >= 0 && entries.indexOf(consumer) < entries.indexOf('initRules'));
  }
  assert.doesNotMatch(mainJs, /power-plans\/(?:plan-catalog|timeouts|advanced-params)\.js/);
});

test('after default ensurePowerScripts succeeds, a second call and router navigation do not reload', async (t) => {
  const env = installBrowser();
  t.after(env.restore);
  installBridge();

  assert.equal(isPowerScriptsLoaded(), false);
  // Before lazy plan-catalog loads, reloadPowerPlans is a safe no-op.
  assert.equal(reloadPowerPlans(), undefined);

  await ensurePowerScripts();
  assert.equal(isPowerScriptsLoaded(), true);

  // Calling default ensurePowerScripts again resolves immediately without reloading.
  await ensurePowerScripts();
  assert.equal(isPowerScriptsLoaded(), true);

  // Router navigation to power-plans/automations does not invoke the loader again once loaded.
  const views = new Map();
  for (const name of ['overview', 'power-plans', 'automations']) {
    const viewEl = new FakeNode({ dataset: { vmView: name } });
    viewEl.classList.add('vm-reorg-view');
    views.set(name, viewEl);
  }
  const origQuerySelector = env.document.querySelector.bind(env.document);
  env.document.querySelector = (selector) => {
    const match = selector.match(/^\.vm-reorg-view\[data-vm-view="([^"]+)"\]$/);
    if (match) return views.get(match[1]) || null;
    return origQuerySelector(selector);
  };
  let loaderCalls = 0;
  const { api } = createRouter({
    win: env.window,
    doc: env.document,
    Host: null,
    lifecycle: { transition() {} },
    ensurePower: () => { loaderCalls += 1; return Promise.resolve(); },
    timers: { setTimeout: () => 1, requestAnimationFrame: () => 1 },
    getComputedStyleFn: () => ({ display: 'block' }),
  });

  api.activateView('power-plans', false);
  api.activateView('automations', false);
  assert.equal(loaderCalls, 0);

  // Reset module state via initShell so subsequent tests start clean.
  initShell();
  assert.equal(isPowerScriptsLoaded(), false);
});

test('concurrent lazy loads share completion and a failed module can be retried', async () => {
  const calls = [];
  const deferred = new Map();
  const makeStep = (key, initName) => [key, () => {
    calls.push(key);
    return new Promise((resolve, reject) => deferred.set(key + '#' + calls.length, { resolve, reject }));
  }, initName];

  const ensure = createPowerScriptLoader([makeStep('plan-catalog')]);
  const first = ensure();
  const concurrent = ensure();
  let completed = false;
  concurrent.then(() => { completed = true; });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(calls.length, 1);
  assert.equal(completed, false);
  deferred.get('plan-catalog#1').resolve({});
  await Promise.all([first, concurrent]);
  await ensure();
  assert.equal(calls.length, 1);

  const retryCalls = [];
  const retryDeferred = [];
  const ensureRetry = createPowerScriptLoader([['retry', () => {
    retryCalls.push('retry');
    return new Promise((resolve, reject) => retryDeferred.push({ resolve, reject }));
  }, 'initRetry']]);
  const failed = ensureRetry();
  await Promise.resolve();
  const rejection = assert.rejects(failed, /load failed: retry/);
  retryDeferred[0].reject(new Error('load failed: retry'));
  await rejection;
  const retry = ensureRetry();
  await Promise.resolve();
  assert.equal(retryCalls.length, 2);
  retryDeferred[1].resolve({});
  await retry;
});

test('a throwing editor initializer is not wired twice when a later ensure retries', async () => {
  const calls = [];
  const ensure = createPowerScriptLoader([
    ['editor', async () => ({ init() { calls.push('editor'); throw new Error('partial init'); } }), 'init'],
    ['next', async () => ({ init() { calls.push('next'); } }), 'init'],
  ]);
  await assert.rejects(ensure(), /partial init/);
  await ensure();
  assert.deepEqual(calls, ['editor', 'next']);
});

test('initShell emits navmounted without mounting or translating the schedule panel prematurely', async (t) => {
  const env = installBrowser();
  t.after(env.restore);
  installBridge();
  const i18n = createI18n({
    surface: 'dashboard',
    load: async () => ({ core: {}, system: { title: 'Translated System Title' } }),
  });
  await i18n.ready;

  const titleEl = new FakeNode({ tagName: 'H2' });
  titleEl.textContent = 'untouched';
  const origQSA = env.document.querySelectorAll.bind(env.document);
  env.document.querySelectorAll = (selector) => (selector === '.system-title' ? [titleEl] : origQSA(selector));

  initShell();
  assert.equal(env.documentEvents.some(e => e.type === 'navmounted'), true);
  assert.equal(titleEl.textContent, 'untouched', 'initShell must not call scheduled.mount() before initScheduled runs');

  env.document.dispatchEvent(new env.CustomEvent('viewchange', { detail: { view: 'system' } }));
  assert.equal(titleEl.textContent, 'Translated System Title');
});

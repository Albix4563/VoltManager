import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createPowerScriptLoader } from '../src/VoltManager/wwwroot/js/sections/overview/shell.js';

function text(path) {
  return readFileSync(new URL('../' + path, import.meta.url), 'utf8');
}

test('shared settings bootstrap loads at startup before its consumers, while advanced stays deferred', () => {
  const html = text('src/VoltManager/wwwroot/index.html');
  const htmlScripts = [...html.matchAll(/<script\b[^>]*\bsrc="js\/([^"?]+)(?:\?[^"]*)?"[^>]*><\/script>/g)].map(match => match[1]);
  const mainJs = text('src/VoltManager/wwwroot/js/main.js');
  const startupBlock = mainJs.match(/const startup = \[([\s\S]*?)\];/)?.[1] || '';
  const entries = [...startupBlock.matchAll(/^\s*(?:'js\/([^']+\.js)'|(\w+)),/gm)].map(m => m[1] || m[2]);
  assert.equal(htmlScripts.includes('sections/power-plans/advanced-params.js'), false);
  assert.equal(entries.filter(name => name === 'sections/automations/rules.js').length, 1);
  for (const consumer of ['initSettingsCore', 'initMetrics', 'initWelcome']) {
    assert.ok(entries.indexOf(consumer) >= 0 && entries.indexOf(consumer) < entries.indexOf('sections/automations/rules.js'));
  }
  assert.equal(entries.includes('sections/power-plans/advanced-params.js'), false);
});

test('existing loaders see late section registrations and cache imports independently', async () => {
  const { createSectionLoader, registerSectionModules } = await import('../src/VoltManager/wwwroot/js/core/router-lazy.js');
  const calls = [];
  const importer = async href => { calls.push(href); return { href }; };
  const first = createSectionLoader({ importer });
  const second = createSectionLoader({ importer });
  registerSectionModules('late-view', 'js/sections/example.js');
  assert.equal(await first.ensureSection('late-view'), true);
  assert.equal(await first.ensureSection('late-view'), false);
  assert.equal(await second.ensureSection('late-view'), true);
  assert.deepEqual(calls, ['../sections/example.js', '../sections/example.js']);
});

test('concurrent lazy loads share completion and a failed module can be retried', async () => {
  const calls = [];
  const deferred = new Map();
  const makeStep = (key, initName) => [key, () => {
    calls.push(key);
    return new Promise((resolve, reject) => deferred.set(key + '#' + calls.length, { resolve, reject }));
  }, initName];

  const ensure = createPowerScriptLoader([makeStep('plan-catalog', 'initPlanCatalog')]);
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

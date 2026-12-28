import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

function text(path) {
  return readFileSync(new URL('../' + path, import.meta.url), 'utf8');
}

test('shared settings bootstrap loads at startup before its consumers, while advanced stays deferred', () => {
  const html = text('src/VoltManager/wwwroot/index.html');
  const htmlScripts = [...html.matchAll(/<script\b[^>]*\bsrc="js\/([^"?]+)(?:\?[^"]*)?"[^>]*><\/script>/g)].map(match => match[1]);
  const mainJs = text('src/VoltManager/wwwroot/js/main.js');
  const bootModules = [...mainJs.matchAll(/'js\/([^']+\.js)'/g)].map(match => match[1]);
  const startupBlock = mainJs.slice(mainJs.indexOf('const startup = ['));
  assert.equal(htmlScripts.includes('sections/power-plans/advanced-params.js'), false);
  assert.equal(bootModules.filter(name => name === 'sections/automations/rules.js').length, 1);
  assert.ok(startupBlock.indexOf('initSettingsCore') >= 0 && startupBlock.indexOf('initSettingsCore') < startupBlock.indexOf("'js/sections/automations/rules.js'"));
  for (const consumer of ['sections/monitoring/metrics.js', 'core/overlays/welcome.js']) {
    assert.ok(bootModules.indexOf(consumer) >= 0 && bootModules.indexOf(consumer) < bootModules.indexOf('sections/automations/rules.js'));
  }
  assert.equal(bootModules.includes('sections/power-plans/advanced-params.js'), false);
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
  const lazySource = text('src/VoltManager/wwwroot/js/core/router-lazy.js').replace(/^export\s+/gm, '');
  const shellSource = text('src/VoltManager/wwwroot/js/sections/overview/shell.js');
  const calls = [];
  const deferred = new Map();
  const context = vm.createContext({
    window: { VM_ASSET_URL: path => `${path}?v=test` },
    document: { baseURI: 'https://voltmanager.local/' },
    URL, Promise, Error, Map, Set, setImmediate,
  });
  vm.runInContext(lazySource, context);
  context.window.VoltSectionLoader = context.createSectionLoader({
    win: context.window,
    doc: context.document,
    importer(href) {
      calls.push(href);
      return new Promise((resolve, reject) => deferred.set(href, { resolve, reject }));
    },
  });
  vm.runInContext(
    "const deferredPowerScripts = ['js/sections/power-plans/plan-catalog.js'];\nlet pendingPowerScripts = null;\n" +
    shellSource.slice(shellSource.indexOf('    function loadScriptOnce('), shellSource.indexOf('    function needsPowerScripts(')),
    context,
  );
  const first = context.ensurePowerScripts();
  const concurrent = context.ensurePowerScripts();
  let completed = false;
  concurrent.then(() => { completed = true; });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(calls.length, 1);
  assert.equal(completed, false);
  deferred.get(calls[0]).resolve({});
  await Promise.all([first, concurrent]);
  await context.ensurePowerScripts();
  assert.equal(calls.length, 1);

  const failed = context.loadScriptOnce('js/retry.js');
  await Promise.resolve();
  const rejection = assert.rejects(failed, /load failed: retry\.js/);
  deferred.get(calls[1]).reject(new Error('load failed: retry.js'));
  await rejection;
  const retry = context.loadScriptOnce('js/retry.js');
  await Promise.resolve();
  assert.equal(calls.length, 3);
  deferred.get(calls[2]).resolve({});
  await retry;
});

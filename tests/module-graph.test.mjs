import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import {
  root,
  wwwroot,
  jsRoot,
  toRel,
  stripComments,
  extractSpecifiers,
  pageModuleEntries,
  walkGraph,
  listFiles,
} from './helpers/module-graph.mjs';

test('import graphs from index.html and widgets.html use valid relative specifiers without queries', () => {
  const indexEntries = pageModuleEntries('index.html');
  const widgetEntries = pageModuleEntries('widgets.html');
  assert.ok(indexEntries.length > 0);
  assert.ok(widgetEntries.length > 0);

  const indexGraph = walkGraph(indexEntries, { includeDynamic: true });
  const widgetGraph = walkGraph(widgetEntries, { includeDynamic: true });

  assert.ok(indexGraph.visited.has('main.js'));
  assert.ok(indexGraph.visited.has('core/bridge.js'));
  assert.ok(indexGraph.visited.has('core/perf-guard.js'));
  assert.ok(widgetGraph.visited.has('widgets-runtime/main.js'));
  assert.ok(widgetGraph.visited.has('core/bridge.js'));
});

test('no page or C# file adds ?v= to a js or css asset', () => {
  const pages = ['index.html', 'widgets.html'].map(name => ({
    name,
    source: readFileSync(path.join(wwwroot, name), 'utf8'),
  }));
  for (const { name, source } of pages) {
    assert.doesNotMatch(source, /\.(?:js|css)\?v=/i, `${name}: must not add ?v= to js/css assets`);
  }

  const csFiles = listFiles(path.join(root, 'src'), file => file.endsWith('.cs'));
  for (const file of csFiles) {
    const source = readFileSync(file, 'utf8');
    assert.doesNotMatch(source, /\.(?:js|css)\?v=/i, `${path.relative(root, file)}: must not add ?v= to js/css assets`);
  }
});

test('nothing imports main.js', () => {
  const allJs = listFiles(jsRoot, file => file.endsWith('.js'));
  for (const file of allJs) {
    const rel = toRel(file);
    if (rel === 'main.js') continue;
    const { staticSpecs, dynamicSpecs } = extractSpecifiers(readFileSync(file, 'utf8'));
    for (const spec of [...staticSpecs, ...dynamicSpecs]) {
      const target = toRel(path.resolve(path.dirname(file), spec));
      assert.notEqual(target, 'main.js', `${rel}: must not import main.js`);
    }
  }
});

test('lazy power-plans modules are not reachable through static imports from main.js', () => {
  const staticGraph = walkGraph([path.join(jsRoot, 'main.js')], { includeDynamic: false });
  for (const lazy of [
    'sections/power-plans/plan-catalog.js',
    'sections/power-plans/timeouts.js',
    'sections/power-plans/advanced-params.js',
  ]) {
    assert.equal(staticGraph.visited.has(lazy), false, `${lazy} must stay lazy`);
  }
});

test('only host-globals.js and theme.js assign globals', () => {
  const allowedAlways = new Set(['core/host-globals.js', 'theme.js']);
  const pattern = /\bwindow\.[A-Za-z0-9_$]+\s*=(?!=)|\b(?:globalThis|win)\.(?:Volt[A-Za-z0-9_$]*|__volt[A-Za-z0-9_$]*|__welcome|ExtraPlansCleanup|openOverrideModal|Host|I18n)\s*=(?!=)|\bObject\.assign\(\s*(?:window|globalThis|win)\b/;
  const allJs = listFiles(jsRoot, file => file.endsWith('.js'));
  const offenders = [];

  for (const file of allJs) {
    const rel = toRel(file);
    const clean = stripComments(readFileSync(file, 'utf8'));
    if (pattern.test(clean) && !allowedAlways.has(rel)) {
      offenders.push(rel);
    }
  }

  assert.deepEqual(offenders, [], 'unexpected direct global assignment');
});

test('publish rejects globals not listed in core/host-globals.js', async () => {
  const { publish, PERMANENT } = await import('../src/VoltManager/wwwroot/js/core/host-globals.js');
  assert.equal(PERMANENT.has('__voltUiReorganizationLoaded'), true);
  assert.throws(
    () => publish('VoltNotAllowed', true),
    /is not listed in core\/host-globals\.js/
  );
  assert.throws(
    () => publish('VoltViewLifecycle', {}),
    /is not listed in core\/host-globals\.js/
  );
});

test('every JS module except entry points and classic theme.js imports in Node without a DOM', async () => {
  const { pathToFileURL } = await import('node:url');
  const skip = new Set(['theme.js', 'main.js', 'widgets-runtime/main.js']);
  const allJs = listFiles(jsRoot, file => file.endsWith('.js'));
  assert.equal(globalThis.window, undefined);
  assert.equal(globalThis.document, undefined);

  for (const file of allJs) {
    const rel = toRel(file);
    if (skip.has(rel)) continue;
    await import(pathToFileURL(file).href);
  }
});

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

test('only host-globals.js, theme.js and unconverted files assign globals', () => {
  const allowedAlways = new Set(['core/host-globals.js', 'theme.js']);
  // Shrinking allowlist of files not yet converted to ESM imports/exports.
  const unconvertedAllowlist = new Set([
    'core/overlays/setup-extra-plans.js',
    'core/overlays/setup.js',
    'core/overlays/welcome.js',
    'core/router-actions.js',
    'core/router-lazy.js',
    'core/router.js',
    'sections/automations/app-profiles.js',
    'sections/automations/detection.js',
    'sections/automations/rules.js',
    'sections/automations/scheduled.js',
    'sections/monitoring/battery-chart.js',
    'sections/monitoring/battery.js',
    'sections/monitoring/metrics.js',
    'sections/overview/energy-suggestions.js',
    'sections/overview/settings-store.js',
    'sections/overview/shell.js',
    'sections/power-plans/active-plan.js',
    'sections/power-plans/history.js',
    'sections/power-plans/keep-awake.js',
    'sections/power-plans/plan-catalog.js',
    'sections/settings/appearance-settings.js',
    'sections/settings/core.js',
    'sections/settings/hotkeys.js',
    'sections/settings/theme-chooser.js',
    'sections/settings/updates-modal.js',
    'sections/settings/updates-section.js',
    'sections/widgets/appearance-helpers.js',
    'sections/widgets/appearance.js',
    'sections/widgets/catalog.js',
  ]);

  const pattern = /\bwindow\.[A-Za-z0-9_$]+\s*=(?!=)|\b(?:globalThis|win)\.(?:Volt[A-Za-z0-9_$]*|__volt[A-Za-z0-9_$]*|Host|I18n)\s*=(?!=)|\bObject\.assign\(\s*(?:window|globalThis|win)\b/;
  const allJs = listFiles(jsRoot, file => file.endsWith('.js'));
  const offenders = [];
  const stale = new Set(unconvertedAllowlist);

  for (const file of allJs) {
    const rel = toRel(file);
    const clean = stripComments(readFileSync(file, 'utf8'));
    if (pattern.test(clean)) {
      if (allowedAlways.has(rel)) continue;
      if (unconvertedAllowlist.has(rel)) {
        stale.delete(rel);
        continue;
      }
      offenders.push(rel);
    }
  }

  assert.deepEqual(offenders, [], 'unexpected direct global assignment');
  assert.deepEqual([...stale], [], 'remove converted files from unconvertedAllowlist');
});

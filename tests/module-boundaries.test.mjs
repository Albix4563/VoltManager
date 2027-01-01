import test from 'node:test';
import assert from 'node:assert/strict';
import { jsRoot, listFiles, readStaticSpecifiers, walkGraph } from './helpers/module-graph.mjs';

// A back-edge on the current DFS path is a cycle; sharing a finished dependency is not.
function findCycle(edges) {
  const imports = new Map(), finished = new Set(), active = new Set();
  for (const { from, to } of edges) {
    if (!imports.has(from)) imports.set(from, []);
    imports.get(from).push(to);
  }
  function visit(file) {
    if (active.has(file)) {
      const chain = [...active];
      return chain.slice(chain.indexOf(file)).concat(file);
    }
    if (finished.has(file)) return;
    active.add(file);
    for (const dependency of imports.get(file) ?? []) {
      const cycle = visit(dependency);
      if (cycle) return cycle;
    }
    active.delete(file);
    finished.add(file);
  }
  for (const file of imports.keys()) {
    const cycle = visit(file);
    if (cycle) return cycle;
  }
}

const files = listFiles(jsRoot, f => f.endsWith('.js'));
const { edges } = walkGraph(files, { includeDynamic: false });

test('all dashboard modules, including deferred modules, have an acyclic static import graph', () => {
  assert.equal(findCycle(edges)?.join(' → '), undefined);
});

test('static cycles include re-exports, but not dynamic imports', () => {
  const cycle = new Map([
    ['a', "import { x } from './b';"],
    ['b', "export { x } from './c';"],
    ['c', "export const x = 1;\nexport * from './a';"],
  ]);
  const dependencies = () => [...readStaticSpecifiers(cycle)].flatMap(([from, specs]) =>
    specs.map(spec => ({ from, to: spec.slice(2) })));
  assert.deepEqual(findCycle(dependencies()), ['a', 'b', 'c', 'a']);
  // Both of these used to be invisible to the regex: one side-effect edge
  // before a named import, and a whitespace-free named re-export.
  cycle.set('a', "import './b'; import { utility } from './other';");
  assert.deepEqual(findCycle(dependencies()), ['a', 'b', 'c', 'a']);
  cycle.set('a', "export{x}from './b';");
  assert.deepEqual(findCycle(dependencies()), ['a', 'b', 'c', 'a']);
  cycle.set('c', "export const x = () => import('./a');");
  assert.equal(findCycle(dependencies()), undefined);
});

test('core does not obtain shared settings, editor loading or gaming actions from Overview', () => {
  // Check resolved edges rather than spelling: aliases, side-effect imports and re-exports
  // must not quietly restore the dependency from the core to the overview shell.
  assert.deepEqual(edges.filter(({ from, to }) =>
    from.startsWith('core/') && to.startsWith('sections/overview/')), []);
});

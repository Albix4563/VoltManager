import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';
import { createLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';

const read = file => readFileSync(new URL('../src/VoltManager/wwwroot/js/' + file, import.meta.url), 'utf8');

test('only the active owner and detail reach the actual parameter reader predicates', () => {
    const owners = new Map();
    const lifecycle = createLifecycle(null);
    const lifecycleRegistry = { register: (name, module) => owners.set(name, module) };
    const context = vm.createContext({
        window: { VoltViewLifecycle: lifecycleRegistry },
        document: { addEventListener() {} },
        Host: { available: true, on() { return () => {}; } },
        VoltViewLifecycle: lifecycleRegistry,
    });
    vm.runInContext(read('sections/power-plans/plan-catalog.js'), context);
    vm.runInContext(read('sections/power-plans/timeouts.js'), context);
    vm.runInContext(read('sections/power-plans/advanced-params.js'), context);
    for (const [tab, key, advanced, timeouts] of [
        ['advanced', 'cpu', true, false], ['advanced', 'devices', true, false],
        ['advanced', 'cleanup', false, false], ['source', 'battery', false, false],
        ['source', 'screen', false, true],
    ]) {
        lifecycle.transition({ view: 'power-plans', subviews: { 'power-plans': tab }, detail: key });
        const route = lifecycle.route();
        assert.equal(owners.get('advanced-parameters').matches(route), advanced, tab + '/' + key);
        assert.equal(owners.get('power-timeouts').matches(route), timeouts, tab + '/' + key);
    }
});

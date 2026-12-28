import test from 'node:test';
import assert from 'node:assert/strict';
import { createLifecycle, installLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { initTimeouts } from '../src/VoltManager/wwwroot/js/sections/power-plans/timeouts.js';
import { initAdvancedParams } from '../src/VoltManager/wwwroot/js/sections/power-plans/advanced-params.js';
import { installBrowser } from './helpers/browser-env.mjs';

test('only the active owner and detail reach the actual parameter reader predicates', (t) => {
    const env = installBrowser({ timers: false });
    t.after(env.restore);
    const owners = new Map();
    const lifecycle = createLifecycle();
    const sharedLifecycle = installLifecycle();
    sharedLifecycle.reset();
    const origRegister = sharedLifecycle.register.bind(sharedLifecycle);
    sharedLifecycle.register = (name, module) => { owners.set(name, module); };
    t.after(() => { sharedLifecycle.register = origRegister; sharedLifecycle.reset(); });
    installBridge();
    initTimeouts();
    initAdvancedParams();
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

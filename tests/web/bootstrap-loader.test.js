const test = require('node:test');
const assert = require('node:assert/strict');
const { pathToFileURL } = require('node:url');
const path = require('node:path');

const shellUrl = pathToFileURL(
    path.join(__dirname, '../../src/VoltManager/wwwroot/js/sections/overview/shell.js')
).href;
const loadShell = () => import(shellUrl);

function deferred() {
    let resolve, reject;
    const promise = new Promise((res, rej) => { resolve = res; reject = rej; });
    return { promise, resolve, reject };
}

test('failed deferred power module is not marked done and succeeds on retry', async () => {
    const { createPowerScriptLoader } = await loadShell();
    const calls = [];
    const inits = [];
    const firstAttempt = deferred();
    const secondAttempt = deferred();
    let stepCalls = 0;

    const ensure = createPowerScriptLoader([
        ['first', async () => { calls.push('first'); return { initFirst: () => inits.push('first') }; }, 'initFirst'],
        ['second', () => {
            calls.push('second');
            return ++stepCalls === 1 ? firstAttempt.promise : secondAttempt.promise;
        }, 'initSecond'],
    ]);

    const firstPromise = ensure();
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(calls, ['first', 'second']);
    assert.deepEqual(inits, ['first']);

    const rejection = assert.rejects(firstPromise, /load failed: second/);
    firstAttempt.reject(new Error('load failed: second'));
    await rejection;

    const retryPromise = ensure();
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(calls, ['first', 'second', 'second'], 'completed step is not re-run; failed step retries');
    secondAttempt.resolve({ initSecond: () => inits.push('second') });
    await retryPromise;
    assert.deepEqual(inits, ['first', 'second']);
});

test('concurrent deferred power script loads share a single sequential chain', async () => {
    const { createPowerScriptLoader } = await loadShell();
    const tick = () => new Promise(resolve => setImmediate(resolve));
    const calls = [];
    const loads = new Map();
    const inits = [];

    const makeStep = (key, initName) => [key, () => {
        calls.push(key);
        const d = deferred();
        loads.set(key, d);
        return d.promise;
    }, initName];

    const ensure = createPowerScriptLoader([
        makeStep('plan-catalog', 'initPlanCatalog'),
        makeStep('timeouts', 'initTimeouts'),
        makeStep('advanced-params', 'initAdvancedParams'),
    ]);

    const p1 = ensure();
    const p2 = ensure();
    await tick();
    assert.deepEqual(calls, ['plan-catalog']);
    loads.get('plan-catalog').resolve({ initPlanCatalog: () => inits.push('plan-catalog') });
    await tick();
    assert.deepEqual(calls, ['plan-catalog', 'timeouts']);
    loads.get('timeouts').resolve({ initTimeouts: () => inits.push('timeouts') });
    await tick();
    assert.deepEqual(calls, ['plan-catalog', 'timeouts', 'advanced-params']);
    loads.get('advanced-params').resolve({ initAdvancedParams: () => inits.push('advanced-params') });
    await Promise.all([p1, p2]);
    assert.deepEqual(inits, ['plan-catalog', 'timeouts', 'advanced-params']);
});

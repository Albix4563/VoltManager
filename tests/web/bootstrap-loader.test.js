const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const { readFileSync } = require('node:fs');
const path = require('node:path');

const assetVersionSource = readFileSync(
    path.join(__dirname, '../../src/VoltManager/wwwroot/js/asset-version.js'), 'utf8');
const shellSource = readFileSync(
    path.join(__dirname, '../../src/VoltManager/wwwroot/js/sections/overview/shell.js'), 'utf8');
const lazySource = readFileSync(
    path.join(__dirname, '../../src/VoltManager/wwwroot/js/core/router-lazy.js'), 'utf8')
    .replace(/^export\s+/gm, '');

function createLazyHarness() {
    const loads = new Map();
    const calls = [];
    const window = { document: { addEventListener() {} } };
    const document = { baseURI: 'https://voltmanager.local/' };
    const context = vm.createContext({ window, document, URL, Promise, Error, Map, Set, setImmediate });
    vm.runInContext(assetVersionSource, context);
    vm.runInContext(lazySource, context);
    context.window.VoltSectionLoader = context.createSectionLoader({
        win: context.window,
        doc: document,
        importer(href) {
            calls.push(href);
            return new Promise((resolve, reject) => {
                loads.set(href, { resolve, reject });
            });
        },
    });
    const slice = shellSource.slice(
        shellSource.indexOf('    const deferredPowerScripts'),
        shellSource.indexOf('    function needsPowerScripts'));
    vm.runInContext(
        slice.slice(0, slice.indexOf('    const navList =')) + '\n' +
        slice.slice(slice.indexOf('    let pendingPowerScripts = null;'), slice.indexOf('    function isHostAvailable')) + '\n' +
        slice.slice(slice.indexOf('    function loadScriptOnce(')),
        context,
    );
    return { context, loads, calls };
}

test('failed deferred script is removed and a fresh node succeeds on retry', async () => {
    const { context, loads, calls } = createLazyHarness();
    const firstPromise = context.loadScriptOnce('js/sections/power-plans/advanced-params.js');
    await Promise.resolve();
    const href = calls[0];
    const rejection = assert.rejects(firstPromise, /load failed: advanced-params\.js/);
    loads.get(href).reject(new Error('load failed: advanced-params.js'));
    await rejection;

    assert.equal(calls.length, 1);

    const secondPromise = context.loadScriptOnce('js/sections/power-plans/advanced-params.js');
    await Promise.resolve();
    assert.equal(calls.length, 2, 'retry must re-trigger dynamic import');
    loads.get(calls[1]).resolve({});
    await secondPromise;
});

test('concurrent deferred power script loads share a single loader chain', async () => {
    const tick = () => new Promise(resolve => setImmediate(resolve));
    const { context, loads, calls } = createLazyHarness();
    const p1 = context.ensurePowerScripts();
    const p2 = context.ensurePowerScripts();
    await tick();
    assert.equal(calls.length, 1);
    loads.get(calls[0]).resolve({});
    await tick();
    assert.equal(calls.length, 2);
    loads.get(calls[1]).resolve({});
    await tick();
    assert.equal(calls.length, 3);
    loads.get(calls[2]).resolve({});
    await tick();
    assert.equal(calls.length, 4);
    loads.get(calls[3]).resolve({});
    await Promise.all([p1, p2]);
    assert.equal(context.window.__voltPowerScriptsLoaded, true);
});

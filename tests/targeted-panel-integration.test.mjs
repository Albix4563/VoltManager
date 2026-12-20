import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import { createDocumentHarness, FakeNode } from './helpers/dom-harness.mjs';

const read = file => readFileSync(new URL('../src/VoltManager/wwwroot/' + file, import.meta.url), 'utf8');

function loadPowerCore() {
    const document = createDocumentHarness();
    let core;
    const window = { VoltPowerFeatureFactories: { capture: api => { core = api; return {}; } } };
    vm.runInNewContext(read('js/power.js'), { document, window, Host: { available: true, call: () => new Promise(() => {}) } });
    return core;
}

test('gaming manual, detection and idle each get a separate mount before their settings', () => {
    const document = createDocumentHarness();
    const main = document.registerId(new FakeNode({ id: 'main-content' }));
    const window = {};
    vm.runInNewContext(read('js/ui-reorganization.layout.js'), { document, window });
    window.VoltUiReorg.installViews();
    const automations = main.children[0].children.find(node => node.dataset.vmView === 'automations');
    const slots = ['vm-automation-gaming', 'vm-automation-detection', 'vm-automation-protections',
        'vm-gaming-detection-settings', 'vm-gaming-app-rules', 'vm-gaming-idle-settings'];
    // Mounting one feature must never replace a sibling's wired control.
    const emptyDivs = [...automations.innerHTML.matchAll(/<div\b[^>]*\bid="([^"]+)"[^>]*>\s*<\/div>/g)]
        .map(match => match[1]).filter(id => slots.includes(id));
    assert.deepEqual(emptyDivs, slots);
});

test('opt-in power switches expose their visible label and keep accessibility state in sync', () => {
    const core = loadPowerCore();
    const markup = core.optionHtml('heavy-windows', 'heavyWindows', 'heavyWindowsSub', 'display_settings', true, true);
    const button = markup.match(/<button\b[^>]*>/)?.[0] || '';
    for (const attr of ['type="button"', 'role="switch"', 'aria-checked="true"',
        'aria-labelledby="heavy-windows-title"', 'aria-describedby="heavy-windows-sub"'])
        assert.ok(button.includes(attr), 'missing ' + attr);
    const element = new FakeNode({ tagName: 'BUTTON' });
    element.setAttribute('role', 'switch');
    core.setToggle(element, false);
    assert.equal(element.dataset.on, 'false');
    assert.equal(element.getAttribute('aria-checked'), 'false');
    core.setToggle(element, true);
    assert.equal(element.dataset.on, 'true');
    assert.equal(element.getAttribute('aria-checked'), 'true');

    // The existing app-profile helper caller did not request a new interaction model.
    assert.doesNotMatch(core.optionHtml('app-profile-main', '', '', 'apps', true), /role="switch"|<button/);
    const legacy = new FakeNode();
    core.setToggle(legacy, true);
    assert.equal(legacy.dataset.on, 'true');
    assert.equal(legacy.getAttribute('aria-checked'), null);
});

test('a late settings write cannot undo a later idle switch, and rejection releases the next edit', async () => {
    const core = loadPowerCore();
    let settle;
    let enabled = false;
    const pending = new Promise(resolve => { settle = resolve; });
    const first = core.runGamingEdit(async () => {
        await pending;
        // A whole-settings write containing the previous idle setting.
        enabled = false;
    });
    const second = core.runGamingEdit(() => { enabled = true; });
    await Promise.resolve();
    assert.equal(enabled, false, 'the second write must wait for the earlier snapshot');
    settle();
    await Promise.all([first, second]);
    assert.equal(enabled, true);
    const failed = core.runGamingEdit(() => { throw new Error('Rejected'); });
    const later = core.runGamingEdit(() => { enabled = false; });
    await assert.rejects(failed, /Rejected/);
    await later;
    assert.equal(enabled, false);
});

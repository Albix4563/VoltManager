import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { setToggle } from '../src/VoltManager/wwwroot/js/core/dom.js';
import { optionHtml, runGamingEdit } from '../src/VoltManager/wwwroot/js/sections/automations/rules.js';
import { FakeNode } from './helpers/dom-harness.mjs';

const read = file => readFileSync(new URL('../src/VoltManager/wwwroot/' + file, import.meta.url), 'utf8');

test('gaming manual, detection and idle each get a separate mount before their settings', () => {
    const html = read('index.html');
    const start = html.indexOf('id="view-automations"');
    const end = html.indexOf('id="view-settings"', start);
    assert.ok(start !== -1 && end > start, 'view-automations section must exist');
    const automationsHtml = html.slice(start, end);
    const slots = ['vm-automation-gaming', 'vm-automation-detection',
        'vm-gaming-detection-settings', 'vm-gaming-app-rules'];
    // Mounting one feature must never replace a sibling's wired control.
    const slotIds = [...automationsHtml.matchAll(/<div\b[^>]*\bid="([^"]+)"/g)]
        .map(match => match[1]).filter(id => slots.includes(id));
    assert.deepEqual(slotIds, slots);
});

test('opt-in power switches expose their visible label and keep accessibility state in sync', () => {
    const markup = optionHtml('heavy-windows', 'heavyWindows', 'heavyWindowsSub', 'display_settings', true, true);
    const button = markup.match(/<button\b[^>]*>/)?.[0] || '';
    for (const attr of ['type="button"', 'role="switch"', 'aria-checked="true"',
        'aria-labelledby="heavy-windows-title"', 'aria-describedby="heavy-windows-sub"'])
        assert.ok(button.includes(attr), 'missing ' + attr);
    const element = new FakeNode({ tagName: 'BUTTON' });
    element.setAttribute('role', 'switch');
    setToggle(element, false);
    assert.equal(element.dataset.on, 'false');
    assert.equal(element.getAttribute('aria-checked'), 'false');
    setToggle(element, true);
    assert.equal(element.dataset.on, 'true');
    assert.equal(element.getAttribute('aria-checked'), 'true');

    // The existing app-profile helper caller did not request a new interaction model.
    assert.doesNotMatch(optionHtml('app-profile-main', '', '', 'apps', true), /role="switch"|<button/);
    const legacy = new FakeNode();
    setToggle(legacy, true);
    assert.equal(legacy.dataset.on, 'true');
    assert.equal(legacy.getAttribute('aria-checked'), null);
});

test('a late settings write cannot undo a later idle switch, and rejection releases the next edit', async () => {
    let settle;
    let enabled = false;
    const pending = new Promise(resolve => { settle = resolve; });
    const first = runGamingEdit(async () => {
        await pending;
        // A whole-settings write containing the previous idle setting.
        enabled = false;
    });
    const second = runGamingEdit(() => { enabled = true; });
    await Promise.resolve();
    assert.equal(enabled, false, 'the second write must wait for the earlier snapshot');
    settle();
    await Promise.all([first, second]);
    assert.equal(enabled, true);
    const failed = runGamingEdit(() => { throw new Error('Rejected'); });
    const later = runGamingEdit(() => { enabled = false; });
    await assert.rejects(failed, /Rejected/);
    await later;
    assert.equal(enabled, false);
});

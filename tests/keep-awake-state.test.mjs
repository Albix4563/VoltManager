import assert from 'node:assert/strict';
import test from 'node:test';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { createKeepAwake } from '../src/VoltManager/wwwroot/js/sections/power-plans/keep-awake.js';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';

const manualOff = { enabled: false, lastChangedUtc: '2026-03-10T09:30:00Z', maxMinutes: 45, autoDisableOnBattery: true };
const idle = { ...manualOff, applied: false, automationRequested: false, remainingSeconds: null, message: 'inactive', lastAutoDisableReason: null };
const profile = { ...idle, applied: true, automationRequested: true, message: 'active', lastAutoDisableReason: 'timeout' };
const tick = () => new Promise(resolve => setImmediate(resolve));

// Model the WebView boundary, not the Windows service. The browser test separately exercises
// real labels, keyboard defaults, accessibility, translations, layout and the actual settings bootstrap.
async function harness(t, { configured = true } = {}) {
    const env = installBrowser({ timers: false });
    t.after(env.restore);
    const { document, respond } = env;
    const i18n = createI18n({ surface: 'dashboard', load: async () => ({ core: {} }) });
    await i18n.ready;
    installBridge();

    const make = id => document.registerId(new FakeNode({ id }));
    const mount = make('vm-keep-awake');
    const ids = ['panel', 'status', 'badge', 'badge-label', 'max-input', 'max-title', 'max-unit', 'toggle-error', 'max-error', 'battery-error'];
    const panel = make('keep-awake-panel');
    mount.appendChild(panel);
    for (const id of ids.slice(1)) panel.appendChild(make('keep-awake-' + id));
    for (const part of ['toggle', 'battery', 'max']) {
        const row = make('pref-keep-awake-' + part);
        panel.appendChild(row);
        if (part !== 'max') row.appendChild(make('toggle-keep-awake-' + part));
    }
    const el = id => document.getElementById(id);
    const status = () => (el('keep-awake-badge-label').textContent || el('keep-awake-status').textContent);
    const input = el('keep-awake-max-input');
    Object.defineProperty(input, 'valueAsNumber', { get() { return this.value === '' ? NaN : Number(this.value); } });
    const settings = { keepAwake: { ...manualOff } };
    const writes = [];
    const genericSave = () => { writes.push(structuredClone(settings.keepAwake)); return Promise.resolve(); };
    const core = {
        lifecycle: { register() {} },
        tt: key => key === 'keepStatusActiveTimed' ? key + ' {time}' : key,
        setToggle(node, on) { if (node) node.dataset.on = String(on); },
        checkBatteryPresence() {},
        refreshPowerLabels() {},
        scheduleSave: genericSave,
        saveNow: genericSave,
    };
    const module = createKeepAwake(core);
    if (configured) module.load(settings);
    const open = () => { module.descriptor.init(); module.descriptor.activate(); };
    const event = data => respond({ event: 'keepAwakeChanged', data });
    const rpcCalls = () => env.sent.map(msg => ({
        id: msg.id,
        method: msg.method,
        payload: msg.payload,
        resolve: result => respond({ id: msg.id, ok: true, result }),
        reject: err => respond({ id: msg.id, ok: false, error: err.message }),
    }));
    function fire(target, type) {
        const e = { type, target, preventDefault() {} };
        target.closest = selector => {
            for (let node = target; node; node = node.parentElement) if (selector === '#' + node.id) return node;
            return null;
        };
        for (let node = target; node; node = node.parentElement) node.dispatchEvent(e);
        document.dispatchEvent(e);
    }
    return {
        settings, writes, module, open, el, status, event, genericSave,
        get calls() { return rpcCalls(); },
        edit(value) { input.value = String(value); fire(input, 'input'); fire(input, 'change'); },
        click(part = 'toggle') { fire(el('toggle-keep-awake-' + part), 'click'); },
        read: () => rpcCalls().filter(c => c.method === 'getKeepAwakeState').at(-1),
        command: () => rpcCalls().filter(c => c.method.startsWith('setKeep')).at(-1),
    };
}

test('route opened before settings fetches live state and projects a newer event into a late settings cache', async (t) => {
    const h = await harness(t, { configured: false }); h.open();
    assert.ok(h.read(), 'opening the route must not wait for global settings to request runtime state');
    h.event({ ...profile, maxMinutes: 87 });
    h.read().resolve({ ...idle, maxMinutes: 4 }); await tick();
    h.module.load(h.settings);
    assert.equal(h.el('keep-awake-max-input').value, '87');
    assert.equal(h.settings.keepAwake.maxMinutes, 87);
    assert.equal(h.status(), 'keepStatusProfile');
});

test('requested preference is not an applied Windows state; an active app profile supersedes an old stop reason', async (t) => {
    const h = await harness(t); h.settings.keepAwake.enabled = true; h.open();
    assert.equal(h.status(), 'keepStatusChecking');
    h.read().resolve(profile); await tick();
    assert.equal(h.el('toggle-keep-awake-toggle').dataset.on, 'false');
    assert.equal(h.status(), 'keepStatusProfile');
    for (const [snapshot, status] of [
        [{ ...idle, enabled: true }, 'keepStatusNotApplied'],
        [{ ...idle, automationRequested: true, lastAutoDisableReason: 'battery' }, 'keepStatusBattery'],
        [{ ...idle, lastAutoDisableReason: 'timeout' }, 'keepStatusTimeout'],
        [{ ...idle, enabled: true, applied: true, remainingSeconds: null }, 'keepStatusActive'],
    ]) { h.event(snapshot); assert.equal(h.status(), status); }
});

test('a rejected safety change rolls back the cache before a subsequent generic save, without a fallback write', async (t) => {
    const h = await harness(t); h.open(); h.read().resolve(idle); await tick();
    h.edit(93); assert.equal(h.command()?.method, 'setKeepAwakeSafety');
    h.event(profile); h.command().reject(new Error('fixture refusal')); await tick();
    assert.equal(h.writes.length, 0, 'a refusal must not call saveSettings as a fallback');
    assert.equal(h.el('keep-awake-max-input').value, '45');
    assert.equal(h.el('keep-awake-max-error').textContent, 'keepSafetyError');
    h.event({ ...profile, lastChangedUtc: '2026-03-10T11:23:00Z' });
    assert.equal(h.status(), 'keepStatusProfile');
    assert.equal(h.el('keep-awake-max-error').textContent, 'keepSafetyError');
    await h.genericSave();
    assert.deepEqual(h.writes.at(-1), { ...manualOff, lastChangedUtc: '2026-03-10T11:23:00Z' });
});

test('a successful native duration is not undone by a whole-settings save before its echo reaches the view', async (t) => {
    const h = await harness(t); h.open(); h.read().resolve(idle); await tick();
    h.edit(93); assert.equal(h.command().payload.maxMinutes, 93);
    // The setter has committed 93, but its event/reply are still in transit. The
    // real generic handler REPLACES KeepAwake; it does not merge or preserve it.
    await h.genericSave();
    const nativeMinutesAfterOtherSave = h.writes.at(-1).maxMinutes;
    h.event({ ...idle, maxMinutes: 93 }); h.command().resolve({ ...idle, maxMinutes: 93 }); await tick();
    assert.equal(nativeMinutesAfterOtherSave, 93, 'the unrelated write must not send the old 45');
    assert.equal(h.settings.keepAwake.maxMinutes, nativeMinutesAfterOtherSave);
    assert.equal(h.writes.length, 1);
});

test('a failed manual command surfaces a local error and does not roll back a newer Windows event', async (t) => {
    const h = await harness(t); h.open(); h.read().resolve(idle); await tick();
    h.click(); h.click(); assert.deepEqual(h.calls.filter(c => c.method.startsWith('set')).map(c => [c.method, c.payload.enabled]), [['setKeepAwake', true]]);
    assert.equal(h.status(), 'keepStatusIdle'); // no optimistic claim that Windows has applied the request
    const latest = { ...profile, lastChangedUtc: '2026-03-10T12:04:59Z' };
    h.event(latest); h.command().reject(new Error('fixture refusal')); await tick();
    assert.equal(h.status(), 'keepStatusProfile');
    assert.equal(h.el('keep-awake-toggle-error').textContent, 'keepToggleError');
    assert.equal(h.el('toggle-keep-awake-toggle').dataset.on, 'false');
    await h.genericSave(); assert.deepEqual(h.writes, [{ ...manualOff, lastChangedUtc: latest.lastChangedUtc }]);
});

test('only the committed native response or a newer event supplies preference values and the expiry timestamp', async (t) => {
    const h = await harness(t); h.open(); h.read().resolve(idle); await tick();
    h.click();
    h.command().resolve({ ...idle, enabled: true, applied: true, remainingSeconds: 2400, lastChangedUtc: '2026-03-10T12:05:00Z' }); await tick();
    assert.equal(h.settings.keepAwake.lastChangedUtc, '2026-03-10T12:05:00Z');
    assert.match(h.status(), /^keepStatusActiveTimed /);
    assert.equal(h.writes.length, 0);
    h.edit(90); h.event({ ...profile, maxMinutes: 12, lastChangedUtc: '2026-03-10T12:12:00Z' });
    h.command().resolve({ ...idle, maxMinutes: 90 }); await tick();
    assert.equal(h.el('keep-awake-max-input').value, '12');
    assert.equal(h.settings.keepAwake.lastChangedUtc, '2026-03-10T12:12:00Z');
    assert.equal(h.status(), 'keepStatusProfile');
});

test('duration is an integer from 0 to 1440: invalid changes never send a command or change saved limits', async (t) => {
    const h = await harness(t); h.open(); h.read().resolve(idle); await tick();
    for (const invalid of ['', -1, 3.5, 1441]) h.edit(invalid);
    assert.equal(h.command(), undefined);
    assert.equal(h.settings.keepAwake.maxMinutes, 45);
    assert.equal(h.el('keep-awake-max-error').textContent, 'keepDurationInvalid');
    for (const valid of [0, 1440, 37]) {
        h.edit(valid); assert.equal(h.command().payload.maxMinutes, valid);
        h.command().resolve({ ...idle, maxMinutes: valid }); await tick();
        assert.equal(h.settings.keepAwake.maxMinutes, valid);
        assert.equal(h.el('keep-awake-max-error').textContent, '');
    }
});

test('returning to this sheet during a pending command shows newer host facts received while it was hidden', async (t) => {
    const h = await harness(t); h.open(); h.read().resolve(idle); await tick();
    h.click(); h.module.descriptor.deactivate(); h.event(profile); h.module.descriptor.activate();
    assert.equal(h.status(), 'keepStatusProfile');
    assert.equal(h.el('toggle-keep-awake-toggle').getAttribute('aria-disabled'), 'true');
    h.command().resolve(idle); await tick();
    assert.equal(h.el('toggle-keep-awake-toggle').getAttribute('aria-disabled'), 'false');
    assert.equal(h.status(), 'keepStatusProfile');
});

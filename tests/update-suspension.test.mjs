import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { readMainWindow } from './backend-source.mjs';
import { namespaces } from './i18n-catalogs.mjs';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';

const updateCoordinatorPath = new URL('../src/VoltManager/Features/Updates/UpdateCoordinator.cs', import.meta.url);
const updateLifecyclePath = new URL('../src/VoltManager/Features/Updates/UpdateLifecycleCoordinator.cs', import.meta.url);

const mainWindowSource = readMainWindow();
const updateCoordinatorSource = fs.readFileSync(updateCoordinatorPath, 'utf8');
const catalogSource = JSON.stringify(namespaces);

test('update suspension copy documents manual checks and fifteen-minute cadence', () => {
    assert.match(catalogSource, /Manual update checks remain available/);
});

test('settings copy reports the fifteen-minute automatic cadence', () => {
    assert.match(catalogSource, /every 15 minutes/);
    assert.match(catalogSource, /ogni 15 minuti/);
});

test('automatic update lifecycle starts before the minimized-tray branch', () => {
    const lifecycleIndex = mainWindowSource.indexOf('_updateLifecycle.Start();');
    const minimizedIndex = mainWindowSource.indexOf('if (startMinimized)');
    assert.ok(lifecycleIndex >= 0, 'startup update lifecycle must be initialized');
    assert.ok(minimizedIndex >= 0, 'minimized startup branch must exist');
    assert.ok(lifecycleIndex < minimizedIndex, 'update lifecycle must not wait for WebView/tray restore');
    assert.match(fs.readFileSync(updateLifecyclePath, 'utf8'), /updateCoordinator\.Start\(\);/);
    assert.doesNotMatch(mainWindowSource, /CheckNowAsync\(automatic: true\)/);
    assert.match(updateCoordinatorSource, /FirstCheckDelay\s*=\s*TimeSpan\.FromSeconds\(25\)/);
    assert.match(updateCoordinatorSource, /_createTimer\(FirstCheckDelay,\s*UpdateSchedulePolicy\.AutomaticCheckInterval,/);
});

test('update suspension is imported and initialized by main.js instead of script injection', () => {
    const mainJs = fs.readFileSync(new URL('../src/VoltManager/wwwroot/js/main.js', import.meta.url), 'utf8');
    assert.match(mainJs, /import\s+\{\s*initUpdateSuspension\s*\}\s+from\s+'\.\/update-suspension\.js';/);
    const statusIdx = mainJs.indexOf('initOverviewStatus();');
    const suspensionIdx = mainJs.indexOf('initUpdateSuspension();');
    assert.ok(statusIdx >= 0 && suspensionIdx > statusIdx, 'initUpdateSuspension() must run after initOverviewStatus()');
    const uiSource = fs.readFileSync(new URL('../src/VoltManager/wwwroot/js/update-suspension.js', import.meta.url), 'utf8');
    assert.doesNotMatch(uiSource, /document\.querySelector\('script\[data-update-suspension\]'\)/);
    assert.doesNotMatch(mainWindowSource, /LoadUpdateSuspensionUi|update-suspension\.js/);
    const smoke = fs.readFileSync(new URL('./VoltManager.WindowsHarness/SettingsIndexSmoke.cs', import.meta.url), 'utf8');
    assert.doesNotMatch(smoke, /update-suspension\.js|data-update-suspension/);
    assert.match(smoke, /window\.Host\?\.available && window\.VoltUiReorg\?\.ready && !window\.__voltSettings/);
});

test('update suspension mounts both before and after settingsloaded and calls snooze/resume RPCs', async (t) => {
    for (const beforeSettings of [true, false]) {
        const env = installBrowser({ timers: false });
        t.after(env.restore);
        const { window, document, localStorage, CustomEvent } = env;
        installBridge();
        const i18n = createI18n({
            surface: 'dashboard',
            load: loadSurfaceCatalogs,
            view: window,
            doc: document,
            storage: localStorage,
            Event: CustomEvent,
        });
        await i18n.ready;

        const mountedNodes = new Map();
        const silentPref = new FakeNode({ id: 'pref-silent-auto-updates' });
        silentPref.insertAdjacentHTML = (_pos, html) => {
            assert.match(html, /id="pref-update-suspension"/);
            const optionValues = [...html.matchAll(/<option value="([^"]+)"/g)].map(m => m[1]);
            assert.deepEqual(optionValues, ['1', '5', '7', '12']);
            for (const id of ['pref-update-suspension', 'update-suspension-status', 'update-suspend-days', 'btn-suspend-updates', 'btn-resume-updates']) {
                const node = new FakeNode({ id });
                if (id === 'update-suspend-days') node.value = '5';
                document.registerId(node);
                mountedNodes.set(id, node);
            }
        };
        document.registerId(silentPref);
        document.registerId(new FakeNode({ id: 'pref-auto-updates-sub' }));
        document.registerId(new FakeNode({ id: 'toggle-auto-updates', dataset: { on: 'true' } }));
        document.registerId(new FakeNode({ id: 'toggle-silent-auto-updates', dataset: { on: 'true' } }));

        const calls = [];
        window.Host.call = async (method, payload) => {
            calls.push({ method, payload });
            if (method === 'snoozeUpdate') return { snoozedUntilUtc: new Date(Date.now() + 5 * 86400000).toISOString() };
            if (method === 'setAutoUpdateChecks') return { autoUpdates: { enabled: true, silentInstallEnabled: true, snoozedUntilUtc: null } };
            return {};
        };

        const settings = { autoUpdates: { enabled: true, silentInstallEnabled: true, updateChannel: 'stable', intervalMinutes: 15, snoozedUntilUtc: null } };
        if (!beforeSettings) window.__voltSettings = { get: () => settings };

        const { initUpdateSuspension } = await import(`./../src/VoltManager/wwwroot/js/update-suspension.js?order=${beforeSettings ? 'before' : 'after'}`);
        initUpdateSuspension();

        if (beforeSettings) {
            assert.equal(mountedNodes.has('pref-update-suspension'), false, 'must wait for settingsloaded when injected before settings');
            window.__voltSettings = { get: () => settings };
            document.dispatchEvent({ type: 'settingsloaded' });
        }

        assert.equal(mountedNodes.has('pref-update-suspension'), true, 'must mount suspension UI');
        mountedNodes.get('btn-suspend-updates').dispatchEvent({ type: 'click', target: mountedNodes.get('btn-suspend-updates') });
        await new Promise(resolve => setImmediate(resolve));
        assert.deepEqual(calls[0], { method: 'snoozeUpdate', payload: { minutes: 5 * 24 * 60 } });

        mountedNodes.get('btn-resume-updates').dispatchEvent({ type: 'click', target: mountedNodes.get('btn-resume-updates') });
        await new Promise(resolve => setImmediate(resolve));
        assert.deepEqual(calls[1], { method: 'setAutoUpdateChecks', payload: { enabled: true } });
    }
});

test('manual update check remains wired to the normal checkForUpdates RPC', async (t) => {
    const env = installBrowser({ timers: false });
    t.after(env.restore);
    installBridge();
    const i18n = createI18n({
        surface: 'dashboard',
        load: loadSurfaceCatalogs,
        view: env.window,
        doc: env.document,
        storage: env.localStorage,
        Event: env.CustomEvent,
    });
    await i18n.ready;

    const btnCheck = env.document.registerId(new FakeNode({ id: 'btn-check-updates', tagName: 'BUTTON' }));
    const icon = new FakeNode({ tagName: 'SPAN', classes: ['material-symbols-outlined'] });
    btnCheck.querySelector = sel => sel === '.material-symbols-outlined' ? icon : null;
    const status = env.document.registerId(new FakeNode({ id: 'update-status' }));
    env.document.registerId(new FakeNode({ id: 'btn-download-label' }));

    const { initUpdatesSection } = await import('../src/VoltManager/wwwroot/js/sections/settings/updates-section.js?case=manual-check');
    initUpdatesSection();

    btnCheck.dispatchEvent({ type: 'click', target: btnCheck });
    assert.equal(btnCheck.disabled, false, 'native disable would drop keyboard focus');
    assert.equal(btnCheck.getAttribute('aria-disabled'), 'true');
    assert.equal(btnCheck.getAttribute('aria-busy'), 'true');
    btnCheck.dispatchEvent({ type: 'click', target: btnCheck });
    assert.equal(env.sent.filter(m => m.method === 'checkForUpdates').length, 1);
    assert.equal(icon.classList.contains('spinning'), true);

    const req = env.sent.find(m => m.method === 'checkForUpdates');
    assert.ok(req, 'clicking #btn-check-updates must send checkForUpdates RPC');
    env.respond({ id: req.id, ok: true, result: { status: 'ok', updateAvailable: false, latestVersion: '1.0.0', message: 'FAKE-PRIVATE-CONTEXT' } });
    await new Promise(resolve => setImmediate(resolve));

    assert.equal(btnCheck.disabled, false);
    assert.equal(btnCheck.getAttribute('aria-disabled'), null);
    assert.equal(btnCheck.getAttribute('aria-busy'), null);
    assert.equal(icon.classList.contains('spinning'), false);
    assert.equal(status.textContent, i18n.t('upd_status_current'));
});

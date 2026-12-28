import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { readMainWindow } from './backend-source.mjs';
import { namespaces } from './i18n-catalogs.mjs';

const uiPath = new URL('../src/VoltManager/wwwroot/js/update-suspension.js', import.meta.url);
const updateCoordinatorPath = new URL('../src/VoltManager/Features/Updates/UpdateCoordinator.cs', import.meta.url);
const updateLifecyclePath = new URL('../src/VoltManager/Features/Updates/UpdateLifecycleCoordinator.cs', import.meta.url);
const settingsPath = new URL('../src/VoltManager/wwwroot/js/sections/settings/updates-section.js', import.meta.url);

const uiSource = fs.readFileSync(uiPath, 'utf8');
const mainWindowSource = readMainWindow();
const updateCoordinatorSource = fs.readFileSync(updateCoordinatorPath, 'utf8');
const settingsSource = fs.readFileSync(settingsPath, 'utf8');
const catalogSource = JSON.stringify(namespaces);

test('update suspension UI exposes exactly the requested day presets', () => {
    assert.match(uiSource, /SUPPORTED_DAYS\s*=\s*\[1, 5, 7, 12\]/);
    for (const days of [1, 5, 7, 12]) {
        assert.match(uiSource, new RegExp(`option value="${days}"`));
    }
});

test('update suspension uses the host snooze deadline and can resume immediately', () => {
    assert.match(uiSource, /Host\.call\('snoozeUpdate', \{ minutes: days \* DAY_MINUTES \}\)/);
    assert.match(uiSource, /Host\.call\('setAutoUpdateChecks', \{ enabled: true \}\)/);
    assert.match(catalogSource, /Manual update checks remain available/);
});

test('settings copy reports the fifteen-minute automatic cadence', () => {
    assert.match(catalogSource, /every 15 minutes/);
    assert.match(catalogSource, /ogni 15 minuti/);
});

test('automatic update lifecycle starts before the minimized-tray branch', () => {
    const lifecycleIndex = mainWindowSource.indexOf('InitializeAutoUpdateLifecycle();');
    const minimizedIndex = mainWindowSource.indexOf('if (startMinimized)');
    assert.ok(lifecycleIndex >= 0, 'startup update lifecycle must be initialized');
    assert.ok(minimizedIndex >= 0, 'minimized startup branch must exist');
    assert.ok(lifecycleIndex < minimizedIndex, 'update lifecycle must not wait for WebView/tray restore');
    assert.match(mainWindowSource, /InitializeAutoUpdateLifecycle\(\)\s*=>\s*_updateLifecycle\.Start\(\)/);
    assert.match(fs.readFileSync(updateLifecyclePath, 'utf8'), /app\.UpdateCoordinator\.Start\(\);/);
    assert.doesNotMatch(mainWindowSource, /CheckNowAsync\(automatic: true\)/);
    assert.match(updateCoordinatorSource, /FirstCheckDelay\s*=\s*TimeSpan\.FromSeconds\(25\)/);
    assert.match(updateCoordinatorSource, /_createTimer\(FirstCheckDelay,\s*UpdateSchedulePolicy\.AutomaticCheckInterval,/);
});

test('the Windows smoke injects the same versioned suspension module as the main WebView', () => {
    assert.match(mainWindowSource, /LoadUpdateSuspensionUi\(core\)/);
    const asset = /s\.src=window\.VM_ASSET_URL\s*\?\s*window\.VM_ASSET_URL\('(js\/update-suspension\.js)'\)\s*:\s*'js\/update-suspension\.js'/;
    const mainAsset = mainWindowSource.match(asset)?.[1];
    assert.equal(mainAsset, 'js/update-suspension.js', 'main WebView must inject update-suspension.js via VM_ASSET_URL');
    assert.doesNotMatch(mainWindowSource, /update-suspension\.js\?v=/, 'main WebView must not hardcode update-suspension.js version');
    const smoke = fs.readFileSync(new URL('./VoltManager.WindowsHarness/SettingsIndexSmoke.cs', import.meta.url), 'utf8');
    assert.equal(smoke.match(asset)?.[1], mainAsset);
    assert.doesNotMatch(smoke, /update-suspension\.js\?v=/, 'Windows smoke must not hardcode update-suspension.js version');
});

test('manual update check remains wired to the normal checkForUpdates RPC', () => {
    assert.match(settingsSource, /Host\.call\('checkForUpdates'\)/);
});

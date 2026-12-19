import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';

const uiPath = new URL('../src/VoltManager/wwwroot/js/update-suspension.js', import.meta.url);
const mainWindowPath = new URL('../src/VoltManager/MainWindow.xaml.cs', import.meta.url);
const updateCoordinatorPath = new URL('../src/VoltManager/Services/UpdateCoordinator.cs', import.meta.url);
const settingsPath = new URL('../src/VoltManager/wwwroot/js/settings.js', import.meta.url);
const catalogPath = new URL('../src/VoltManager/wwwroot/js/i18n.catalogs.js', import.meta.url);

const uiSource = fs.readFileSync(uiPath, 'utf8');
const mainWindowSource = fs.readFileSync(mainWindowPath, 'utf8');
const updateCoordinatorSource = fs.readFileSync(updateCoordinatorPath, 'utf8');
const settingsSource = fs.readFileSync(settingsPath, 'utf8');
const catalogSource = fs.readFileSync(catalogPath, 'utf8');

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
    assert.match(mainWindowSource, /_app\.UpdateCoordinator\.Start\(\);\s*_ = _app\.UpdateCoordinator\.CheckNowAsync\(automatic: true\);/s);
    assert.match(updateCoordinatorSource, /UpdateSchedulePolicy\.AutomaticCheckInterval/);
});

test('the Windows smoke injects the same versioned suspension module as the main WebView', () => {
    assert.match(mainWindowSource, /LoadUpdateSuspensionUi\(core\)/);
    const asset = /s\.src='(js\/update-suspension\.js\?v=[^']+)'/;
    const mainAsset = mainWindowSource.match(asset)?.[1];
    assert.ok(mainAsset, 'main WebView must inject a versioned asset');
    const smoke = fs.readFileSync(new URL('./VoltManager.WindowsHarness/SettingsIndexSmoke.cs', import.meta.url), 'utf8');
    assert.equal(smoke.match(asset)?.[1], mainAsset);
});

test('manual update check remains wired to the normal checkForUpdates RPC', () => {
    assert.match(settingsSource, /Host\.call\('checkForUpdates'\)/);
});

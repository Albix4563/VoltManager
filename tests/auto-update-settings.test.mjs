import assert from 'node:assert/strict';
import test from 'node:test';
import { normalizeAutoUpdates } from '../src/VoltManager/wwwroot/js/core/auto-update-settings.js';

test('fills missing auto-update settings without sharing the defaults', () => {
    const first = {};
    const result = normalizeAutoUpdates(first);
    assert.equal(result, first.autoUpdates);
    assert.deepEqual(result, {
        enabled: true, silentInstallEnabled: true, updateChannel: 'stable',
        intervalMinutes: 30, snoozedUntilUtc: null, skippedVersion: null,
    });
    result.updateChannel = 'dev';
    assert.equal(normalizeAutoUpdates({}).updateChannel, 'stable');
});

test('repairs invalid fields and keeps valid choices', () => {
    const repaired = normalizeAutoUpdates({ autoUpdates: { intervalMinutes: 1, updateChannel: 'x', previewChannel: true } });
    assert.equal(repaired.silentInstallEnabled, true);
    assert.equal(repaired.intervalMinutes, 30);
    assert.equal(repaired.updateChannel, 'preview');

    const chosen = { enabled: false, silentInstallEnabled: false, updateChannel: 'dev', intervalMinutes: 15 };
    assert.deepEqual(normalizeAutoUpdates({ autoUpdates: { ...chosen } }), chosen);
});

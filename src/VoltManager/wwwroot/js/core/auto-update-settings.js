/**
 * Defaults and repair of settings.autoUpdates, shared by every view that edits it.
 * Mirrors AutoUpdateSettings on the host.
 */
const DEFAULTS = {
    enabled: true,
    silentInstallEnabled: true,
    updateChannel: 'stable',
    intervalMinutes: 30,
    snoozedUntilUtc: null,
    skippedVersion: null,
};
const MIN_INTERVAL_MINUTES = 5;
const CHANNELS = ['stable', 'preview', 'dev'];

/** Repairs settings.autoUpdates in place: callers edit the live settings object. */
export function normalizeAutoUpdates(settings) {
    const autoUpdates = settings.autoUpdates || (settings.autoUpdates = { ...DEFAULTS });
    if (typeof autoUpdates.silentInstallEnabled !== 'boolean') autoUpdates.silentInstallEnabled = DEFAULTS.silentInstallEnabled;
    if (!Number.isFinite(autoUpdates.intervalMinutes) || autoUpdates.intervalMinutes < MIN_INTERVAL_MINUTES) {
        autoUpdates.intervalMinutes = DEFAULTS.intervalMinutes;
    }
    if (!CHANNELS.includes(autoUpdates.updateChannel)) {
        autoUpdates.updateChannel = autoUpdates.previewChannel ? 'preview' : DEFAULTS.updateChannel;
    }
    return autoUpdates;
}

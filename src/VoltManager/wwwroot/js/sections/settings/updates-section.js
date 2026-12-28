/**
 * Updates section controls: manual update check, auto-update toggles,
 * channel selector with risk confirmation, and post-update toast.
 */
(function () {
    if (!window.Host || !Host.available || !window.VoltSettingsCore || !window.VoltSettingsUpdatesModal) return;

    const { lt, tr, esc, setStatus, setToggle, normalizeUpdateInfo, formatVersion, showRiskConfirm } = window.VoltSettingsCore;
    const modal = window.VoltSettingsUpdatesModal;
    const btnCheck = document.getElementById('btn-check-updates');
    const btnDownloadLabel = document.getElementById('btn-download-label');
    let autoUpdatesWired = false;

    function normalizeAutoUpdates(settings) {
        if (!settings.autoUpdates) {
            settings.autoUpdates = { enabled: true, silentInstallEnabled: true, updateChannel: 'stable', intervalMinutes: 30, snoozedUntilUtc: null, skippedVersion: null };
        }
        if (typeof settings.autoUpdates.silentInstallEnabled !== 'boolean') settings.autoUpdates.silentInstallEnabled = true;
        if (!Number.isFinite(settings.autoUpdates.intervalMinutes) || settings.autoUpdates.intervalMinutes < 5) settings.autoUpdates.intervalMinutes = 30;
        if (!['stable', 'preview', 'dev'].includes(settings.autoUpdates.updateChannel)) {
            settings.autoUpdates.updateChannel = settings.autoUpdates.previewChannel ? 'preview' : 'stable';
        }
        return settings.autoUpdates;
    }

    function refreshLabels() {
        const title = document.getElementById('pref-auto-updates-title');
        const sub = document.getElementById('pref-auto-updates-sub');
        const silentTitle = document.getElementById('pref-silent-auto-updates-title');
        const silentSub = document.getElementById('pref-silent-auto-updates-sub');
        if (title) title.textContent = lt('autoUpdates');
        if (sub) sub.textContent = lt('autoUpdatesSub');
        if (silentTitle) silentTitle.textContent = lt('silentAutoUpdates');
        if (silentSub) silentSub.textContent = lt('silentAutoUpdatesSub');
    }

    function syncAutoUpdateToggles(autoUpdates) {
        const auto = document.getElementById('toggle-auto-updates');
        const silent = document.getElementById('toggle-silent-auto-updates');
        const enabled = autoUpdates.enabled !== false;
        setToggle(auto, enabled);
        setToggle(silent, autoUpdates.silentInstallEnabled !== false);
        if (auto) auto.disabled = false;
        if (silent) silent.disabled = !enabled;
        const row = document.getElementById('pref-silent-auto-updates');
        row?.classList.toggle('opacity-50', !enabled);
        row?.classList.toggle('pointer-events-none', !enabled);
    }

    function setChannelUi(channel) {
        const select = document.getElementById('update-channel-select');
        if (select) select.value = channel;
        const badgeText = document.getElementById('update-channel-badge-text');
        if (badgeText) {
            if (channel === 'dev') badgeText.textContent = lt('channelBadgeDev');
            else if (channel === 'preview') badgeText.textContent = lt('channelBadgePreview');
            else badgeText.textContent = lt('channelBadgeStable');
        }
        const riskNote = document.getElementById('update-channel-risk-note');
        if (riskNote) {
            if (channel === 'dev') {
                riskNote.textContent = lt('channelWarnDevBody');
                riskNote.classList.remove('hidden');
            } else if (channel === 'preview') {
                riskNote.textContent = lt('channelWarnPreviewBody');
                riskNote.classList.remove('hidden');
            } else {
                riskNote.textContent = '';
                riskNote.classList.add('hidden');
            }
        }
    }

    function showChannelRiskConfirm(channel) {
        return showRiskConfirm({
            title: channel === 'dev' ? lt('channelWarnDevTitle') : lt('channelWarnPreviewTitle'),
            body: channel === 'dev' ? lt('channelWarnDevBody') : lt('channelWarnPreviewBody'),
            confirm: lt('channelWarnConfirm'),
            cancel: lt('channelWarnCancel'),
        });
    }

    async function applyUpdateChannel(channel, previousChannel) {
        if (!window.__voltSettings) return;
        const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
        setChannelUi(channel);
        normalizeAutoUpdates(settings).updateChannel = channel;
        try {
            await Host.call('setUpdateChannel', { channel });
        } catch (error) {
            setChannelUi(previousChannel);
            normalizeAutoUpdates(settings).updateChannel = previousChannel;
            setStatus(tr('msg_err', lt('err')) + error.message, true);
        }
    }

    function wireAutoUpdateUi() {
        if (autoUpdatesWired) return;
        document.addEventListener('click', async (e) => {
            let pref = e.target.closest('#pref-auto-updates');
            if (pref && window.__voltSettings) {
                const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
                const toggle = document.getElementById('toggle-auto-updates');
                if (!toggle || toggle.disabled) return;
                const enable = toggle.dataset.on !== 'true';
                const autoUpdates = normalizeAutoUpdates(settings);
                autoUpdates.enabled = enable;
                syncAutoUpdateToggles(autoUpdates);
                try {
                    const result = await Host.call('setAutoUpdateChecks', { enabled: enable });
                    if (result?.autoUpdates && autoUpdates.enabled === enable) {
                        autoUpdates.snoozedUntilUtc = result.autoUpdates.snoozedUntilUtc || null;
                    }
                } catch {
                    autoUpdates.enabled = !enable;
                }
                syncAutoUpdateToggles(normalizeAutoUpdates(settings));
                return;
            }

            pref = e.target.closest('#pref-silent-auto-updates');
            if (pref && window.__voltSettings) {
                const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
                const autoUpdates = normalizeAutoUpdates(settings);
                if (autoUpdates.enabled === false) return;
                const toggle = document.getElementById('toggle-silent-auto-updates');
                if (!toggle || toggle.disabled) return;
                const enable = toggle.dataset.on !== 'true';
                setToggle(toggle, enable);
                autoUpdates.silentInstallEnabled = enable;
                try {
                    await Host.call('setSilentAutoUpdates', { enabled: enable });
                } catch {
                    autoUpdates.silentInstallEnabled = !enable;
                    setToggle(toggle, !enable);
                }
                syncAutoUpdateToggles(autoUpdates);
            }
        });

        const channelSelect = document.getElementById('update-channel-select');
        if (channelSelect) {
            let pending = false;
            channelSelect.addEventListener('change', async () => {
                if (!window.__voltSettings) return;
                const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
                const channel = channelSelect.value;
                const prev = normalizeAutoUpdates(settings).updateChannel;

                // Revert UI immediately; apply only after warning acceptance (if needed).
                channelSelect.value = prev;

                if (pending || channel === prev) return;
                pending = true;
                try {
                    if (channel === 'preview' || channel === 'dev') {
                        const accepted = await showChannelRiskConfirm(channel);
                        channelSelect.focus({ preventScroll: true });
                        if (!accepted) return;
                    }
                    await applyUpdateChannel(channel, prev);
                } finally {
                    pending = false;
                }
            });
        }
        autoUpdatesWired = true;
    }

    function showUpdatedToast(ver) {
        if (document.getElementById('updated-toast')) return;
        const toast = document.createElement('div');
        toast.id = 'updated-toast';
        toast.innerHTML =
            '<span class="material-symbols-outlined toast-icon">new_releases</span>' +
            '<span class="updated-toast-content">' +
            '  <strong class="toast-title">' + esc(lt('updatedToastTitle')) + (ver ? ' v' + esc(ver) : '') + '</strong>' +
            '  <span class="toast-body">' + esc(lt('updatedToastBody')) + '</span>' +
            '  <button id="updated-toast-changelog" type="button">' + esc(lt('updatedToastCta')) + '</button>' +
            '</span>' +
            '<button id="updated-toast-close" type="button">x</button>';
        document.body.appendChild(toast);
        document.getElementById('updated-toast-close')?.addEventListener('click', () => toast.remove());
        document.getElementById('updated-toast-changelog')?.addEventListener('click', () => {
            if (window.VoltUiReorg?.ready) window.VoltUiReorg.activateView('changelog', true);
            else location.hash = 'changelog';
            toast.remove();
        });
        setTimeout(() => { if (toast.parentElement) toast.remove(); }, 12000);
    }

    btnCheck?.addEventListener('click', async () => {
        btnCheck.disabled = true;
        const icon = btnCheck.querySelector('.material-symbols-outlined');
        if (icon) {
            icon.classList.add('spinning');
            icon.textContent = 'progress_activity';
        }
        setStatus(tr('msg_check_update', lt('check')), false);
        try {
            const info = normalizeUpdateInfo(await Host.call('checkForUpdates'));
            modal.setUpdateInfo(info);
            if (info.status === 'ok') {
                setStatus(info.message, false);
                if (info.updateAvailable && info.downloadUrl) {
                    modal.setDownloadUrl(info.downloadUrl);
                    modal.setDownloadButtonVisible(true);
                    if (btnDownloadLabel) btnDownloadLabel.textContent = tr('msg_dl_install', lt('dlInstall')) + formatVersion(info.latestVersion);
                } else {
                    modal.setDownloadUrl(null);
                    modal.setDownloadButtonVisible(false);
                }
            } else {
                setStatus(info.message || tr('msg_check_err', lt('checkErr')), true);
                modal.setDownloadUrl(null);
                modal.setDownloadButtonVisible(false);
            }
        } catch (err) {
            setStatus(tr('msg_err', lt('err')) + err.message, true);
        } finally {
            btnCheck.disabled = false;
            if (icon) {
                icon.classList.remove('spinning');
                icon.textContent = 'download';
            }
        }
    });

    Host.on('updateAvailable', (info) => {
        info = normalizeUpdateInfo(info);
        if (!info || !info.downloadUrl) return;
        modal.setUpdateInfo(info);
        modal.setDownloadUrl(info.downloadUrl);
        modal.openUpdateModalAfterWelcome(info);
    });

    Host.on('appUpdated', (data) => showUpdatedToast((data && data.version) ? data.version : ''));

    function syncFromSettings(settings) {
        refreshLabels();
        const autoUpdates = normalizeAutoUpdates(settings);
        syncAutoUpdateToggles(autoUpdates);
        setChannelUi(autoUpdates.updateChannel);
        const channelSelect = document.getElementById('update-channel-select');
        if (channelSelect) channelSelect.disabled = false;
        wireAutoUpdateUi();
    }

    refreshLabels();
    window.VoltSettingsCore.syncAutoUpdateToggles = syncAutoUpdateToggles;
    window.VoltSettingsUpdates = { normalizeAutoUpdates, refreshLabels, syncAutoUpdateToggles, setChannelUi, wireAutoUpdateUi, syncFromSettings };
})();

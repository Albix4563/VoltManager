/**
 * Update modal UI, download/install handoff, snooze/skip actions, and welcome-queued handoff.
 */
(function () {
    if (!window.Host || !Host.available || !window.VoltSettingsCore) return;

    const { lt, tr, esc, setStatus, normalizeUpdateInfo, formatVersion, normalizeVersion } = window.VoltSettingsCore;
    const btnDownload = document.getElementById('btn-download-update');
    const btnDownloadLabel = document.getElementById('btn-download-label');

    const UPDATE_DOWNLOAD_RPC_TIMEOUT_MS = 30 * 60 * 1000;
    const UPDATE_INSTALL_HANDOFF_TIMEOUT_MS = 60 * 1000;

    let downloadUrl = null;
    let updateInfo = null;
    let modalActionsMounted = false;
    let pendingWelcomeUpdateInfo = null;
    let installHandoffTimer = 0;

    function setDownloadButtonVisible(visible) {
        if (!btnDownload) return;
        btnDownload.classList.toggle('hidden', !visible);
        btnDownload.classList.toggle('flex', visible);
    }

    function applyUpdateModalLayout() {
        const modal = document.getElementById('update-modal');
        const notesEl = document.getElementById('upd-modal-notes');
        const dismiss = document.getElementById('upd-modal-btn-dismiss');
        const footer = dismiss?.parentElement;
        const versionsRow = document.getElementById('upd-modal-cur-ver')?.closest('.px-6');
        const header = dismiss?.closest('#update-modal')?.firstElementChild;
        if (modal) modal.classList.add('update-modal-shell');
        if (header) header.classList.add('update-modal-header');
        if (versionsRow) {
            versionsRow.classList.add('update-modal-versions');
            Array.from(versionsRow.children).forEach(child => {
                if (child.id !== 'upd-modal-cur-ver' && child.id !== 'upd-modal-new-ver' && child.tagName !== 'SPAN')
                    child.classList.add('update-modal-version-card');
            });
        }
        if (notesEl) notesEl.classList.add('update-modal-notes');
        if (!footer) return;
        footer.classList.add('update-modal-footer');
        if (!document.getElementById('upd-modal-actions')) {
            const actions = document.createElement('div');
            actions.id = 'upd-modal-actions';
            actions.className = 'update-modal-actions';
            ['upd-modal-btn-skip', 'upd-modal-btn-dismiss', 'upd-modal-btn-install'].forEach(id => {
                const button = document.getElementById(id);
                if (button) actions.appendChild(button);
            });
            footer.appendChild(actions);
        }
    }

    function refreshLabels() {
        const map = {
            'upd-modal-snooze-label': lt('snoozeFor'), 'upd-modal-btn-snooze': lt('snooze'),
            'upd-modal-btn-skip': lt('skip'), 'upd-modal-snooze-15': lt('min15'),
            'upd-modal-snooze-30': lt('min30'), 'upd-modal-snooze-60': lt('hour1'), 'upd-modal-snooze-120': lt('hours2'),
        };
        Object.entries(map).forEach(([id, text]) => { const el = document.getElementById(id); if (el) el.textContent = text; });
    }

    function mountUpdateModalActions() {
        if (modalActionsMounted) { applyUpdateModalLayout(); return; }
        const dismiss = document.getElementById('upd-modal-btn-dismiss');
        const footer = dismiss?.parentElement;
        if (!footer) return;
        footer.insertAdjacentHTML('afterbegin',
            '<div id="upd-modal-snooze-wrap"><span class="text-label-md text-on-surface-variant" id="upd-modal-snooze-label"></span>' +
            '<select id="upd-modal-snooze-minutes" class="bg-surface-container-low/50 text-secondary-container font-medium border border-white/10 rounded-lg py-2 px-3 text-label-md focus:outline-none focus:border-secondary-container">' +
            '<option value="15" id="upd-modal-snooze-15"></option><option value="30" selected id="upd-modal-snooze-30"></option>' +
            '<option value="60" id="upd-modal-snooze-60"></option><option value="120" id="upd-modal-snooze-120"></option></select>' +
            '<button id="upd-modal-btn-snooze" class="btn-ghost rounded-lg py-2.5 px-4 text-label-md" type="button"></button></div>');
        dismiss.insertAdjacentHTML('beforebegin',
            '<button id="upd-modal-btn-skip" class="btn-ghost rounded-lg py-2.5 px-4 text-label-md" type="button"></button>');
        document.getElementById('upd-modal-btn-snooze')?.addEventListener('click', snoozeUpdateFromModal);
        document.getElementById('upd-modal-btn-skip')?.addEventListener('click', skipUpdateFromModal);
        modalActionsMounted = true;
        applyUpdateModalLayout();
        refreshLabels();
    }

    function setModalActionsDisabled(disabled) {
        ['upd-modal-btn-install', 'upd-modal-btn-dismiss', 'upd-modal-btn-snooze', 'upd-modal-btn-skip', 'upd-modal-snooze-minutes']
            .forEach(id => { const el = document.getElementById(id); if (el) el.disabled = disabled; });
    }

    function openUpdateModal(info) {
        info = normalizeUpdateInfo(info);
        updateInfo = info;
        downloadUrl = info && info.downloadUrl ? info.downloadUrl : downloadUrl;
        const overlay = document.getElementById('update-modal-overlay');
        if (!overlay) return;
        mountUpdateModalActions();
        applyUpdateModalLayout();
        refreshLabels();

        const curBadge = document.getElementById('upd-modal-cur-ver');
        const newBadge = document.getElementById('upd-modal-new-ver');
        const notesEl = document.getElementById('upd-modal-notes');
        const progWrap = document.getElementById('upd-modal-progress-wrap');
        const progBar = document.getElementById('upd-modal-bar');
        const progLabel = document.getElementById('upd-modal-prog-label');
        const stateMsg = document.getElementById('upd-modal-state-msg');
        const btnInstall = document.getElementById('upd-modal-btn-install');
        const btnDismiss = document.getElementById('upd-modal-btn-dismiss');

        if (curBadge) curBadge.textContent = formatVersion(info.currentVersion);
        if (newBadge) {
            newBadge.textContent = formatVersion(info.latestVersion);
            const isBeta = /-?beta/i.test(String(info.latestVersion || ''));
            const isAlpha = /-?alpha/i.test(String(info.latestVersion || ''));
            let betaTag = document.getElementById('upd-modal-beta-tag');
            if (isBeta || isAlpha) {
                if (!betaTag) {
                    betaTag = document.createElement('span');
                    betaTag.id = 'upd-modal-beta-tag';
                    newBadge.parentElement?.appendChild(betaTag);
                }
                betaTag.textContent = isAlpha ? 'ALPHA' : 'BETA';
                betaTag.className = 'upd-channel-tag ' + (isAlpha ? 'upd-channel-tag--alpha' : 'upd-channel-tag--beta');
            } else if (betaTag) {
                betaTag.remove();
            }
        }
        if (progWrap) progWrap.classList.add('hidden');
        if (progBar) progBar.style.width = '0%';
        if (progLabel) progLabel.textContent = '0%';
        if (stateMsg) stateMsg.classList.add('hidden');
        if (btnInstall) {
            btnInstall.disabled = false;
            btnInstall.innerHTML = '<span class="material-symbols-outlined text-[16px]">download</span>' + esc(tr('upd_modal_btn_install', lt('install')));
        }
        if (btnDismiss) btnDismiss.textContent = tr('upd_modal_btn_later', lt('later'));
        setModalActionsDisabled(false);

        if (notesEl) {
            let html = '';
            if (info && info.releaseNotes) {
                html += '<div class="update-modal-release-notes text-body-sm text-on-surface-variant whitespace-pre-line leading-relaxed">' + esc(info.releaseNotes) + '</div>';
            }
            if (info && info.commits && info.commits.length) {
                html += '<ul class="mt-3 space-y-1 text-label-md text-on-surface-variant list-disc pl-4">';
                info.commits.slice(0, 8).forEach(c => {
                    html += '<li><span class="text-secondary-fixed-dim font-mono">' + esc(c.sha) + '</span> ' + esc(c.message) + '</li>';
                });
                html += '</ul>';
            }
            notesEl.innerHTML = html || '<p class="text-label-md text-on-surface-variant opacity-60">' + esc(tr('msg_no_info', lt('noInfo'))) + '</p>';
        }

        overlay.classList.remove('hidden');
        overlay.classList.add('flex');
    }

    function isWelcomeOpen() {
        if (window.__welcome && typeof window.__welcome.isOpen === 'function')
            return window.__welcome.isOpen();
        const overlay = document.getElementById('welcome-overlay');
        return !!overlay && !overlay.classList.contains('hidden');
    }

    function openUpdateModalAfterWelcome(info) {
        if (isWelcomeOpen()) {
            pendingWelcomeUpdateInfo = normalizeUpdateInfo(info);
            return;
        }
        openUpdateModal(info);
    }

    function flushQueuedWelcomeUpdate() {
        if (!pendingWelcomeUpdateInfo || isWelcomeOpen()) return;
        const info = pendingWelcomeUpdateInfo;
        pendingWelcomeUpdateInfo = null;
        openUpdateModal(info);
    }

    function closeUpdateModal() {
        const overlay = document.getElementById('update-modal-overlay');
        if (!overlay) return;
        overlay.classList.add('hidden');
        overlay.classList.remove('flex');
    }

    function showUpdateModalError(stateMsg, msg) {
        if (stateMsg) {
            stateMsg.textContent = msg;
            stateMsg.classList.remove('hidden');
        }
        setStatus(msg, true);
    }

    async function snoozeUpdateFromModal() {
        const select = document.getElementById('upd-modal-snooze-minutes');
        const minutes = parseInt(select?.value || '30', 10) || 30;
        setModalActionsDisabled(true);
        try {
            await Host.call('snoozeUpdate', { minutes });
            closeUpdateModal();
            setStatus(lt('snoozed'), false);
        } catch (err) {
            setStatus(tr('msg_err', lt('err')) + err.message, true);
            setModalActionsDisabled(false);
        }
    }

    async function skipUpdateFromModal() {
        const version = normalizeVersion(updateInfo && updateInfo.latestVersion);
        if (!version) return;
        setModalActionsDisabled(true);
        try {
            await Host.call('skipUpdateVersion', { version });
            downloadUrl = null;
            setDownloadButtonVisible(false);
            closeUpdateModal();
            setStatus(lt('skipped'), false);
        } catch (err) {
            setStatus(tr('msg_err', lt('err')) + err.message, true);
            setModalActionsDisabled(false);
        }
    }

    async function doDownloadAndInstall() {
        if (!downloadUrl) return;
        clearTimeout(installHandoffTimer);
        const progWrap = document.getElementById('upd-modal-progress-wrap');
        const progBar = document.getElementById('upd-modal-bar');
        const progLabel = document.getElementById('upd-modal-prog-label');
        const stateMsg = document.getElementById('upd-modal-state-msg');

        if (progWrap) progWrap.classList.remove('hidden');
        setModalActionsDisabled(true);
        if (progLabel) progLabel.textContent = tr('msg_dl_prog', lt('dlProg')) + '0%';
        if (stateMsg) stateMsg.classList.add('hidden');

        try {
            // The RPC spans the whole download: the host enforces its own inactivity
            // timeout, so the generic 120s bridge timeout must not cut slow links.
            const result = await Host.call('downloadUpdate', { url: downloadUrl }, { timeoutMs: UPDATE_DOWNLOAD_RPC_TIMEOUT_MS });
            if (result && result.deferred) {
                setModalActionsDisabled(false);
                if (progWrap) progWrap.classList.add('hidden');
                const msg = result.message || lt('deferredGame');
                if (stateMsg) {
                    stateMsg.textContent = msg;
                    stateMsg.classList.remove('hidden');
                }
                setStatus(msg, false);
                return;
            }
            if (stateMsg) {
                stateMsg.textContent = tr('upd_modal_installing', lt('installing'));
                stateMsg.classList.remove('hidden');
            }
            if (progBar) progBar.style.width = '100%';
            // A successful install closes this app; if we are still alive the
            // installer never took over, so surface it instead of sitting at 100%.
            installHandoffTimer = setTimeout(() => {
                setModalActionsDisabled(false);
                showUpdateModalError(stateMsg, lt('installStuck'));
            }, UPDATE_INSTALL_HANDOFF_TIMEOUT_MS);
        } catch (err) {
            setModalActionsDisabled(false);
            if (progWrap) progWrap.classList.add('hidden');
            showUpdateModalError(stateMsg, tr('msg_dl_fail', lt('dlFail')) + err.message);
        }
    }

    function wireUpdateModal() {
        const btnInstall = document.getElementById('upd-modal-btn-install');
        const btnDismiss = document.getElementById('upd-modal-btn-dismiss');
        const btnClose = document.getElementById('upd-modal-btn-close');
        if (btnInstall) btnInstall.addEventListener('click', doDownloadAndInstall);
        if (btnDismiss) btnDismiss.addEventListener('click', closeUpdateModal);
        if (btnClose) btnClose.addEventListener('click', closeUpdateModal);
        mountUpdateModalActions();
    }

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', wireUpdateModal, { once: true });
    else wireUpdateModal();

    Host.on('updateDownloadProgress', (data) => {
        const pct = Math.max(0, Math.min(100, Number(data && data.pct) || 0));
        const progBar = document.getElementById('upd-modal-bar');
        const progLabel = document.getElementById('upd-modal-prog-label');
        if (progBar) progBar.style.width = pct + '%';
        if (progLabel) progLabel.textContent = tr('msg_dl_prog', lt('dlProg')) + pct + '%';
        if (btnDownloadLabel) btnDownloadLabel.textContent = tr('msg_dl_prog', lt('dlProg')) + pct + '%';
    });

    btnDownload?.addEventListener('click', () => {
        if (!downloadUrl) return;
        openUpdateModalAfterWelcome(updateInfo || { downloadUrl });
    });

    document.addEventListener('welcomeclosed', flushQueuedWelcomeUpdate);

    window.VoltSettingsUpdatesModal = {
        setDownloadUrl: url => { downloadUrl = url; },
        getDownloadUrl: () => downloadUrl,
        setUpdateInfo: info => { updateInfo = info; },
        getUpdateInfo: () => updateInfo,
        setDownloadButtonVisible,
        openUpdateModal,
        openUpdateModalAfterWelcome,
        closeUpdateModal,
        refreshLabels,
    };
})();

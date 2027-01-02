/**
 * Update modal UI, download/install handoff, snooze/skip actions, and welcome-queued handoff.
 */
import { Host, publicErrorText } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { createModalFocus } from '../../core/overlays/modal-focus.js';
import { isWelcomeOpen } from '../../core/overlays/welcome.js';
import { lt, tr, esc, setStatus, normalizeUpdateInfo, formatVersion, normalizeVersion } from './core.js';

const UPDATE_DOWNLOAD_RPC_TIMEOUT_MS = 30 * 60 * 1000;
const UPDATE_INSTALL_HANDOFF_TIMEOUT_MS = 60 * 1000;

let btnDownload = null;
let btnDownloadLabel = null;
let downloadUrl = null;
let updateInfo = null;
let modalActionsMounted = false;
let pendingWelcomeUpdateInfo = null;
let installHandoffTimer = 0;
let modalFocus = null;
let modalBusy = false;
let modalRelease = null;
let modalNotice = null;

function dialogFor(overlay) {
    return modalFocus ??= createModalFocus(overlay, {
        initialFocus: () => document.getElementById('update-modal-title'),
        onEscape: closeUpdateModal,
    });
}

export function setDownloadUrl(url) {
    downloadUrl = url;
}

export function getDownloadUrl() {
    return downloadUrl;
}

export function setUpdateInfo(info) {
    updateInfo = info;
    refreshDownloadLabels();
}

export function getUpdateInfo() {
    return updateInfo;
}

export function setDownloadButtonVisible(visible) {
    if (!btnDownload) return;
    btnDownload.classList.toggle('hidden', !visible);
    btnDownload.classList.toggle('flex', visible);
}

function manualAction(kind) {
    if (kind === 'portableZip') return 'upd_modal_btn_zip';
    if (kind === 'manualInstaller') return 'upd_modal_btn_setup';
    if (kind === 'releasePage') return 'upd_modal_btn_release';
    return null;
}

function openOfficialRelease(url) {
    try {
        const uri = new URL(url);
        if (uri.origin === 'https://github.com' && !uri.username && !uri.password &&
            uri.pathname.startsWith('/Albix4563/VoltManager/releases/'))
            window.open(uri.href, '_blank', 'noopener,noreferrer');
    } catch { /* Invalid metadata is not an external navigation. */ }
}

function refreshDownloadLabels() {
    const rowAction = manualAction(updateInfo?.downloadKind);
    if (btnDownloadLabel && !modalBusy) btnDownloadLabel.textContent = rowAction
        ? tr(rowAction, lt(rowAction)) + (updateInfo?.latestVersion ? ' ' + formatVersion(updateInfo.latestVersion) : '')
        : updateInfo?.latestVersion ? tr('msg_dl_install', lt('dlInstall')) + formatVersion(updateInfo.latestVersion) : tr('set_btn_download', lt('dlInstall'));
    const button = document.getElementById('upd-modal-btn-install');
    if (!button) return;
    const manual = manualAction(modalRelease?.downloadKind);
    const label = manual ? tr(manual, lt(manual)) : tr('upd_modal_btn_install', lt('install'));
    button.innerHTML = '<span class="material-symbols-outlined text-[16px]">download</span>' + esc(label);
    button.hidden = !modalRelease?.downloadUrl;
    button.classList.toggle('hidden', button.hidden);
    button.classList.toggle('flex', !button.hidden);
    button.disabled = modalBusy || button.hidden;
}

export function refreshLabels() {
    document.getElementById('upd-modal-notes')?.setAttribute('aria-label',
        I18n.feature('uiReorganization', 'changelog_panel', undefined, 'Changelog'));
    const map = {
        'upd-modal-snooze-label': lt('snoozeFor'), 'upd-modal-btn-snooze': lt('snooze'),
        'upd-modal-btn-skip': lt('skip'), 'upd-modal-snooze-15': lt('min15'),
        'upd-modal-snooze-30': lt('min30'), 'upd-modal-snooze-60': lt('hour1'), 'upd-modal-snooze-120': lt('hours2'),
    };
    Object.entries(map).forEach(([id, text]) => { const el = document.getElementById(id); if (el) el.textContent = text; });
    refreshDownloadLabels();
    renderModalNotice();
}

function mountUpdateModalActions() {
    if (modalActionsMounted) return;
    const dismiss = document.getElementById('upd-modal-btn-dismiss');
    const footer = dismiss?.closest('.update-modal-footer');
    if (!footer) return;
    footer.insertAdjacentHTML('afterbegin',
        '<div id="upd-modal-snooze-wrap"><span class="text-label-md text-on-surface-variant" id="upd-modal-snooze-label"></span>' +
        '<select id="upd-modal-snooze-minutes" aria-labelledby="upd-modal-snooze-label" class="bg-surface-container-low/50 text-secondary-container font-medium border border-white/10 rounded-lg py-2 px-3 text-label-md focus:outline-none focus:border-secondary-container">' +
        '<option value="15" id="upd-modal-snooze-15"></option><option value="30" selected id="upd-modal-snooze-30"></option>' +
        '<option value="60" id="upd-modal-snooze-60"></option><option value="120" id="upd-modal-snooze-120"></option></select>' +
        '<button id="upd-modal-btn-snooze" class="btn-ghost rounded-lg py-2.5 px-4 text-label-md" type="button"></button></div>');
    dismiss.insertAdjacentHTML('beforebegin',
        '<button id="upd-modal-btn-skip" class="btn-ghost rounded-lg py-2.5 px-4 text-label-md" type="button"></button>');
    document.getElementById('upd-modal-btn-snooze')?.addEventListener('click', snoozeUpdateFromModal);
    document.getElementById('upd-modal-btn-skip')?.addEventListener('click', skipUpdateFromModal);
    modalActionsMounted = true;
    refreshLabels();
}

function setModalActionsDisabled(disabled) {
    modalBusy = disabled;
    ['upd-modal-btn-install', 'upd-modal-btn-dismiss', 'upd-modal-btn-snooze', 'upd-modal-btn-skip', 'upd-modal-snooze-minutes']
        .forEach(id => { const el = document.getElementById(id); if (el) el.disabled = disabled || (id === 'upd-modal-btn-install' && el.hidden); });
    if (disabled) modalFocus?.focus(document.getElementById('upd-modal-btn-close'));
}

export function openUpdateModal(info) {
    info = normalizeUpdateInfo(info);
    updateInfo = info;
    if (Object.hasOwn(info, 'downloadUrl')) downloadUrl = info.downloadUrl;
    const overlay = document.getElementById('update-modal-overlay');
    if (!overlay) return;
    const dialog = dialogFor(overlay);
    if (modalBusy) {
        // Closing the window within the page doesn't cancel the active update.
        // Reopening must keep that release, its progress and its disabled actions.
        dialog.open();
        return;
    }
    const opening = overlay.classList.contains('hidden');
    modalRelease = { ...info, downloadUrl: info?.downloadUrl || downloadUrl };
    mountUpdateModalActions();
    refreshLabels();

    const curBadge = document.getElementById('upd-modal-cur-ver');
    const newBadge = document.getElementById('upd-modal-new-ver');
    const notesEl = document.getElementById('upd-modal-notes');
    const progWrap = document.getElementById('upd-modal-progress-wrap');
    const progBar = document.getElementById('upd-modal-bar');
    const progLabel = document.getElementById('upd-modal-prog-label');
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
    setModalNotice(null);
    if (btnInstall) refreshDownloadLabels();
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
        notesEl.innerHTML = html || '<p class="text-label-md text-on-surface-variant">' + esc(tr('msg_no_info', lt('noInfo'))) + '</p>';
    }

    if (opening && notesEl) notesEl.scrollTop = 0;
    dialog.open();
}

export function openUpdateModalAfterWelcome(info) {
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

export function closeUpdateModal() {
    modalFocus?.close();
}

function renderModalNotice() {
    const node = document.getElementById('upd-modal-state-msg');
    if (!node) return;
    node.textContent = modalNotice?.() || '';
    node.classList.toggle('hidden', !modalNotice);
}

function setModalNotice(copy, statusError = null) {
    modalNotice = copy;
    renderModalNotice();
    if (statusError !== null) setStatus(copy, statusError);
}

async function snoozeUpdateFromModal() {
    if (modalBusy) return;
    const select = document.getElementById('upd-modal-snooze-minutes');
    const minutes = parseInt(select?.value || '30', 10) || 30;
    setModalActionsDisabled(true);
    setModalNotice(null);
    try {
        await Host.call('snoozeUpdate', { minutes });
        modalBusy = false;
        closeUpdateModal();
        setStatus(() => lt('snoozed'), false);
    } catch (err) {
        setModalNotice(() => publicErrorText(err), true);
        setModalActionsDisabled(false);
    }
}

async function skipUpdateFromModal() {
    if (modalBusy) return;
    const version = normalizeVersion(modalRelease?.latestVersion);
    if (!version) return;
    setModalActionsDisabled(true);
    setModalNotice(null);
    try {
        await Host.call('skipUpdateVersion', { version });
        if (normalizeVersion(updateInfo?.latestVersion) === version) {
            downloadUrl = null;
            setDownloadButtonVisible(false);
        }
        modalBusy = false;
        closeUpdateModal();
        setStatus(() => lt('skipped'), false);
    } catch (err) {
        setModalNotice(() => publicErrorText(err), true);
        setModalActionsDisabled(false);
    }
}

async function doDownloadAndInstall() {
    const url = modalRelease?.downloadUrl;
    if (modalBusy || !url) return;
    if (manualAction(modalRelease.downloadKind)) { openOfficialRelease(url); return; }
    if (modalRelease.downloadKind && modalRelease.downloadKind !== 'inApp') return;
    clearTimeout(installHandoffTimer);
    const progWrap = document.getElementById('upd-modal-progress-wrap');
    const progBar = document.getElementById('upd-modal-bar');
    const progLabel = document.getElementById('upd-modal-prog-label');

    if (progWrap) progWrap.classList.remove('hidden');
    setModalActionsDisabled(true);
    if (progLabel) progLabel.textContent = tr('msg_dl_prog', lt('dlProg')) + '0%';
    setModalNotice(null);

    try {
        // The RPC spans the whole download: the host enforces its own inactivity
        // timeout, so the generic 120s bridge timeout must not cut slow links.
        const result = await Host.call('downloadUpdate', { url }, { timeoutMs: UPDATE_DOWNLOAD_RPC_TIMEOUT_MS });
        if (result?.manual === true && result.url === url && result.downloadKind === 'manualInstaller') {
            modalRelease = { ...modalRelease, downloadKind: result.downloadKind };
            if (updateInfo?.downloadUrl === url) updateInfo = { ...updateInfo, downloadKind: result.downloadKind };
            if (progWrap) progWrap.classList.add('hidden');
            setModalActionsDisabled(false);
            refreshDownloadLabels();
            setModalNotice(() => I18n.t('upd_modal_setup_notice'));
            return;
        }
        if (result?.deferred === true) {
            setModalActionsDisabled(false);
            if (progWrap) progWrap.classList.add('hidden');
            const heavyAppActive = result.reason === 'heavyAppActive';
            const apps = Array.isArray(result.apps) ? result.apps.join(', ') : '';
            setModalNotice(() => !heavyAppActive ? I18n.t('upd_status_postponed')
                : apps ? lt('deferredApps').replace('{apps}', () => apps) : lt('deferredApp'), false);
            return;
        }
        if (result?.success !== true) {
            setModalActionsDisabled(false);
            if (progWrap) progWrap.classList.add('hidden');
            setModalNotice(() => lt('installStuck'), true);
            return;
        }
        setModalNotice(() => tr('upd_modal_installing', lt('installing')));
        if (progBar) progBar.style.width = '100%';
        // A successful install closes this app; if we are still alive the
        // installer never took over, so surface it instead of sitting at 100%.
        installHandoffTimer = setTimeout(() => {
            setModalActionsDisabled(false);
            setModalNotice(() => lt('installStuck'), true);
        }, UPDATE_INSTALL_HANDOFF_TIMEOUT_MS);
    } catch (err) {
        setModalActionsDisabled(false);
        if (progWrap) progWrap.classList.add('hidden');
        setModalNotice(() => publicErrorText(err, I18n.t('upd_status_download_failed')), true);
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

export function initUpdatesModal() {
    if (!Host.available) return;

    btnDownload = document.getElementById('btn-download-update');
    btnDownloadLabel = document.getElementById('btn-download-label');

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
    document.addEventListener('langchanged', refreshLabels);
}

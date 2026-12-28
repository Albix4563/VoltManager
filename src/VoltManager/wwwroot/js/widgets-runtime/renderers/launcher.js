import { esc, translate } from '../chrome.js';

const MAX_CUSTOM_PER_CATEGORY = 10;
const LAUNCHER_ICON_RETRY_DELAYS = [300, 900, 1800, 4000, 8000, 16000];

export function createLauncherWidget(ctx) {
    const { doc, win, Host, mount, timers, type, orientation } = ctx;
    const launcherCategory = type === 'apps' ? 'apps' : 'games';
    const t = (key, fallback) => translate(win, key, fallback);

    let launcherItems = [];
    let launcherAllItems = [];
    let launcherLoaded = false;
    let launcherLoading = false;
    let launcherReloadPending = false;
    let launcherIconRetryAttempt = 0;
    let launcherIconRetryTimer = null;
    let toastTimer = null;
    let toastHideTimer = null;

    function launcherCategoryOf(item) {
        return item && item.category === 'apps' ? 'apps' : 'games';
    }

    function customCategoryCount() {
        return launcherAllItems.filter((item) => item && item.source === 'custom' && launcherCategoryOf(item) === launcherCategory).length;
    }

    function launcherDropText(full) {
        const count = Math.min(MAX_CUSTOM_PER_CATEGORY, customCategoryCount());
        const key = full ? 'widget_drop_full' : 'widget_drop_add';
        const fallback = full ? 'List full ({count}/10)' : 'Drop to add ({count}/10)';
        return t(key, fallback).replace('{count}', String(count));
    }

    function setDropOverlay(visible) {
        const overlay = doc.getElementById('launcher-drop-overlay');
        const text = doc.getElementById('launcher-drop-text');
        if (!overlay || !text) return;
        const full = customCategoryCount() >= MAX_CUSTOM_PER_CATEGORY;
        text.textContent = launcherDropText(full);
        overlay.classList.toggle('is-full', full);
        overlay.classList.toggle('is-visible', visible);
        overlay.setAttribute('aria-hidden', visible ? 'false' : 'true');
    }

    function showLauncherToast(result) {
        const toast = doc.getElementById('launcher-toast');
        if (!toast || !result) return;
        const parts = [];
        const added = Number(result.added) || 0;
        const duplicates = Number(result.duplicates) || 0;
        const rejected = Number(result.rejected) || 0;
        if (added > 0) parts.push(t('widget_drop_added', 'Added {count}').replace('{count}', String(added)));
        if (duplicates > 0) parts.push(t('widget_drop_duplicate', 'Already present: {count}').replace('{count}', String(duplicates)));
        if (rejected > 0) parts.push(t('widget_drop_rejected', 'Unsupported file: {count}').replace('{count}', String(rejected)));
        if (result.limitReached) parts.push(t('widget_drop_full', 'List full ({count}/10)').replace('{count}', String(MAX_CUSTOM_PER_CATEGORY)));
        if (!parts.length) return;
        toast.textContent = parts.join(' · ');
        toast.classList.remove('hidden');
        toast.classList.add('is-visible');
        if (toastTimer != null) timers.clearTimeout(toastTimer);
        if (toastHideTimer != null) timers.clearTimeout(toastHideTimer);
        toastTimer = timers.setTimeout(() => {
            toast.classList.remove('is-visible');
            toastHideTimer = timers.setTimeout(() => {
                toast.classList.add('hidden');
                toastHideTimer = null;
            }, 180);
        }, 2200);
    }

    function launcherIconDataUrl(item) {
        return typeof item?.iconDataUrl === 'string' && item.iconDataUrl.startsWith('data:image/png;base64,')
            ? item.iconDataUrl : '';
    }

    function launcherIcon(item) {
        const url = launcherIconDataUrl(item);
        if (url) return '<img src="' + esc(url) + '" alt="" draggable="false">';
        return '<span class="material-symbols-outlined">' + (item.source === 'custom' ? 'apps' : 'sports_esports') + '</span>';
    }

    function scheduleLauncherIconRetry() {
        if (launcherIconRetryTimer != null) {
            timers.clearTimeout(launcherIconRetryTimer);
            launcherIconRetryTimer = null;
        }
        const missingIcon = launcherItems.some((item) => item && item.available !== false && !launcherIconDataUrl(item));
        if (!missingIcon) {
            launcherIconRetryAttempt = 0;
            return;
        }
        if (launcherIconRetryAttempt >= LAUNCHER_ICON_RETRY_DELAYS.length) return;

        const delay = LAUNCHER_ICON_RETRY_DELAYS[launcherIconRetryAttempt++];
        launcherIconRetryTimer = timers.setTimeout(() => {
            launcherIconRetryTimer = null;
            void loadLaunchers();
        }, delay);
    }

    function renderLaunchers() {
        const grid = doc.getElementById('launcher-grid');
        const empty = doc.getElementById('launcher-empty');
        if (!grid || !empty) return;
        grid.innerHTML = launcherItems.map((item) => {
            const available = item.available !== false;
            const name = item.name || '';
            const label = available
                ? t('widget_launcher_launch', 'Open {name}').replace('{name}', name)
                : t('widget_launcher_missing', '{name} is no longer installed').replace('{name}', name);
            return '<button class="launcher-tile" type="button" role="listitem" data-launch-id="' + esc(item.id) + '"' +
                ' title="' + esc(label) + '" aria-label="' + esc(label) + '"' + (available ? '' : ' disabled') + '>' +
                '<span class="launcher-icon">' + launcherIcon(item) + '</span>' +
                '</button>';
        }).join('');
        const isEmpty = launcherLoaded && launcherItems.length === 0;
        grid.classList.toggle('hidden', isEmpty);
        empty.classList.toggle('hidden', !isEmpty);
    }

    async function loadLaunchers() {
        if (launcherLoading) {
            launcherReloadPending = true;
            return;
        }
        launcherLoading = true;
        try {
            const list = await Host.call('getLaunchers');
            launcherAllItems = Array.isArray(list) ? list.filter((item) => item && item.id) : [];
            launcherItems = launcherAllItems.filter((item) => !item.hidden && launcherCategoryOf(item) === launcherCategory);
        } catch {
            launcherAllItems = [];
            launcherItems = [];
        } finally {
            launcherLoading = false;
            launcherLoaded = true;
        }
        renderLaunchers();
        scheduleLauncherIconRetry();
        if (launcherReloadPending) {
            launcherReloadPending = false;
            void loadLaunchers();
        }
    }

    function flashState(btn, ok) {
        if (!btn) return;
        btn.dataset.state = ok ? 'launched' : 'error';
        timers.setTimeout(() => {
            if (btn.dataset.state !== 'launching') delete btn.dataset.state;
        }, ok ? 1400 : 2400);
    }

    async function launchTile(tile) {
        if (tile.dataset.state === 'launching') return;
        tile.dataset.state = 'launching';
        let ok = false;
        try {
            const result = await Host.call('launchApp', { id: tile.dataset.launchId });
            ok = !!(result && result.success);
            if (!ok && result && (result.error === 'unknown' || result.error === 'missing')) void loadLaunchers();
        } catch { }
        flashState(tile, ok);
    }

    function handleDropFiles(files) {
        const webview = win.chrome && win.chrome.webview;
        if (!webview || typeof webview.postMessageWithAdditionalObjects !== 'function') {
            showLauncherToast({ rejected: files.length });
            return;
        }
        webview.postMessageWithAdditionalObjects({ kind: 'launcherDropFiles' }, files);
    }

    function start() {
        const emptyKey = type === 'apps' ? 'widget_apps_empty' : 'widget_launcher_empty';
        const emptyHint = t(emptyKey, 'Drag shortcuts here to add them');
        const manageLabel = t('widget_launcher_manage', 'Manage apps');
        mount(
            '<div class="launcher-grid" id="launcher-grid" role="list"></div>' +
            '<div class="launcher-empty hidden" id="launcher-empty"' + (orientation === 'vertical' ? ' title="' + esc(emptyHint) + '"' : '') + '>' +
            '<span class="widget-muted" data-i18n="' + emptyKey + '">' + emptyHint + '</span>' +
            '<button class="widget-button launcher-empty-action" id="launcher-open" type="button" title="' + esc(manageLabel) + '" aria-label="' + esc(manageLabel) + '"><span class="material-symbols-outlined" aria-hidden="true">add</span></button>' +
            '</div>',
            { onDropFiles: handleDropFiles, onDragOverlayChange: setDropOverlay }
        );

        const launcherGrid = doc.getElementById('launcher-grid');
        launcherGrid?.addEventListener('click', (e) => {
            const tile = e.target?.closest ? e.target.closest('[data-launch-id]') : null;
            if (tile) void launchTile(tile);
        });
        launcherGrid?.addEventListener('contextmenu', async (e) => {
            const tile = e.target?.closest ? e.target.closest('[data-launch-id]') : null;
            if (!tile) return;
            const item = launcherItems.find((entry) => entry.id === tile.dataset.launchId);
            if (!item) return;
            e.preventDefault();
            const name = item.name || '';
            const message = item.source === 'custom'
                ? t('widget_launcher_remove_confirm', 'Remove {name}?').replace('{name}', name)
                : t('widget_launcher_hide_confirm', 'Hide {name} from this widget?').replace('{name}', name);
            await Host.call('confirmLauncherRemoval', { id: item.id, message }).catch(() => {});
        });
        if (orientation === 'horizontal') {
            launcherGrid?.addEventListener('wheel', (e) => {
                if (Math.abs(e.deltaY) <= Math.abs(e.deltaX)) return;
                e.preventDefault();
                launcherGrid.scrollLeft += e.deltaY;
            }, { passive: false });
        }
        doc.getElementById('launcher-open')?.addEventListener('click', () => {
            Host.call('showMainWindow').catch(() => {});
        });

        Host.on('launchersChanged', () => {
            launcherIconRetryAttempt = 0;
            if (launcherIconRetryTimer != null) {
                timers.clearTimeout(launcherIconRetryTimer);
                launcherIconRetryTimer = null;
            }
            void loadLaunchers();
        });
        Host.on('launcherDropResult', (result) => showLauncherToast(result));

        if (launcherLoaded) renderLaunchers();
        else void loadLaunchers();
    }

    return {
        start,
        onLocaleChange() {
            if (win?.I18n?.apply) win.I18n.apply();
            renderLaunchers();
        },
        dispose() {
            if (launcherIconRetryTimer != null) timers.clearTimeout(launcherIconRetryTimer);
            if (toastTimer != null) timers.clearTimeout(toastTimer);
            if (toastHideTimer != null) timers.clearTimeout(toastHideTimer);
        },
    };
}

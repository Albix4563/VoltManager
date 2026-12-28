/** Launcher management panel owned by the widgets/launcher route. */
(function () {
    if (!window.Host || !Host.available || !window.VoltSettingsCore) return;

    const { tr, esc } = window.VoltSettingsCore;
    const launcherDetectedList = document.getElementById('launcher-detected-list');
    const launcherCustomList = document.getElementById('launcher-custom-list');
    const launcherStatus = document.getElementById('launcher-manage-status');
    const launcherAddCategory = document.getElementById('launcher-add-category');

    let launcherEntries = null;
    let launcherBusy = false;
    let launcherActive = false;
    let launcherDirty = true;
    let launcherRedetect = false;
    let launcherRead = null;
    let launcherFailed = false;
    let launcherMessage = ['', false];

    function emptyState(icon, key, fallback) {
        return window.VoltWidgetsShared.widgetEmptyState(icon, key, fallback);
    }

    function setLauncherStatus(text, isError) {
        launcherMessage = [text, isError];
        if (!launcherActive || !launcherStatus) return;
        launcherStatus.textContent = text || '';
        launcherStatus.classList.toggle('hidden', !text);
        launcherStatus.classList.toggle('err', !!text && isError === true);
    }

    function launcherRowIcon(item) {
        const url = String(item.iconDataUrl || '');
        if (url.startsWith('data:image/png;base64,')) {
            return '<img src="' + esc(url) + '" alt="" width="24" height="24">';
        }
        return '<span class="material-symbols-outlined" aria-hidden="true">' +
            (item.source === 'custom' ? 'apps' : 'sports_esports') + '</span>';
    }

    function renderLauncherRow(item) {
        const hidden = item.hidden === true;
        const missing = item.available === false;
        const category = item.category === 'apps' ? 'apps' : 'games';
        const categoryKey = category === 'apps' ? 'launcher_category_apps' : 'launcher_category_games';
        const categoryChip = item.source === 'custom'
            ? '<span class="launcher-category-chip" data-category="' + category + '" data-i18n="' + categoryKey + '">' +
                esc(tr(categoryKey, category === 'apps' ? 'Applications' : 'Games')) + '</span>'
            : '';
        const visibilityLabel = hidden
            ? tr('launcher_manage_show', 'Show in widget')
            : tr('launcher_manage_hide', 'Hide from widget');
        let actions = '<button class="startup-remove-btn" type="button" data-launcher-visibility data-launcher-id="' +
            esc(item.id) + '" data-hidden="' + (hidden ? 'true' : 'false') + '" aria-pressed="' +
            (hidden ? 'false' : 'true') + '" title="' + esc(visibilityLabel) + '" aria-label="' +
            esc(visibilityLabel) + '"><span class="material-symbols-outlined text-[18px]" aria-hidden="true">' +
            (hidden ? 'visibility_off' : 'visibility') + '</span></button>';
        if (item.source === 'custom') {
            const removeLabel = tr('launcher_manage_remove', 'Remove');
            actions += '<button class="startup-remove-btn" type="button" data-launcher-remove data-launcher-id="' +
                esc(item.id) + '" title="' + esc(removeLabel) + '" aria-label="' + esc(removeLabel) +
                '"><span class="material-symbols-outlined text-[18px]" aria-hidden="true">delete</span></button>';
        }
        const note = missing
            ? '<span class="launcher-manage-row__note" data-i18n="launcher_manage_missing">' +
                esc(tr('launcher_manage_missing', 'File not found')) + '</span>'
            : hidden
                ? '<span class="launcher-manage-row__note" data-i18n="launcher_manage_hidden">' +
                    esc(tr('launcher_manage_hidden', 'Hidden from widget')) + '</span>'
                : '';
        return '<div class="launcher-manage-row" data-hidden="' + (hidden ? 'true' : 'false') +
            '" data-missing="' + (missing ? 'true' : 'false') + '">' +
            '<div class="launcher-manage-row__icon">' + launcherRowIcon(item) + '</div>' +
            '<div class="launcher-manage-row__meta"><div class="launcher-manage-row__name-line">' +
            '<p class="launcher-manage-row__name">' + esc(item.name) + '</p>' + categoryChip + '</div>' +
            '<p class="launcher-manage-row__path" title="' + esc(item.path) + '">' + esc(item.path) + '</p>' +
            note + '</div>' +
            '<div class="launcher-manage-row__actions">' + actions + '</div></div>';
    }

    function renderLauncherManage() {
        if (!launcherActive || !launcherDetectedList || !launcherCustomList) return;
        const refreshBtn = document.getElementById('btn-launcher-refresh');
        if (refreshBtn) refreshBtn.title = tr('launcher_manage_refresh', 'Detect again');
        if (!launcherEntries) {
            launcherDetectedList.innerHTML = launcherFailed ? '' :
                emptyState('hourglass_empty', 'launcher_manage_loading', 'Searching for launchers...');
            launcherCustomList.innerHTML = '';
            return;
        }
        const detected = launcherEntries.filter(item => item.source !== 'custom');
        const custom = launcherEntries.filter(item => item.source === 'custom');
        launcherDetectedList.innerHTML = detected.length
            ? detected.map(renderLauncherRow).join('')
            : emptyState('search_off', 'launcher_manage_none_detected', 'No game launchers found on this PC.');
        launcherCustomList.innerHTML = custom.length
            ? custom.map(renderLauncherRow).join('')
            : emptyState('add_circle', 'launcher_manage_none_custom', 'No apps added yet. Use Add app to choose an .exe file.');
    }

    function readLauncherIfNeeded() {
        if (!launcherActive || !launcherDirty || launcherRead) return launcherRead;
        // A push during a read marks it dirty again. Use the same native path,
        // once more only when still needed; never project into a hidden panel.
        launcherRead = (async () => {
            do {
                const method = launcherRedetect ? 'refreshLaunchers' : 'getLaunchers';
                launcherDirty = launcherRedetect = false;
                try {
                    const list = await Host.call(method);
                    launcherEntries = Array.isArray(list) ? list : [];
                    if (launcherFailed) setLauncherStatus('');
                    launcherFailed = false;
                } catch (err) {
                    launcherFailed = true;
                    Host.fail(err, msg => setLauncherStatus(tr('launcher_manage_error', 'Could not update the launchers: ') + msg, true));
                }
            } while (launcherActive && launcherDirty);
            renderLauncherManage();
        })().finally(() => {
            launcherRead = null;
            window.VoltUiReorg?.checkReveal?.();
            return readLauncherIfNeeded();
        });
        return launcherRead;
    }

    function loadLauncherManage(method) {
        launcherDirty = true;
        if (method === 'refreshLaunchers') launcherRedetect = true;
        return readLauncherIfNeeded();
    }

    async function runLauncherAction(action) {
        if (launcherBusy) return;
        launcherBusy = true;
        try {
            await action();
        } catch (err) {
            Host.fail(err, msg => setLauncherStatus(tr('launcher_manage_error', 'Could not update the launchers: ') + msg, true));
        } finally {
            launcherBusy = false;
            readLauncherIfNeeded(); // A failed/cancelled action may still have received an external change.
        }
    }

    function mountLauncherManageUi() {
        const card = document.getElementById('launcher-apps-card');
        if (!card || card.dataset.wired === 'true') return;
        card.dataset.wired = 'true';

        document.getElementById('btn-launcher-refresh')?.addEventListener('click', () => runLauncherAction(async () => {
            setLauncherStatus('');
            launcherEntries = null;
            renderLauncherManage();
            await loadLauncherManage('refreshLaunchers');
            if (!launcherFailed) setLauncherStatus(tr('launcher_manage_refreshed', 'Launcher list updated.'));
        }));

        document.getElementById('btn-launcher-add')?.addEventListener('click', () => runLauncherAction(async () => {
            setLauncherStatus('');
            const category = launcherAddCategory && launcherAddCategory.value === 'apps' ? 'apps' : 'games';
            const res = await Host.call('addCustomLauncher', { category });
            if (!res || !res.added) return;
            const entry = res.entry;
            await loadLauncherManage();
            setLauncherStatus(tr('launcher_manage_added', 'Added {name}.').replace('{name}', entry && entry.name ? entry.name : ''));
        }));

        card.addEventListener('click', e => {
            const visibility = e.target.closest('[data-launcher-visibility]');
            if (visibility) {
                const hidden = visibility.dataset.hidden !== 'true';
                runLauncherAction(async () => {
                    setLauncherStatus('');
                    await Host.call('setLauncherHidden', { id: visibility.dataset.launcherId, hidden });
                    await loadLauncherManage();
                });
                return;
            }
            const remove = e.target.closest('[data-launcher-remove]');
            if (remove) {
                runLauncherAction(async () => {
                    setLauncherStatus('');
                    await Host.call('removeCustomLauncher', { id: remove.dataset.launcherId });
                    await loadLauncherManage();
                });
            }
        });

        Host.on('launchersChanged', () => {
            launcherDirty = true;
            if (!launcherBusy) readLauncherIfNeeded();
        });

        window.VoltViewLifecycle?.register('launcher-management', {
            matches: route => route.view === 'widgets' &&
                (route.subviews.widgets === 'launcher' || (!route.subviews.widgets && !window.VoltUiReorg?.ready)),
            activate() {
                launcherActive = true;
                if (launcherFailed) launcherDirty = true;
                if (launcherDirty) launcherEntries = null;
                renderLauncherManage();
                setLauncherStatus(...launcherMessage);
                readLauncherIfNeeded();
            },
            deactivate() { launcherActive = false; },
        });
    }

    function prepareReveal() {
        return launcherActive && !launcherDirty && !launcherRead &&
            (launcherEntries !== null || launcherFailed);
    }

    window.VoltWidgetsLauncher = {
        mountLauncherManageUi,
        renderLauncherManage,
        loadLauncherManage,
        prepareReveal,
    };
})();

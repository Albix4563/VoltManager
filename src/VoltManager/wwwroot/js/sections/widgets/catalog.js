/**
 * Widget catalog management, snapshot reconciliation, and granular single-card DOM patching.
 */
(function () {
    if (!window.Host || !Host.available || !window.VoltSettingsCore || !window.VoltWidgetsShared) return;

    const { tr, lt, esc, setStatus, setToggle } = window.VoltSettingsCore;
    const shared = window.VoltWidgetsShared;
    const {
        WIDGET_TYPES, WIDGET_ORIENTATIONS, WIDGET_ANCHORS, WIDGET_ICONS, WIDGET_TITLE_KEYS,
        WIDGET_APPEARANCE_HELPERS, normalizeWidgetAppearance, isLauncherWidgetType,
        widgetPresets, normalizeWidgetSize, normalizeWidgetOrientation, widgetEmptyState,
        widgetSizeLabel, widgetAnchorLabel, widgetPositionSummary, buildMonitorOptions,
        appearanceMeta, sizeReadoutHtml, renderAnchorGrid, pinBadgeHtml,
    } = shared;

    const toggleWidgetsMaster = document.getElementById('toggle-widgets-master');
    const widgetsCard = document.getElementById('widgets-card');
    const widgetsList = document.getElementById('widgets-list');
    const widgetsEnabledList = document.getElementById('widgets-enabled-list');
    const widgetsDisabledList = document.getElementById('widgets-disabled-list');
    const widgetAppearanceOverridePending = new Set();

    let currentWidgetsState = null, widgetStateOrder = 0, acceptedWidgetOrder = 0;
    let widgetBootstrapStarted = false, widgetReadPending = 0, widgetSurfaceEpoch = null;
    let widgetRecoveryFence = 0, widgetRecoveryQueued = false, widgetRefreshAfterResume = false;
    let widgetCatalogActive = false, widgetCatalogVisit = 0, widgetCatalogDirty = false;
    let widgetCatalogFrame = 0, widgetFocusAfterOverride = null;

    const setText = (el, text) => { if (el && el.textContent !== text) el.textContent = text; };
    const setAttr = (el, name, val) => { if (el && el.getAttribute(name) !== val) el.setAttribute(name, val); };
    const setHtml = (el, html) => { if (el && el.innerHTML !== html) el.innerHTML = html; };
    const setLabel = (row, key, fallback) => setText(row.querySelector('[data-i18n="' + key + '"]'), tr(key, fallback));
    function normalizeWidgetsState(state, fromSettings = false) {
        state = { ...state, items: Array.isArray(state?.items) ? state.items : [], monitors: Array.isArray(state?.monitors) ? state.monitors : [] };
        state.appearance = normalizeWidgetAppearance(state.appearance);
        const byType = {};
        state.items.forEach(item => { if (item && WIDGET_TYPES.includes(item.type)) byType[item.type] = item; });
        state.items = WIDGET_TYPES.map(type => {
            const item = { type, enabled: false, pinned: false, size: 'medium', ...byType[type] };
            item.size = normalizeWidgetSize(item.type, item.size); item.orientation = normalizeWidgetOrientation(item.type, item.orientation);
            item.anchor = WIDGET_ANCHORS.includes(item.anchor) ? item.anchor : 'topRight';
            item.offsetX = Number.isFinite(item.offsetX) ? item.offsetX : 0; item.offsetY = Number.isFinite(item.offsetY) ? item.offsetY : 0;
            item.customSize = fromSettings ? isLauncherWidgetType(type) && Number.isFinite(item[item.orientation === 'vertical' ? 'height' : 'width']) : item.customSize === true;
            item.width = Number.isFinite(item.width) ? item.width : 260; item.height = Number.isFinite(item.height) ? item.height : 150;
            item.usesFallbackDisplay = item.usesFallbackDisplay === true; item.appearance = item.appearance ? normalizeWidgetAppearance(item.appearance) : null;
            item.effectiveAppearance = normalizeWidgetAppearance(item.effectiveAppearance || item.appearance || state.appearance);
            return item;
        });
        state.enabled = state.enabled === true;
        return state;
    }

    function widgetSettingsProjection(state) {
        return {
            enabled: state.enabled === true,
            appearance: normalizeWidgetAppearance(state.appearance),
            items: (state.items || []).map(item => ({
                type: item.type, enabled: item.enabled === true, pinned: item.pinned === true,
                size: normalizeWidgetSize(item.type, item.size),
                orientation: normalizeWidgetOrientation(item.type, item.orientation),
                width: isLauncherWidgetType(item.type) && item.customSize && item.orientation === 'horizontal' ? item.width : null,
                height: isLauncherWidgetType(item.type) && item.customSize && item.orientation === 'vertical' ? item.height : null,
                x: item.x, y: item.y, monitorId: item.monitorId || null, monitorName: item.monitorName || null,
                monitorNumber: item.monitorNumber || null, anchor: item.anchor || null,
                offsetX: Number.isFinite(item.offsetX) ? item.offsetX : 0,
                offsetY: Number.isFinite(item.offsetY) ? item.offsetY : 0,
                appearance: item.appearance ? normalizeWidgetAppearance(item.appearance) : null,
            })),
        };
    }

    function syncLocalWidgets(state) {
        if (!window.__voltSettings) return;
        const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
        settings.widgets = widgetSettingsProjection(state);
    }

    function renderWidgetCard(item, monitors, state) {
        const stateAttr = item.enabled ? 'on' : 'off';
        const sizeKey = normalizeWidgetSize(item.type, item.size);
        const sizeButtons = widgetPresets(item.type).map(function (preset) {
            var selected = preset === sizeKey;
            return '<button class="widget-size-option" type="button" data-widget-size data-widget-type="' + esc(item.type) +
                '" data-size="' + preset + '" aria-pressed="' + (selected ? 'true' : 'false') + '">' +
                '<span data-i18n="widget_size_' + preset + '">' + esc(widgetSizeLabel(preset)) + '</span></button>';
        }).join('');
        let orientationRow = '';
        if (isLauncherWidgetType(item.type)) {
            const orientation = normalizeWidgetOrientation(item.type, item.orientation);
            const orientationButtons = WIDGET_ORIENTATIONS.map(value => {
                const key = 'widget_orientation_' + value;
                return '<button class="widget-size-option widget-orientation-option" type="button" data-widget-orientation data-widget-type="' +
                    esc(item.type) + '" data-orientation="' + value + '" aria-pressed="' + (value === orientation ? 'true' : 'false') + '">' +
                    '<span class="material-symbols-outlined" aria-hidden="true">' + (value === 'horizontal' ? 'view_week' : 'view_agenda') +
                    '</span><span data-i18n="' + key + '">' + esc(tr(key, value)) + '</span></button>';
            }).join('');
            orientationRow = '<div class="widget-size-row widget-orientation-row"><div><span class="startup-detail-label" data-i18n="widget_orientation">' +
                esc(tr('widget_orientation', 'Orientation')) + '</span></div><div class="widget-size-control widget-orientation-control" role="group" aria-label="' +
                esc(tr('widget_orientation', 'Orientation')) + '">' + orientationButtons + '</div></div>';
        }
        const chipKey = item.enabled ? 'widget_status_active' : 'widget_status_disabled';
        const chip = '<span class="startup-status-chip"><span data-i18n="' + chipKey + '">' + esc(tr(chipKey, item.enabled ? 'Attivo' : 'Disattivo')) + '</span></span>';
        const toggleBtn = '<button class="startup-switch" data-state="' + stateAttr + '" aria-pressed="' + (item.enabled ? 'true' : 'false') + '" type="button" data-widget-toggle data-widget-type="' + esc(item.type) + '"><span class="startup-switch__track"><span class="startup-switch__label startup-switch__label-on">ON</span><span class="startup-switch__label startup-switch__label-off">OFF</span><span class="startup-switch__knob"><span class="material-symbols-outlined startup-switch__icon startup-switch__icon-on">check</span><span class="material-symbols-outlined startup-switch__icon startup-switch__icon-off">close</span></span></span></button>';
        const pinBtn = '<button class="startup-remove-btn' + (item.pinned ? ' startup-pin-btn--active' : '') + '" type="button" data-widget-pin data-widget-type="' + esc(item.type) + '" data-pinned="' + (item.pinned ? 'true' : 'false') + '"' + (item.enabled ? '' : ' disabled') + ' title="' + esc(item.pinned ? tr('widget_unpin_btn', 'Unpin') : tr('widget_pin_btn', 'Pin on top')) + '"><span class="material-symbols-outlined text-[18px]">push_pin</span></button>';
        const resetBtn = '<button class="startup-remove-btn" type="button" data-widget-reset data-widget-type="' + esc(item.type) + '"' + (item.enabled ? '' : ' disabled') + ' title="' + esc(tr('widget_reset_pos', 'Clear adjustment')) + '"><span class="material-symbols-outlined text-[18px]">restart_alt</span></button>';
        const app = appearanceMeta(item, state.appearance.material, widgetAppearanceOverridePending.has(item.type));
        const appearanceChoices = app.options.map(opt => {
            const visual = opt.id === 'global'
                ? '<span class="material-symbols-outlined widget-appearance-link-icon" aria-hidden="true">link</span><span class="widget-material-swatch widget-material-swatch--mini" data-material-preview="' + app.globalMaterial + '" aria-hidden="true"></span>'
                : '<span class="widget-material-swatch widget-material-swatch--mini" data-material-preview="' + opt.id + '" aria-hidden="true"></span>';
            return '<button class="widget-appearance-choice" type="button" role="radio" aria-checked="' + (opt.selected ? 'true' : 'false') + '" tabindex="' + (opt.selected ? '0' : '-1') + '" data-widget-appearance-choice="' + opt.id + '" data-widget-type="' + esc(item.type) + '" title="' + esc(opt.title) + '" aria-label="' + esc(opt.title) + '"' + (app.pending ? ' disabled' : '') + '>' + visual + '<span class="widget-appearance-choice-label" data-i18n="' + opt.key + '">' + esc(opt.label) + '</span></button>';
        }).join('');
        const titleKey = WIDGET_TITLE_KEYS[item.type] || 'widget_settings_title';
        const gate = item.type === 'brightness' && !item.enabled ? ' data-vm-brightness-only data-vm-laptop-only' : '';
        return '<article class="startup-card" data-state="' + stateAttr + '" data-widget-row data-widget-type="' + esc(item.type) + '"' + gate + '><div class="startup-card__accent"></div>' +
            '<div class="startup-card__header"><div class="startup-card__title-wrap"><div class="startup-card__app-icon"><span class="material-symbols-outlined">' + (WIDGET_ICONS[item.type] || 'widgets') + '</span></div><div class="startup-card__meta"><p class="startup-card__name" data-i18n="' + titleKey + '">' + esc(tr(titleKey, item.type)) + '</p><div class="startup-card__badges">' + chip + (item.pinned ? pinBadgeHtml() : '') + '</div></div></div><div class="startup-actions">' + toggleBtn + pinBtn + resetBtn + '</div></div>' +
            '<details class="widget-card-details"><summary><span class="material-symbols-outlined" aria-hidden="true">tune</span><span data-i18n="widget_details_toggle">' + esc(tr('widget_details_toggle', 'Dettagli')) + '</span></summary>' +
            '<div class="startup-card__details">' + orientationRow +
            '<div class="widget-size-row widget-appearance-override-row"><div class="widget-appearance-override-heading"><span class="startup-detail-label" data-i18n="widget_appearance_override">' + esc(tr('widget_appearance_override', 'Aspetto')) + '</span></div><div class="widget-appearance-override-wrap"><div class="widget-appearance-override" role="radiogroup" aria-label="' + esc(tr('widget_appearance_override_group', 'Aspetto del widget')) + '">' + appearanceChoices + '</div><div class="widget-appearance-override-status">' + app.statusHtml + '</div></div></div>' +
            '<div class="widget-size-row"><div><span class="startup-detail-label" data-i18n="widget_detail_size">' + esc(tr('widget_detail_size', 'Dimensione')) + '</span><span class="startup-detail-value" data-widget-size-readout>' + sizeReadoutHtml(item) + '</span></div><div class="widget-size-control" role="group" aria-label="' + esc(tr('widget_size_selector', 'Widget size')) + '">' + sizeButtons + '</div></div>' +
            '<div class="widget-placement-row"><label class="widget-monitor-label"><span class="startup-detail-label" data-i18n="widget_monitor_selector">' + esc(tr('widget_monitor_selector', 'Monitor')) + '</span><select class="widget-monitor-select" data-widget-monitor data-widget-type="' + esc(item.type) + '"' + (item.enabled ? '' : ' disabled') + '>' + buildMonitorOptions(item, monitors).html + '</select></label>' +
            '<div class="widget-anchor-wrap"><span class="startup-detail-label" data-i18n="widget_position_selector">' + esc(tr('widget_position_selector', 'Posizione')) + '</span>' + renderAnchorGrid(item) + '</div></div>' +
            '<div class="startup-detail-line"><span class="startup-detail-label" data-i18n="widget_detail_position">' + esc(tr('widget_detail_position', 'Posizione')) + '</span><span class="startup-detail-value" data-widget-pos-summary>' + esc(widgetPositionSummary(item)) + '</span></div></div></details></article>';
    }

    function patchWidgetCard(row, item, monitors, state) {
        const stateAttr = item.enabled ? 'on' : 'off';
        if (row.dataset.state !== stateAttr) row.dataset.state = stateAttr;
        if (item.type === 'brightness') {
            if (!item.enabled) { row.setAttribute('data-vm-brightness-only', ''); row.setAttribute('data-vm-laptop-only', ''); }
            else { row.removeAttribute('data-vm-brightness-only'); row.removeAttribute('data-vm-laptop-only'); }
        }
        setText(row.querySelector('.startup-card__name'), tr(WIDGET_TITLE_KEYS[item.type] || 'widget_settings_title', item.type));
        const chipSpan = row.querySelector('.startup-status-chip > span'), chipKey = item.enabled ? 'widget_status_active' : 'widget_status_disabled';
        setAttr(chipSpan, 'data-i18n', chipKey); setText(chipSpan, tr(chipKey, item.enabled ? 'Attivo' : 'Disattivo'));
        const badges = row.querySelector('.startup-card__badges'), pinBadge = badges?.querySelector('.startup-managed-badge');
        if (item.pinned && badges) { if (!pinBadge) badges.insertAdjacentHTML('beforeend', pinBadgeHtml()); else setLabel(pinBadge, 'widget_pinned_badge', 'In primo piano'); }
        else if (pinBadge) pinBadge.remove();
        setWidgetSwitch(row, item.enabled);
        const pinBtn = row.querySelector('[data-widget-pin]');
        if (pinBtn) {
            pinBtn.classList.toggle('startup-pin-btn--active', !!item.pinned);
            pinBtn.dataset.pinned = item.pinned ? 'true' : 'false'; pinBtn.disabled = !item.enabled;
            setAttr(pinBtn, 'title', item.pinned ? tr('widget_unpin_btn', 'Unpin') : tr('widget_pin_btn', 'Pin on top'));
        }
        const resetBtn = row.querySelector('[data-widget-reset]');
        if (resetBtn) { resetBtn.disabled = !item.enabled; setAttr(resetBtn, 'title', tr('widget_reset_pos', 'Clear adjustment')); }
        setLabel(row, 'widget_details_toggle', 'Dettagli');
        if (isLauncherWidgetType(item.type)) {
            const orientation = normalizeWidgetOrientation(item.type, item.orientation), oLabel = tr('widget_orientation', 'Orientation');
            setText(row.querySelector('[data-i18n="widget_orientation"]'), oLabel);
            setAttr(row.querySelector('.widget-orientation-control'), 'aria-label', oLabel);
            row.querySelectorAll('[data-widget-orientation]').forEach(btn => {
                setAttr(btn, 'aria-pressed', btn.dataset.orientation === orientation ? 'true' : 'false');
                setText(btn.querySelector('[data-i18n]'), tr('widget_orientation_' + btn.dataset.orientation, btn.dataset.orientation));
            });
        }
        const app = appearanceMeta(item, state.appearance.material, widgetAppearanceOverridePending.has(item.type));
        setLabel(row, 'widget_appearance_override', 'Aspetto');
        setAttr(row.querySelector('.widget-appearance-override'), 'aria-label', tr('widget_appearance_override_group', 'Aspetto del widget'));
        app.options.forEach(opt => {
            const btn = row.querySelector('[data-widget-appearance-choice="' + opt.id + '"]'); if (!btn) return;
            setAttr(btn, 'aria-checked', opt.selected ? 'true' : 'false'); btn.tabIndex = opt.selected ? 0 : -1; btn.disabled = app.pending;
            setAttr(btn, 'title', opt.title); setAttr(btn, 'aria-label', opt.title);
            setText(btn.querySelector('.widget-appearance-choice-label'), opt.label);
            if (opt.id === 'global') {
                const sw = btn.querySelector('.widget-material-swatch');
                if (sw && sw.dataset.materialPreview !== app.globalMaterial) sw.dataset.materialPreview = app.globalMaterial;
            }
        });
        setHtml(row.querySelector('.widget-appearance-override-status'), app.statusHtml);
        setLabel(row, 'widget_detail_size', 'Dimensione');
        setHtml(row.querySelector('[data-widget-size-readout]') || row.querySelector('.widget-size-row .startup-detail-value'), sizeReadoutHtml(item));
        const sizeKey = normalizeWidgetSize(item.type, item.size);
        setAttr(row.querySelector('.widget-size-control'), 'aria-label', tr('widget_size_selector', 'Widget size'));
        row.querySelectorAll('[data-widget-size]').forEach(btn => {
            setAttr(btn, 'aria-pressed', btn.dataset.size === sizeKey ? 'true' : 'false');
            setText(btn.querySelector('[data-i18n]'), widgetSizeLabel(btn.dataset.size));
        });
        setLabel(row, 'widget_monitor_selector', 'Monitor');
        const select = row.querySelector('[data-widget-monitor]');
        if (select) {
            const opts = buildMonitorOptions(item, monitors); select.disabled = !item.enabled;
            setHtml(select, opts.html); if (opts.selectedVal && select.value !== opts.selectedVal) select.value = opts.selectedVal;
        }
        const posLabel = tr('widget_position_selector', 'Posizione');
        setText(row.querySelector('[data-i18n="widget_position_selector"]'), posLabel);
        setAttr(row.querySelector('.widget-anchor-grid'), 'aria-label', posLabel);
        row.querySelectorAll('[data-widget-anchor]').forEach(btn => {
            setAttr(btn, 'aria-checked', btn.dataset.anchor === (item.anchor || 'topRight') ? 'true' : 'false');
            setAttr(btn, 'title', widgetAnchorLabel(btn.dataset.anchor)); btn.disabled = !item.enabled;
        });
        setLabel(row, 'widget_detail_position', 'Posizione');
        setText(row.querySelector('[data-widget-pos-summary]') || row.querySelector('.startup-detail-line .startup-detail-value'), widgetPositionSummary(item));
    }

    function reconcileWidgetList(container, items, monitors, state, emptySpec) {
        if (!items.length) {
            const existing = container.querySelector('.widgets-empty-state > span[data-i18n]');
            if (existing && existing.getAttribute('data-i18n') === emptySpec[1]) { setText(existing, tr(emptySpec[1], emptySpec[2])); return false; }
            container.innerHTML = widgetEmptyState(emptySpec[0], emptySpec[1], emptySpec[2]); return true;
        }
        const rows = Array.from(container.querySelectorAll(':scope > [data-widget-row]'));
        const sameOrder = rows.length === items.length && !container.querySelector('.widgets-empty-state') &&
            rows.every((row, i) => row.dataset.widgetType === items[i].type);
        if (sameOrder) { items.forEach((item, i) => patchWidgetCard(rows[i], item, monitors, state)); return false; }
        container.innerHTML = items.map(item => renderWidgetCard(item, monitors, state)).join('');
        return true;
    }

    function setWidgetSwitch(card, enabled) {
        const sw = card.querySelector('.startup-switch'); if (!sw) return;
        const next = enabled ? 'on' : 'off'; if (sw.dataset.state !== next) sw.dataset.state = next;
        setAttr(sw, 'aria-pressed', enabled ? 'true' : 'false');
    }

    function paintWidgetCatalog(state) {
        const hasGrouped = widgetsEnabledList && widgetsDisabledList; if (!widgetsList && !hasGrouped) return;
        const open = Array.from(widgetsCard?.querySelectorAll('[data-widget-row] details[open]') || [], d => d.closest('[data-widget-row]').dataset.widgetType);
        const focused = document.activeElement, focusedRow = focused?.closest('[data-widget-row]');
        let focusSelector = null;
        if (focusedRow) {
            if (focused.matches('summary')) focusSelector = 'summary';
            else {
                const action = Array.from(focused.attributes).find(a => a.name.startsWith('data-widget-') && a.name !== 'data-widget-type');
                if (action) {
                    focusSelector = '[' + action.name + '="' + CSS.escape(action.value) + '"]';
                    for (const key of ['size', 'orientation', 'anchor']) if (focused.dataset[key]) focusSelector += '[data-' + key + '="' + CSS.escape(focused.dataset[key]) + '"]';
                }
            }
        }
        const monitors = state.monitors || [];
        let rebuilt = false;
        if (hasGrouped) {
            rebuilt = reconcileWidgetList(widgetsEnabledList, state.items.filter(i => i.enabled), monitors, state, ['visibility_off', 'widget_empty_enabled', 'Nessun widget attivo.']) || rebuilt;
            rebuilt = reconcileWidgetList(widgetsDisabledList, state.items.filter(i => !i.enabled), monitors, state, ['check_circle', 'widget_empty_disabled', 'Nessun widget disattivato.']) || rebuilt;
            if (widgetsList && widgetsList.innerHTML) widgetsList.innerHTML = '';
        } else if (widgetsList) {
            rebuilt = reconcileWidgetList(widgetsList, state.items, monitors, state, ['visibility_off', 'widget_empty_enabled', 'Nessun widget attivo.']);
        }
        [widgetsList, widgetsEnabledList, widgetsDisabledList].filter(Boolean).forEach(l => l.classList.toggle('opacity-60', !state.enabled));
        window.VoltUiReorg?.syncLaptopOnly?.();
        const rowFor = type => widgetsCard?.querySelector('[data-widget-row][data-widget-type="' + CSS.escape(type) + '"]');
        if (rebuilt) for (const type of open) { const d = rowFor(type)?.querySelector('details'); if (d) d.open = true; }
        const target = focusSelector ? rowFor(focusedRow.dataset.widgetType)?.querySelector(focusSelector)
            : widgetFocusAfterOverride ? rowFor(widgetFocusAfterOverride)?.querySelector('[data-widget-appearance-choice][aria-checked="true"]') : null;
        if (target && document.activeElement === document.body && !target.disabled) target.focus({ preventScroll: true });
        widgetFocusAfterOverride = null;
    }

    async function requestWidgetState(send, requestSequence, reconcile = false) {
        const order = ++widgetStateOrder, state = await send();
        if (requestSequence == null || requestSequence === shared.getAppearanceRequestSequence())
            acceptWidgetsState(state, requestSequence, order, reconcile);
    }

    async function refreshWidgetsState(requestSequence, reconcile = false) {
        ++widgetReadPending;
        try { await requestWidgetState(() => Host.call('getWidgetsState'), requestSequence, reconcile); }
        finally { --widgetReadPending; if (widgetRecoveryQueued && widgetReadPending < 2) { widgetRecoveryQueued = false; reconcileWidgetRecovery(); } }
    }

    function reconcileWidgetRecovery() {
        if (widgetReadPending >= 2) { widgetRecoveryQueued = true; return; }
        refreshWidgetsState(undefined, true).catch(() => { widgetRefreshAfterResume = true; });
    }

    function acceptWidgetsState(state, appearanceRequestSequence, order = ++widgetStateOrder, reconcile = false) {
        if (!Array.isArray(state?.items) || !Array.isArray(state.monitors)) return;
        if (order > acceptedWidgetOrder && order > widgetRecoveryFence) {
            acceptedWidgetOrder = order; const previous = currentWidgetsState;
            currentWidgetsState = normalizeWidgetsState(state);
            if (reconcile && JSON.stringify(previous) === JSON.stringify(currentWidgetsState)) return;
        } else if (appearanceRequestSequence == null) return;
        projectWidgetsState(appearanceRequestSequence);
    }

    function projectWidgetsState(appearanceRequestSequence) {
        const state = { ...currentWidgetsState };
        const appearanceRequestPending = shared.isAppearanceRequestPending(), sequencedAppearance = appearanceRequestSequence != null;
        if ((sequencedAppearance && appearanceRequestSequence === shared.getAppearanceRequestSequence())
            || (!sequencedAppearance && !appearanceRequestPending)) shared.renderWidgetAppearanceState(state.appearance);
        else { state.appearance = normalizeWidgetAppearance(shared.getDesiredAppearance()); shared.renderWidgetAppearanceState(state.appearance, false); }
        syncLocalWidgets(state); setToggle(toggleWidgetsMaster, state.enabled);
        setText(document.getElementById('widgets-active-count'), String(state.items.filter(i => i.enabled).length));
        setText(document.getElementById('widgets-total-count'), String(state.items.length));
        shared.renderWidgetAppearanceGlobalStatus(state.items);
        widgetCatalogDirty = true; queueWidgetCatalog();
    }

    const catalogCanPaint = () => widgetCatalogActive && !document.hidden && window.VoltResourceProfile?.uiVisible !== false;
    function queueWidgetCatalog() {
        if (!catalogCanPaint()) { if (widgetCatalogFrame) cancelAnimationFrame(widgetCatalogFrame); widgetCatalogFrame = 0; return; }
        if (!widgetCatalogDirty || widgetCatalogFrame) return;
        widgetCatalogFrame = requestAnimationFrame(() => {
            widgetCatalogFrame = 0; if (!widgetCatalogDirty || !catalogCanPaint()) return;
            widgetCatalogDirty = false; paintWidgetCatalog({ ...currentWidgetsState, appearance: shared.getDesiredAppearance() });
        });
    }

    function mountWidgetsUi() {
        const root = widgetsCard || widgetsList;
        if (!toggleWidgetsMaster || !root || toggleWidgetsMaster.dataset.wired === 'true') return;
        toggleWidgetsMaster.dataset.wired = 'true';
        toggleWidgetsMaster.addEventListener('click', async () => {
            const previous = toggleWidgetsMaster.dataset.on === 'true', enabled = !previous;
            setToggle(toggleWidgetsMaster, enabled);
            try { await requestWidgetState(() => Host.call('setWidgetsMaster', { enabled })); }
            catch (err) { setToggle(toggleWidgetsMaster, previous); Host.fail(err, msg => setStatus(tr('msg_err', lt('err')) + msg, true)); }
        });
        const applyPlacement = (type, monitorId, anchor) =>
            requestWidgetState(() => Host.call('setWidgetPlacement', { type, monitorId, anchor })).catch(() => refreshWidgetsState().catch(() => {}));
        root.addEventListener('click', async e => {
            const card = e.target.closest('[data-widget-row]'); if (!card) return;
            const type = card.dataset.widgetType;
            if (e.target.closest('[data-widget-appearance-jump]')) {
                const ac = document.getElementById('widget-appearance-card'), rm = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches === true;
                ac?.scrollIntoView({ behavior: rm ? 'auto' : 'smooth', block: 'start' });
                ac?.querySelector('[data-widget-material][aria-checked="true"]')?.focus(); return;
            }
            const choice = e.target.closest('[data-widget-appearance-choice]');
            if (choice && choice.dataset.widgetType === type) {
                if (choice.getAttribute('aria-checked') === 'true' || widgetAppearanceOverridePending.has(type)) return;
                const appearance = WIDGET_APPEARANCE_HELPERS.choicePayload(choice.dataset.widgetAppearanceChoice, shared.getDesiredAppearance());
                const focusVisit = choice === document.activeElement ? widgetCatalogVisit : -1;
                widgetAppearanceOverridePending.add(type); card.querySelectorAll('[data-widget-appearance-choice]').forEach(b => { b.disabled = true; });
                try { await requestWidgetState(() => Host.call('setWidgetAppearanceOverride', { type, appearance })); }
                catch { widgetAppearanceOverridePending.delete(type); await refreshWidgetsState().catch(() => {}); }
                finally {
                    widgetAppearanceOverridePending.delete(type);
                    const row = card.isConnected ? card : root.querySelector('[data-widget-row][data-widget-type="' + CSS.escape(type) + '"]');
                    row?.querySelectorAll('[data-widget-appearance-choice]').forEach(b => { b.disabled = false; });
                    if (focusVisit === widgetCatalogVisit && catalogCanPaint() && document.activeElement === document.body) {
                        widgetFocusAfterOverride = type; widgetCatalogDirty = true; queueWidgetCatalog();
                    }
                } return;
            }
            const oBtn = e.target.closest('[data-widget-orientation]');
            if (oBtn && oBtn.dataset.widgetType === type && oBtn.getAttribute('aria-pressed') !== 'true')
                return void await requestWidgetState(() => Host.call('setWidgetOrientation', { type, orientation: normalizeWidgetOrientation(type, oBtn.dataset.orientation) })).catch(() => {});
            const sBtn = e.target.closest('[data-widget-size]');
            if (sBtn && sBtn.dataset.widgetType === type && sBtn.getAttribute('aria-pressed') !== 'true')
                return void await requestWidgetState(() => Host.call('setWidgetSize', { type, size: normalizeWidgetSize(type, sBtn.dataset.size) })).catch(() => {});
            const aBtn = e.target.closest('[data-widget-anchor]');
            if (aBtn && aBtn.dataset.widgetType === type && !aBtn.disabled)
                return void await applyPlacement(type, card.querySelector('[data-widget-monitor]')?.value || '', aBtn.dataset.anchor);
            const sw = e.target.closest('[data-widget-toggle]');
            if (sw && sw.dataset.widgetType === type) {
                const cur = sw.dataset.state === 'on'; setWidgetSwitch(card, !cur);
                try { await requestWidgetState(() => Host.call('setWidgetEnabled', { type, enabled: !cur })); } catch { setWidgetSwitch(card, cur); } return;
            }
            const pBtn = e.target.closest('[data-widget-pin]');
            if (pBtn && pBtn.dataset.widgetType === type && !pBtn.disabled)
                return void await requestWidgetState(() => Host.call('setWidgetPinned', { type, pinned: pBtn.dataset.pinned !== 'true' })).catch(() => {});
            const rBtn = e.target.closest('[data-widget-reset]');
            if (rBtn && rBtn.dataset.widgetType === type && !rBtn.disabled)
                await requestWidgetState(() => Host.call('resetWidgetPosition', { type })).catch(() => {});
        });
        root.addEventListener('keydown', e => {
            const choice = e.target.closest('[data-widget-appearance-choice]');
            if (!choice || !['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(e.key)) return;
            const buttons = Array.from(choice.closest('[data-widget-row]')?.querySelectorAll('.widget-appearance-override [data-widget-appearance-choice]') || []);
            const cur = buttons.indexOf(choice), next = WIDGET_APPEARANCE_HELPERS.rovingIndex(cur, e.key, buttons.length);
            e.preventDefault(); if (next >= 0 && next !== cur) { buttons[next].focus(); buttons[next].click(); }
        });
        root.addEventListener('change', async e => {
            const select = e.target.closest('[data-widget-monitor]'); if (!select) return;
            const card = select.closest('[data-widget-row]'); if (!card) return;
            await applyPlacement(card.dataset.widgetType, select.value, card.querySelector('[data-widget-anchor][aria-checked="true"]')?.dataset.anchor || 'topRight');
        });
        window.VoltViewLifecycle?.register('widget-catalog', {
            matches: route => route.view === 'widgets' && (route.subviews.widgets === 'widget' || (!route.subviews.widgets && !window.VoltUiReorg?.ready)),
            activate() { widgetCatalogActive = true; document.addEventListener('visibilitychange', queueWidgetCatalog); document.addEventListener('resourceprofilechange', queueWidgetCatalog); queueWidgetCatalog(); },
            deactivate() { widgetCatalogActive = false; queueWidgetCatalog(); ++widgetCatalogVisit; widgetFocusAfterOverride = null; document.removeEventListener('visibilitychange', queueWidgetCatalog); document.removeEventListener('resourceprofilechange', queueWidgetCatalog); },
        });
    }

    document.addEventListener('resourceprofilechange', e => { if (acceptedWidgetOrder && e.detail?.surfaceEpoch == null && e.detail?.uiVisible === false) widgetRefreshAfterResume = true; });
    document.addEventListener('visibilitychange', () => { if (acceptedWidgetOrder && window.VoltResourceProfile?.surfaceEpoch == null && document.hidden) widgetRefreshAfterResume = true; });
    document.addEventListener('bridge:reconnected', () => { widgetRefreshAfterResume = true; });
    Host.on('widgetsStateChanged', state => {
        if (!state || !Array.isArray(state.items)) return;
        if (Array.isArray(state.monitors)) return void acceptWidgetsState(state);
        if (!acceptedWidgetOrder) { currentWidgetsState = normalizeWidgetsState(state, true); projectWidgetsState(); }
        if (Number.isInteger(state.navigationEpoch)) { widgetSurfaceEpoch ??= state.navigationEpoch; return; }
        if (!widgetBootstrapStarted) return;
        const epoch = window.VoltResourceProfile?.surfaceEpoch ?? 0;
        if (epoch <= (widgetSurfaceEpoch ?? 0) && !widgetRefreshAfterResume) return;
        widgetSurfaceEpoch = epoch; widgetRecoveryFence = widgetStateOrder; widgetRefreshAfterResume = false; reconcileWidgetRecovery();
    });

    Object.assign(shared, { requestWidgetState, refreshWidgetsState, projectWidgetsState, getCurrentWidgetsState: () => currentWidgetsState });
    window.VoltWidgetsCatalog = {
        mountWidgetsUi,
        ensureBootstrapped(settings) {
            if (!currentWidgetsState) currentWidgetsState = normalizeWidgetsState(settings.widgets, true);
            projectWidgetsState();
            if (!widgetBootstrapStarted) { widgetBootstrapStarted = true; refreshWidgetsState().catch(() => {}); }
        },
        refreshForLang() {
            if (!currentWidgetsState) return;
            shared.renderWidgetAppearanceState(shared.getDesiredAppearance(), false);
            shared.renderWidgetAppearanceGlobalStatus(currentWidgetsState.items);
            widgetCatalogDirty = true; queueWidgetCatalog();
        },
        prepareReveal() {
            if (!widgetCatalogActive || !currentWidgetsState || toggleWidgetsMaster?.dataset.wired !== 'true') return false;
            if (widgetCatalogDirty) {
                if (widgetCatalogFrame) cancelAnimationFrame(widgetCatalogFrame);
                widgetCatalogFrame = 0; widgetCatalogDirty = false;
                paintWidgetCatalog({ ...currentWidgetsState, appearance: shared.getDesiredAppearance() });
            }
            return true;
        },
    };
})();

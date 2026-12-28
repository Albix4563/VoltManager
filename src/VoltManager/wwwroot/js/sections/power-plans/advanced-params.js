/**
 * Advanced power plan parameter editor and extra-plan cleanup trigger.
 * Consumes window.VoltPowerCatalog; preserves CSSOM slider --pct initialization.
 */
(function () {
    if (!Host.available) return;
    const catalog = window.VoltPowerCatalog;
    if (!catalog) { console.error('VoltPowerCatalog must be loaded before advanced-params.js'); return; }

    const CONSUMER_ID = 'advanced-parameters';
    const PARAM_KEYS = ['processorMin', 'processorMax', 'processorEpp', 'boostMode', 'coreParkingMin', 'pcieLinkState', 'diskIdle', 'wakeTimers'];
    const PERCENT_KEYS = new Set(['processorMin', 'processorMax', 'processorEpp', 'coreParkingMin']);
    const SUPPORT_FLAGS = { processorEpp: 'processorEppSupported', coreParkingMin: 'coreParkingSupported', diskIdle: 'diskIdleSupported', wakeTimers: 'wakeTimersSupported' };
    const OPTION_GROUPS = {
        boostMode: [0, 1, 2, 3, 4, 5, 6].map(v => ({ v, k: `adv_boost_${v}` })),
        pcieLinkState: [{ v: 0, k: 'adv_pcie_0' }, { v: 1, k: 'adv_pcie_1' }, { v: 2, k: 'adv_pcie_2' }],
        diskIdle: [
            { v: 0, k: 'power_timeout_never' }, { v: 60, k: 'adv_disk_1m' }, { v: 300, k: 'adv_disk_5m' },
            { v: 600, k: 'adv_disk_10m' }, { v: 1200, k: 'adv_disk_20m' }, { v: 1800, k: 'adv_disk_30m' }, { v: 3600, k: 'adv_disk_60m' },
        ],
        wakeTimers: [{ v: 0, k: 'adv_wake_0' }, { v: 1, k: 'adv_wake_1' }, { v: 2, k: 'adv_wake_2' }],
    };
    const LABEL_MAP = {
        'adv-sub-text': 'adv_sub', 'adv-plan-label': 'adv_plan_editing', 'adv-show-dc-label': 'adv_show_dc',
        'adv-lbl-processorMin': 'adv_proc_min', 'adv-sub-processorMin': 'adv_proc_min_sub',
        'adv-lbl-processorMax': 'adv_proc_max', 'adv-sub-processorMax': 'adv_proc_max_sub',
        'adv-lbl-processorEpp': 'adv_epp', 'adv-sub-processorEpp': 'adv_epp_sub',
        'adv-lbl-boostMode': 'adv_boost', 'adv-sub-boostMode': 'adv_boost_sub',
        'adv-lbl-coreParkingMin': 'adv_core_parking', 'adv-sub-coreParkingMin': 'adv_core_parking_sub',
        'adv-lbl-pcieLinkState': 'adv_pcie', 'adv-sub-pcieLinkState': 'adv_pcie_sub',
        'adv-lbl-diskIdle': 'adv_disk', 'adv-sub-diskIdle': 'adv_disk_sub',
        'adv-lbl-wakeTimers': 'adv_wake', 'adv-sub-wakeTimers': 'adv_wake_sub',
    };

    let advMounted = false, advWired = false, advActive = false, advShowDc = false, advFollowActive = true;
    let advGuid = null, advParams = null, advRead = 0, advSaveTimer = null, advRefreshFocus = null, batteryWired = false;
    const advWrites = new Map(), advFailures = new Set(), pendingSliders = new Map();
    const byId = id => document.getElementById(id);
    const t = key => (window.I18n?.t ? I18n.t(key) : key);
    const calcPct = el => { const min = +el.min || 0, max = +el.max || 100, val = +el.value || 0; return (max > min ? Math.round((val - min) / (max - min) * 100) : 0) + '%'; };

    function buildGroup(icon, titleKey, subKey, content) {
        return `<section class="adv-group"><div class="adv-group-head"><span aria-hidden="true" class="adv-group-icon material-symbols-outlined">${icon}</span><div><p class="adv-group-title" data-adv-i18n="${titleKey}"></p><p class="adv-group-sub" data-adv-i18n="${subKey}"></p></div></div>${content}</section>`;
    }

    function buildRow(key, type, min, max, options = []) {
        const sideHtml = side => {
            const id = `adv-${key}-${side}`;
            const aria = `aria-labelledby="adv-lbl-${key} adv-${side}-tag-${key}" aria-describedby="adv-sub-${key}"`;
            const control = type === 'slider'
                ? `<input disabled type="range" class="adv-slider" id="${id}" min="${min}" max="${max}" ${aria}><span class="adv-slider-val" id="${id}-val"></span>`
                : `<select disabled class="adv-select" id="${id}" ${aria}>${options.map(o => `<option value="${o.v}" id="adv-opt-${key}-${side}-${o.v}"></option>`).join('')}</select>`;
            return `<div${side === 'dc' ? ` class="adv-dc-section hidden" id="adv-dc-section-${key}"` : ''}><span class="adv-col-tag adv-col-${side}" id="adv-${side}-tag-${key}"></span><div id="adv-control-${key}-${side}"><div class="adv-slider-wrap">${control}</div></div><span hidden class="text-label-sm text-on-surface-variant" id="adv-unavailable-${key}-${side}" data-adv-i18n="plan_value_unavailable"></span></div>`;
        };
        return `<div class="adv-param-row" id="adv-row-${key}"><div class="flex items-start justify-between gap-md mb-sm"><div><p class="text-body-md text-on-surface font-semibold" id="adv-lbl-${key}"></p><p class="text-label-sm text-on-surface-variant mt-1" id="adv-sub-${key}"></p></div></div><div class="space-y-sm">${sideHtml('ac')}${sideHtml('dc')}</div></div>`;
    }

    function buildAdvHtml() {
        return `<div class="adv-panel relative z-10" id="adv-panel">
  <p class="text-body-md text-on-surface-variant mb-md" id="adv-sub-text"></p>
  <div class="adv-toolbar mb-md">
    <label class="adv-plan-field"><span class="text-label-sm text-on-surface-variant" id="adv-plan-label"></span><select class="adv-plan-select" id="adv-plan-select"></select></label>
    <div class="flex items-center gap-sm" id="adv-toggle-dc-row" data-vm-laptop-only>
      <button type="button" class="mini-toggle cursor-pointer" id="adv-toggle-dc" data-on="false" role="switch" aria-checked="false" aria-labelledby="adv-show-dc-label"><span class="mini-toggle-knob"></span></button>
      <span class="text-body-sm text-on-surface" id="adv-show-dc-label"></span>
    </div>
  </div>
  <div class="adv-status-bar opacity-0" id="adv-status-bar"></div>
  <p class="text-label-sm text-on-surface-variant mt-1 mb-md hidden" id="adv-status-msg" role="status"></p>
  <p id="adv-loading" class="text-body-md text-on-surface-variant" role="status" data-adv-i18n="changelog_loading"></p>
  <div id="adv-read-error" hidden><p class="text-body-md text-on-surface-variant" role="status" data-adv-i18n="adv_load_err"></p><button id="adv-retry" type="button" class="plan-history-action mt-sm" data-adv-i18n="setup_retry"></button></div>
  <div class="hidden" id="adv-rows">
    ${buildGroup('developer_board', 'adv_group_cpu', 'adv_group_cpu_sub',
        buildRow('processorMin', 'slider', 0, 100) + buildRow('processorMax', 'slider', 0, 100) +
        buildRow('processorEpp', 'slider', 0, 100) + buildRow('boostMode', 'select', 0, 6, OPTION_GROUPS.boostMode) +
        buildRow('coreParkingMin', 'slider', 0, 100))}
    ${buildGroup('memory_alt', 'adv_group_devices', 'adv_group_devices_sub',
        buildRow('pcieLinkState', 'select', 0, 2, OPTION_GROUPS.pcieLinkState) +
        buildRow('diskIdle', 'select', 0, 3600, OPTION_GROUPS.diskIdle) +
        buildRow('wakeTimers', 'select', 0, 2, OPTION_GROUPS.wakeTimers))}
  </div></div>`;
    }

    function mountAdvancedUi() {
        const mount = byId('vm-power-advanced') || byId('advanced-params-mount');
        if (!mount) return;
        const indexRows = mount.querySelector(':scope > #adv-rows');
        let panel = byId('adv-panel');
        if (!panel) { mount.insertAdjacentHTML('beforeend', buildAdvHtml()); panel = byId('adv-panel'); }
        else if (panel.parentElement !== mount) mount.appendChild(panel);
        if (indexRows) {
            const rows = panel.querySelector('#adv-rows'), groups = Array.from(rows.children);
            Array.from(indexRows.children).forEach((pane, i) => pane.appendChild(groups[i]));
            rows.replaceWith(indexRows);
        }
        if (advMounted) return;
        mount.querySelectorAll('.adv-slider').forEach(el => el.style.setProperty('--pct', calcPct(el)));
        advMounted = true;
        refreshAdvLabels();
        syncBatteryPresence();
    }

    function refreshAdvLabels() {
        Object.entries(LABEL_MAP).forEach(([id, key]) => { const el = byId(id); if (el) el.textContent = t(key); });
        document.querySelectorAll('[data-adv-i18n]').forEach(el => { el.textContent = t(el.dataset.advI18n); });
        PARAM_KEYS.forEach(k => {
            const ac = byId(`adv-ac-tag-${k}`), dc = byId(`adv-dc-tag-${k}`);
            if (ac) ac.textContent = t('adv_ac');
            if (dc) dc.textContent = t('adv_dc');
        });
        ['ac', 'dc'].forEach(side => Object.entries(OPTION_GROUPS).forEach(([key, opts]) =>
            opts.forEach(o => { const el = byId(`adv-opt-${key}-${side}-${o.v}`); if (el) el.textContent = t(o.k); })));
        catalog.fillPlanSelect('adv-plan-select', advGuid || catalog.getActiveGuid(), advParams);
        updateDcVisibility();
    }

    function updateDcVisibility() {
        const toggle = byId('adv-toggle-dc');
        if (toggle) { toggle.dataset.on = String(advShowDc); toggle.setAttribute('aria-checked', String(advShowDc)); }
        document.querySelectorAll('.adv-dc-section').forEach(el => el.classList.toggle('hidden', !advShowDc));
    }

    function syncBatteryPresence() {
        window.VoltUiReorg?.syncLaptopOnly?.();
        if (document.documentElement.dataset.vmHasBattery === 'false') { advShowDc = false; updateDcVisibility(); }
        if (batteryWired) return;
        batteryWired = true;
        document.addEventListener('voltbatteryavailabilitychanged', e => {
            if (e?.detail?.hasBattery === false) { advShowDc = false; updateDcVisibility(); }
        });
    }

    function setSliderOrSelect(key, side, value) {
        const el = byId(`adv-${key}-${side}`);
        if (!el) return;
        if (el.tagName === 'INPUT') {
            el.value = value;
            el.style.setProperty('--pct', calcPct(el));
            const valEl = byId(`adv-${key}-${side}-val`);
            if (valEl) valEl.textContent = value + '%';
            return;
        }
        const str = String(value);
        if (![...el.options].some(o => o.value === str)) {
            const option = document.createElement('option');
            option.value = str;
            option.textContent = key === 'diskIdle' ? catalog.formatTimeout(value) : str;
            el.appendChild(option);
        }
        el.value = str;
    }

    function applyAdvParams(params) {
        advParams = params;
        advGuid = params.planGuid;
        catalog.fillPlanSelect('adv-plan-select', advGuid, params);
        for (const key of PARAM_KEYS) {
            const supported = !SUPPORT_FLAGS[key] || params[SUPPORT_FLAGS[key]] === true;
            const values = { ac: params[key + 'Ac'], dc: params[key + 'Dc'] };
            const hasVal = side => supported && Number.isInteger(values[side]) && values[side] >= 0;
            const canWrite = hasVal('ac') && hasVal('dc');
            for (const side of ['ac', 'dc']) {
                const control = byId(`adv-${key}-${side}`);
                if (control) control.disabled = !canWrite;
                const wrap = byId(`adv-control-${key}-${side}`), unavail = byId(`adv-unavailable-${key}-${side}`);
                if (wrap) wrap.hidden = !hasVal(side);
                if (unavail) unavail.hidden = hasVal(side);
                if (hasVal(side)) setSliderOrSelect(key, side, values[side]);
            }
        }
        setAdvReadState('ready');
        if (advRefreshFocus?.guid === advGuid && advActive && document.activeElement === document.body &&
            !advRefreshFocus.field.disabled && advRefreshFocus.field.getClientRects().length) {
            advRefreshFocus.field.focus({ preventScroll: true });
        }
        advRefreshFocus = null;
    }

    function showAdvStatus(msg, isError) {
        const bar = byId('adv-status-bar'), txt = byId('adv-status-msg');
        if (!bar || !txt) return;
        bar.className = 'adv-status-bar ' + (isError ? 'adv-status-err' : 'adv-status-ok');
        txt.textContent = msg;
        txt.classList.remove('hidden');
        clearTimeout(advSaveTimer);
        advSaveTimer = setTimeout(() => { bar.className = 'adv-status-bar opacity-0'; txt.classList.add('hidden'); }, 3000);
    }

    function setAdvReadState(state) {
        const loading = byId('adv-loading'), error = byId('adv-read-error'), rows = byId('adv-rows');
        if (loading) loading.hidden = state !== 'loading';
        if (error) error.hidden = state !== 'error';
        rows?.classList.toggle('hidden', state !== 'ready');
        if (state !== 'ready') document.querySelectorAll('#adv-rows input, #adv-rows select').forEach(el => { el.disabled = true; });
    }

    function clearAdvStatus(busy) {
        clearTimeout(advSaveTimer);
        const status = byId('adv-status-msg'), bar = byId('adv-status-bar');
        if (status) { status.textContent = ''; status.classList.add('hidden'); status.setAttribute('aria-busy', String(busy)); }
        if (bar) bar.className = 'adv-status-bar opacity-0';
    }

    function invalidateAdvRead(planGuid) {
        ++advRead;
        const field = document.activeElement;
        if (advActive && advGuid === planGuid && field?.matches('#adv-rows input, #adv-rows select, #adv-plan-select')) {
            advRefreshFocus = { guid: planGuid, field };
        }
        advGuid = planGuid;
        advParams = null;
        catalog.fillPlanSelect('adv-plan-select', advGuid, null);
        advFailures.clear();
        clearAdvStatus(catalog.planWrites(pendingSliders, advGuid).length > 0 || catalog.planWrites(advWrites, advGuid).length > 0);
        setAdvReadState('loading');
    }

    async function loadAdvParams(planGuid, afterFailure = false) {
        if (!advActive) return;
        invalidateAdvRead(planGuid || catalog.getActiveGuid());
        if (afterFailure) showAdvStatus(t('adv_save_err'), true);
        const revision = advRead;
        const atStart = [...catalog.planWrites(advWrites, advGuid), ...catalog.planWrites(pendingSliders, advGuid)];
        try {
            const params = await Host.call('getPlanParameters', advGuid ? { planGuid: advGuid } : {});
            if (revision !== advRead) return;
            if (params?.error || !params?.planGuid || (advGuid && params.planGuid !== advGuid)) { setAdvReadState('error'); return; }
            if (!catalog.mergePlanWrites(params, atStart.map(edit => edit.lane || edit))) return loadAdvParams(advGuid, true);
            applyAdvParams(params);
            if (!afterFailure) clearAdvStatus(catalog.planWrites(pendingSliders, advGuid).length > 0 || catalog.planWrites(advWrites, advGuid).length > 0);
        } catch (err) {
            if (revision !== advRead) return;
            setAdvReadState('error');
            console.error('getPlanParameters failed', err);
        }
    }

    function cancelPendingSliders(guid) {
        for (const [key, edit] of pendingSliders) {
            if (guid && edit.latest.planGuid !== guid) continue;
            clearTimeout(edit.timer);
            pendingSliders.delete(key);
        }
    }

    function reconcilePendingSliders() {
        if (!catalog.isReady()) return;
        for (const [key, edit] of pendingSliders) {
            if (!catalog.isListed(edit.latest.planGuid)) { clearTimeout(edit.timer); pendingSliders.delete(key); }
            else if (edit.timer === null) { pendingSliders.delete(key); saveSingleParam(edit.latest); edit.lane = advWrites.get(key); }
        }
    }

    function saveSingleParam(payload) {
        const { planGuid, settingKey } = payload;
        if (advActive && advGuid === planGuid) { advFailures.delete(settingKey); clearAdvStatus(true); }
        void catalog.queuePlanWrite(advWrites, payload, success => {
            if (!advActive || advParams?.planGuid !== planGuid || pendingSliders.has(planGuid + ':' + settingKey)) return;
            if (!success) advFailures.add(settingKey);
            const staged = catalog.planWrites(pendingSliders, planGuid).length;
            if (advFailures.size && !staged) { void loadAdvParams(planGuid, true); return; }
            if (staged || catalog.planWrites(advWrites, planGuid).length) return;
            clearAdvStatus(false);
            showAdvStatus(t('adv_save_ok'), false);
        });
        if (advActive && advGuid === planGuid && advFailures.size && !catalog.planWrites(pendingSliders, planGuid).length) {
            void loadAdvParams(planGuid, true);
        }
    }

    function editedPair(key) {
        if (!advActive || !catalog.isReady() || !advParams || byId('adv-plan-select')?.value !== advParams.planGuid) return null;
        const ac = byId(`adv-${key}-ac`), dc = byId(`adv-${key}-dc`);
        if (!ac || !dc || ac.disabled || dc.disabled) return null;
        return { planGuid: advParams.planGuid, settingKey: key, acValue: +ac.value, dcValue: +dc.value };
    }

    function wireAdvancedUi() {
        if (advWired) return;
        byId('adv-retry')?.addEventListener('click', () => catalog.isReady() ? loadAdvParams(advGuid) : catalog.refresh());
        document.addEventListener('click', e => {
            if (e.target.closest('#adv-toggle-dc') && document.documentElement.dataset.vmHasBattery === 'true') {
                advShowDc = !advShowDc;
                updateDcVisibility();
            }
        });
        document.addEventListener('input', e => {
            const el = e.target;
            const match = el?.tagName === 'INPUT' && el.type === 'range' ? el.id?.match(/^adv-([\w]+)-(ac|dc)$/) : null;
            if (!match || el.disabled || (match[2] === 'dc' && !advShowDc)) return;
            const [, key, side] = match;
            el.style.setProperty('--pct', calcPct(el));
            const valEl = byId(`adv-${key}-${side}-val`);
            if (valEl) valEl.textContent = el.value + (PERCENT_KEYS.has(key) ? '%' : '');
            const payload = editedPair(key);
            if (!payload) return;
            advFailures.delete(key);
            clearAdvStatus(true);
            const id = payload.planGuid + ':' + key;
            clearTimeout(pendingSliders.get(id)?.timer);
            const edit = { latest: payload, timer: null };
            edit.timer = setTimeout(() => { edit.timer = null; reconcilePendingSliders(); }, 600);
            pendingSliders.set(id, edit);
        });
        document.addEventListener('change', e => {
            const el = e.target;
            if (el?.tagName !== 'SELECT') return;
            if (el.id === 'adv-plan-select' && advActive && !el.disabled) {
                if (el.value !== advGuid) cancelPendingSliders(advGuid);
                advFollowActive = el.value === catalog.getActiveGuid();
                void loadAdvParams(el.value);
                return;
            }
            const match = el.id?.match(/^adv-([\w]+)-(ac|dc)$/);
            if (!match || el.disabled || (match[2] === 'dc' && !advShowDc)) return;
            const payload = editedPair(match[1]);
            if (payload) saveSingleParam(payload);
        });
        advWired = true;
    }

    catalog.registerConsumer(CONSUMER_ID, {
        onRefreshStart() { if (advActive) invalidateAdvRead(advGuid); },
        onCatalogReady(plans, activeGuid) {
            const next = advFollowActive && activeGuid ? activeGuid
                : catalog.isListed(advGuid) ? advGuid : activeGuid || plans[0]?.guid || null;
            if (advGuid !== next) {
                advGuid = next;
                advFollowActive = advGuid === activeGuid;
                if (!advActive && advMounted) invalidateAdvRead(advGuid);
            }
            for (const lane of advWrites.values()) if (!catalog.isListed(lane.latest.planGuid)) lane.removed = true;
            reconcilePendingSliders();
            catalog.fillPlanSelect('adv-plan-select', advGuid || activeGuid, advParams);
            if (advActive) void loadAdvParams(advGuid);
        },
        onCatalogError() { if (advActive) setAdvReadState('error'); },
    });

    document.addEventListener('langchanged', () => { if (advMounted) refreshAdvLabels(); });

    if (window.VoltViewLifecycle) {
        const legacyAdvanced = route => route.view === 'power' && route.subviews.power === 'advanced';
        const openCleanup = () => window.ExtraPlansCleanup?.open();
        VoltViewLifecycle.register('advanced-cleanup', {
            matches: route => legacyAdvanced(route) ||
                (route.view === 'power-plans' && route.subviews['power-plans'] === 'advanced' && route.detail === 'cleanup'),
            init() { const btn = byId('btn-clean-extra-plans'); if (btn) { btn.addEventListener('click', openCleanup); btn.disabled = false; } },
            dispose() { byId('btn-clean-extra-plans')?.removeEventListener('click', openCleanup); },
        });
        VoltViewLifecycle.register(CONSUMER_ID, {
            matches: route => legacyAdvanced(route) ||
                (route.view === 'power-plans' && route.subviews['power-plans'] === 'advanced' && route.detail !== 'cleanup'),
            init() { mountAdvancedUi(); wireAdvancedUi(); },
            activate() { advActive = true; catalog.setConsumerActive(CONSUMER_ID, true); mountAdvancedUi(); wireAdvancedUi(); void catalog.refreshIfDirty(); },
            deactivate() { advActive = false; catalog.setConsumerActive(CONSUMER_ID, false); ++advRead; advRefreshFocus = null; },
            dispose() {
                advActive = false;
                catalog.unregisterConsumer(CONSUMER_ID);
                ++advRead;
                cancelPendingSliders();
                advRefreshFocus = null;
                clearTimeout(advSaveTimer);
                advSaveTimer = null;
            },
        });
    }
})();

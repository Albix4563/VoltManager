/**
 * Power plan display/sleep timeouts and brightness editor.
 * Consumes window.VoltPowerCatalog and registers 'power-timeouts' lifecycle.
 */
(function () {
    if (!Host.available) return;
    const catalog = window.VoltPowerCatalog;
    if (!catalog) { console.error('VoltPowerCatalog must be loaded before timeouts.js'); return; }

    const CONSUMER_ID = 'power-timeouts';
    let timeoutMounted = false, timeoutWired = false, timeoutActive = false, timeoutFollowActive = true;
    let timeoutGuid = null, timeoutParams = null, timeoutRead = 0, timeoutSaveTimer = null;
    const timeoutWrites = new Map();

    const byId = id => document.getElementById(id);
    const t = key => (window.I18n?.t ? I18n.t(key) : key);
    const esc = val => (window.VoltDom?.esc ? window.VoltDom.esc(val) : String(val ?? '')
        .replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;').replaceAll("'", '&#39;'));

    function fillTimeoutSelect(id, currentValue) {
        const select = byId(id);
        if (!select) return;
        const base = [0, 60, 120, 300, 600, 900, 1200, 1800, 2700, 3600, 7200, 10800, 14400];
        if (!Number.isInteger(currentValue) || currentValue < 0) { select.innerHTML = ''; select.disabled = true; return; }
        select.disabled = false;
        const values = base.includes(currentValue) ? base : [...base, currentValue].sort((a, b) => a - b);
        select.innerHTML = values.map(v => `<option value="${v}">${esc(catalog.formatTimeout(v))}</option>`).join('');
        select.value = String(currentValue);
    }

    function fillBrightnessSelect(id, value) {
        const select = byId(id);
        if (!select) return;
        if (!Number.isInteger(value) || value < 0 || value > 100) { select.innerHTML = ''; select.disabled = true; return; }
        select.disabled = false;
        select.innerHTML = Array.from({ length: 101 }, (_, pct) => `<option value="${pct}">${pct}%</option>`).join('');
        select.value = String(value);
    }

    function buildCard(prefix, key, icon, cardClass = '', extraAttrs = '') {
        return `<div class="power-timeout-card${cardClass}"${extraAttrs}>
  <div class="power-timeout-card-head"><span aria-hidden="true" class="material-symbols-outlined">${icon}</span><div>
    <p class="text-body-md text-on-surface font-semibold" id="${prefix}-title"></p>
    <p class="text-label-sm text-on-surface-variant mt-1" id="${prefix}-sub"></p></div></div>
  <label class="power-timeout-side"><span class="power-timeout-side-label"><span aria-hidden="true" class="material-symbols-outlined text-[17px]">power</span><span id="${prefix}-ac-label"></span></span>
    <select disabled aria-labelledby="${prefix}-title ${prefix}-ac-label" aria-describedby="${prefix}-sub" class="power-timeout-select" id="${prefix}-ac" data-timeout-key="${key}"></select></label>
  <label class="power-timeout-side timeout-dc-section" data-vm-laptop-only><span class="power-timeout-side-label"><span aria-hidden="true" class="material-symbols-outlined text-[17px]">battery_5_bar</span><span id="${prefix}-dc-label"></span></span>
    <select disabled aria-labelledby="${prefix}-title ${prefix}-dc-label" aria-describedby="${prefix}-sub" class="power-timeout-select" id="${prefix}-dc" data-timeout-key="${key}"></select></label></div>`;
    }

    function mountTimeoutUi() {
        if (timeoutMounted) return;
        const mount = byId('power-timeouts-mount');
        if (!mount) return;
        mount.innerHTML = `
<div class="power-timeout-panel" id="power-timeout-panel">
  <div class="power-timeout-heading">
    <span class="power-timeout-heading-icon"><span aria-hidden="true" class="material-symbols-outlined">schedule</span></span>
    <div><h3 class="text-title-md text-on-surface font-semibold" id="power-timeout-title"></h3>
    <p class="text-label-sm text-on-surface-variant mt-1" id="power-timeout-sub"></p></div>
  </div>
  <div class="power-timeout-toolbar">
    <label class="power-timeout-plan-field"><span class="text-label-sm text-on-surface-variant" id="power-timeout-plan-label"></span>
      <select class="power-timeout-select" id="power-timeout-plan-select"></select></label>
    <span class="text-label-sm text-on-surface-variant" id="power-timeout-plan-note"></span>
  </div>
  <p id="power-timeout-loading" class="text-body-md text-on-surface-variant" role="status"></p>
  <div id="power-timeout-read-error" hidden>
    <p id="power-timeout-error-text" class="text-body-md text-on-surface-variant" role="status"></p>
    <button id="power-timeout-retry" type="button" class="plan-history-action mt-sm"></button>
  </div>
  <div id="power-timeout-fields" hidden><div class="power-timeout-grid">
    ${buildCard('power-timeout-display', 'display', 'desktop_windows')}
    ${buildCard('power-timeout-sleep', 'sleep', 'bedtime')}
    ${buildCard('power-brightness', 'brightness', 'brightness_6', ' power-brightness-card', ' id="power-plan-brightness-card" data-vm-brightness-only data-vm-laptop-only')}
  </div></div>
  <div class="power-timeout-status" id="power-timeout-status" role="status" aria-live="polite"></div>
</div>`;
        timeoutMounted = true;
        refreshTimeoutLabels();
        window.VoltUiReorg?.syncLaptopOnly?.();
    }

    function refreshTimeoutLabels() {
        const map = {
            'power-timeout-title': 'power_timeout_title', 'power-timeout-loading': 'changelog_loading',
            'power-timeout-error-text': 'power_timeout_load_err', 'power-timeout-retry': 'setup_retry',
            'power-timeout-sub': 'power_timeout_sub', 'power-timeout-plan-label': 'power_timeout_plan',
            'power-timeout-plan-note': 'power_timeout_plan_note',
            'power-timeout-display-title': 'power_timeout_display', 'power-timeout-display-sub': 'power_timeout_display_sub',
            'power-timeout-sleep-title': 'power_timeout_sleep', 'power-timeout-sleep-sub': 'power_timeout_sleep_sub',
            'power-brightness-title': 'power_brightness_title', 'power-brightness-sub': 'power_brightness_sub',
        };
        Object.entries(map).forEach(([id, key]) => { const el = byId(id); if (el) el.textContent = t(key); });
        ['power-timeout-display', 'power-timeout-sleep', 'power-brightness'].forEach(prefix => {
            const ac = byId(`${prefix}-ac-label`), dc = byId(`${prefix}-dc-label`);
            if (ac) ac.textContent = t('adv_ac');
            if (dc) dc.textContent = t('adv_dc');
        });
        if (timeoutParams) applyTimeoutParams(timeoutParams);
        catalog.fillPlanSelect('power-timeout-plan-select', timeoutGuid || catalog.getActiveGuid(), timeoutParams);
    }

    function applyTimeoutParams(params) {
        timeoutParams = params;
        timeoutGuid = params.planGuid;
        catalog.fillPlanSelect('power-timeout-plan-select', params.planGuid, params);
        fillTimeoutSelect('power-timeout-display-ac', params.displayTimeoutAc);
        fillTimeoutSelect('power-timeout-display-dc', params.displayTimeoutDc);
        fillTimeoutSelect('power-timeout-sleep-ac', params.sleepTimeoutAc);
        fillTimeoutSelect('power-timeout-sleep-dc', params.sleepTimeoutDc);
        const brightness = byId('power-plan-brightness-card');
        if (brightness) brightness.hidden = params.displayBrightnessAc == null && params.displayBrightnessDc == null;
        fillBrightnessSelect('power-brightness-ac', params.displayBrightnessAc);
        fillBrightnessSelect('power-brightness-dc', params.displayBrightnessDc);
        for (const prefix of ['power-timeout-display', 'power-timeout-sleep', 'power-brightness']) {
            const ac = byId(prefix + '-ac'), dc = byId(prefix + '-dc');
            if (ac && dc && (ac.disabled || dc.disabled)) ac.disabled = dc.disabled = true;
        }
        window.VoltUiReorg?.syncLaptopOnly?.();
    }

    function showTimeoutStatus(message, isError) {
        const el = byId('power-timeout-status');
        if (!el) return;
        el.textContent = message || '';
        el.className = 'power-timeout-status ' + (isError ? 'is-error' : 'is-ok');
        clearTimeout(timeoutSaveTimer);
        timeoutSaveTimer = setTimeout(() => { el.textContent = ''; el.className = 'power-timeout-status'; }, 3200);
    }

    function setTimeoutReadState(state) {
        const ready = state === 'ready';
        const fields = byId('power-timeout-fields'), loading = byId('power-timeout-loading'), err = byId('power-timeout-read-error');
        if (fields) fields.hidden = !ready;
        if (loading) loading.hidden = state !== 'loading';
        if (err) err.hidden = state !== 'error';
        if (!ready) document.querySelectorAll('[data-timeout-key]').forEach(el => { el.disabled = true; });
    }

    function clearTimeoutStatus(busy) {
        clearTimeout(timeoutSaveTimer);
        const status = byId('power-timeout-status');
        if (!status) return;
        status.textContent = '';
        status.className = 'power-timeout-status';
        status.setAttribute('aria-busy', String(busy));
    }

    function invalidateTimeoutRead(planGuid) {
        ++timeoutRead;
        timeoutGuid = planGuid;
        timeoutParams = null;
        clearTimeoutStatus(catalog.planWrites(timeoutWrites, timeoutGuid).length > 0);
        catalog.fillPlanSelect('power-timeout-plan-select', timeoutGuid, null);
        setTimeoutReadState('loading');
    }

    async function loadTimeoutParams(planGuid, afterFailure = false) {
        if (!timeoutActive) return;
        invalidateTimeoutRead(planGuid || catalog.getActiveGuid());
        if (afterFailure) showTimeoutStatus(t('power_timeout_save_err'), true);
        const revision = timeoutRead, atStart = catalog.planWrites(timeoutWrites, timeoutGuid);
        try {
            const params = await Host.call('getPlanTimeouts', timeoutGuid ? { planGuid: timeoutGuid } : {});
            if (revision !== timeoutRead) return;
            if (params?.error || !params?.planGuid || (timeoutGuid && params.planGuid !== timeoutGuid)) {
                setTimeoutReadState('error');
                return;
            }
            if (!catalog.mergePlanWrites(params, atStart)) return loadTimeoutParams(timeoutGuid, true);
            applyTimeoutParams(params);
            setTimeoutReadState('ready');
            if (!afterFailure && catalog.planWrites(timeoutWrites, timeoutGuid).length) clearTimeoutStatus(true);
        } catch (err) {
            if (revision !== timeoutRead) return;
            setTimeoutReadState('error');
            console.error('getPlanTimeouts failed', err);
        }
    }

    function saveTimeoutParam(key) {
        const guid = timeoutParams?.planGuid;
        if (!timeoutActive || !catalog.isReady() || !guid || byId('power-timeout-plan-select')?.value !== guid) return;
        const prefix = key === 'brightness' ? 'power-brightness' : `power-timeout-${key}`;
        const ac = byId(`${prefix}-ac`), dc = byId(`${prefix}-dc`);
        if (!ac || !dc || ac.disabled || dc.disabled) return;
        const settingKey = key === 'brightness' ? 'displayBrightness' : key === 'display' ? 'displayTimeout' : 'sleepTimeout';
        const acValue = Number(ac.value), dcValue = Number(dc.value);
        timeoutParams[settingKey + 'Ac'] = acValue;
        timeoutParams[settingKey + 'Dc'] = dcValue;
        clearTimeoutStatus(true);
        void catalog.queuePlanWrite(timeoutWrites, { planGuid: guid, settingKey, acValue, dcValue }, success => {
            if (!timeoutActive || timeoutParams?.planGuid !== guid) return;
            if (!success) { void loadTimeoutParams(guid, true); return; }
            if (catalog.planWrites(timeoutWrites, guid).length) return;
            clearTimeoutStatus(false);
            showTimeoutStatus(t('power_timeout_saved'), false);
        });
    }

    function onChange(e) {
        const el = e.target;
        if (el?.id === 'power-timeout-plan-select' && timeoutActive && !el.disabled) {
            timeoutFollowActive = el.value === catalog.getActiveGuid();
            void loadTimeoutParams(el.value);
            return;
        }
        const key = el?.dataset?.timeoutKey;
        if (el?.disabled || (el?.id?.endsWith('-dc') && document.documentElement.dataset.vmHasBattery !== 'true')) return;
        if (key === 'display' || key === 'sleep' || key === 'brightness') saveTimeoutParam(key);
    }

    function wireTimeoutUi() {
        if (timeoutWired) return;
        byId('power-timeout-retry')?.addEventListener('click', () =>
            catalog.isReady() ? loadTimeoutParams(timeoutGuid) : catalog.refresh());
        document.addEventListener('change', onChange);
        timeoutWired = true;
    }

    catalog.registerConsumer(CONSUMER_ID, {
        onRefreshStart() { if (timeoutActive) invalidateTimeoutRead(timeoutGuid); },
        onCatalogReady(plans, activeGuid) {
            const next = timeoutFollowActive && activeGuid ? activeGuid
                : catalog.isListed(timeoutGuid) ? timeoutGuid : activeGuid || plans[0]?.guid || null;
            if (timeoutGuid !== next) {
                timeoutGuid = next;
                timeoutFollowActive = timeoutGuid === activeGuid;
                if (!timeoutActive && timeoutMounted) invalidateTimeoutRead(timeoutGuid);
            }
            for (const lane of timeoutWrites.values()) if (!catalog.isListed(lane.latest.planGuid)) lane.removed = true;
            catalog.fillPlanSelect('power-timeout-plan-select', timeoutGuid || activeGuid, timeoutParams);
            if (timeoutActive) void loadTimeoutParams(timeoutGuid);
        },
        onCatalogError() { if (timeoutActive) setTimeoutReadState('error'); },
    });

    document.addEventListener('langchanged', () => { if (timeoutMounted) refreshTimeoutLabels(); });

    if (window.VoltViewLifecycle) {
        VoltViewLifecycle.register(CONSUMER_ID, {
            matches: route => route.view === 'power-plans' && route.subviews['power-plans'] === 'source' && route.detail !== 'battery',
            init() { mountTimeoutUi(); wireTimeoutUi(); },
            activate() {
                timeoutActive = true;
                catalog.setConsumerActive(CONSUMER_ID, true);
                mountTimeoutUi();
                wireTimeoutUi();
                void catalog.refreshIfDirty();
            },
            deactivate() { timeoutActive = false; catalog.setConsumerActive(CONSUMER_ID, false); ++timeoutRead; },
            dispose() {
                timeoutActive = false;
                catalog.unregisterConsumer(CONSUMER_ID);
                ++timeoutRead;
                clearTimeout(timeoutSaveTimer);
                timeoutSaveTimer = null;
            },
        });
    }
})();

/**
 * Advanced power plan parameters and read-only system memory status.
 */
(function () {
    if (!Host.available) return;

    // ── State ──────────────────────────────────────────────────────────────────
    let advMounted       = false;
    let timeoutMounted   = false;
    let ramMounted       = false;
    let advWired         = false;
    let timeoutWired     = false;
    let advParams        = null;   // current PlanParameterSet from backend
    let timeoutParams    = null;   // current PowerPlanTimeoutSet from backend
    let advSaveTimer     = null;
    let timeoutSaveTimer = null;
    // The selection outlives the read. A catalog refresh must not pick the active
    // plan again while an explicitly selected plan is still loading.
    let advGuid = null, timeoutGuid = null;
    let advRead = 0, timeoutRead = 0, catalogRead = 0;
    let catalogReady = false;
    let catalogWaiters = null; // Only unsent edits waiting for the newest list.
    const advWrites = new Map(), timeoutWrites = new Map();
    const advFailures = new Set();
    const pendingSliders = new Map(); // Debounced input belongs to its captured GUID + setting, not a read.
    let advRefreshFocus = null;
    let ramSession       = null;   // Owns polling for this visible visit to the RAM panel.
    const ramPending     = new Set(); // Unsettled bridge calls, keyed by their session.
    let advShowDc        = false;  // whether to show battery (DC) column
    let powerPlans       = [];
    let activePlanGuid   = null;
    let timeoutFollowActive = true;
    let advFollowActive = true;
    let timeoutActive = false;
    let advActive = false;

    // ── i18n ──────────────────────────────────────────────────────────────────
    function t(key) {
        return window.I18n && I18n.t ? I18n.t(key) : key;
    }

    function esc(v) {
        const d = document.createElement('div');
        d.textContent = v == null ? '' : String(v);
        return d.innerHTML;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // PLAN CATALOG + DISPLAY/SLEEP TIMEOUTS
    // ══════════════════════════════════════════════════════════════════════════

    async function refreshPlanCatalog() {
        const revision = ++catalogRead;
        // A visible selector and its controls are one snapshot. Do not expose
        // yesterday's values while Windows is identifying today's plans.
        catalogReady = false;
        catalogWaiters ??= [];
        if (timeoutActive) invalidateTimeoutRead(timeoutGuid);
        if (advActive) invalidateAdvRead(advGuid);
        try {
            const plans = await Host.call('listPowerPlans');
            if (revision !== catalogRead) return powerPlans;
            powerPlans = Array.isArray(plans) ? plans : [];
            const active = powerPlans.find(p => p && p.isActive);
            activePlanGuid = active?.guid || null;
            catalogReady = true;
            const listed = guid => powerPlans.some(plan => plan.guid === guid);
            const choose = (guid, follow) => follow && activePlanGuid ? activePlanGuid :
                listed(guid) ? guid : activePlanGuid || powerPlans[0]?.guid || null;
            const nextTimeout = choose(timeoutGuid, timeoutFollowActive);
            const nextAdv = choose(advGuid, advFollowActive);
            if (timeoutGuid !== nextTimeout) {
                timeoutGuid = nextTimeout;
                timeoutFollowActive = timeoutGuid === activePlanGuid;
                if (!timeoutActive && timeoutMounted) invalidateTimeoutRead(timeoutGuid);
            }
            if (advGuid !== nextAdv) {
                advGuid = nextAdv;
                advFollowActive = advGuid === activePlanGuid;
                if (!advActive && advMounted) invalidateAdvRead(advGuid);
            }
            for (const edits of [timeoutWrites, advWrites])
                for (const lane of edits.values()) if (!listed(lane.latest.planGuid)) lane.removed = true;
            reconcilePendingSliders();
            fillPlanSelect('power-timeout-plan-select', timeoutGuid || activePlanGuid);
            fillPlanSelect('adv-plan-select', advGuid || activePlanGuid);
            if (timeoutActive) void loadTimeoutParams(timeoutGuid);
            if (advActive) void loadAdvParams(advGuid);
            return powerPlans;
        } catch (err) {
            if (revision !== catalogRead) return powerPlans;
            if (timeoutActive) setTimeoutReadState('error');
            if (advActive) setAdvReadState('error');
            console.error('listPowerPlans failed', err);
            return powerPlans;
        } finally {
            if (revision === catalogRead) {
                const waiting = catalogWaiters;
                catalogWaiters = null;
                waiting.forEach(resume => resume());
            }
        }
    }

    function planLabel(plan) {
        if (!plan) return '';
        const name = plan.name || plan.planId || plan.guid || '';
        return name + (plan.isActive ? ' · ' + t('power_plan_active') : '');
    }

    function fillPlanSelect(id, selectedGuid) {
        const select = document.getElementById(id);
        if (!select) return;
        const wanted = selectedGuid || activePlanGuid || powerPlans[0]?.guid;
        const plans = [...powerPlans];
        const params = id === 'adv-plan-select' ? advParams : timeoutParams;
        if (!plans.length && wanted && params?.planGuid === wanted) {
            // An empty catalog may still be accompanied by a confirmed active-plan read.
            plans.push({ guid: wanted, name: params.planName });
        }
        select.innerHTML = '';
        plans.forEach(plan => {
            const option = document.createElement('option');
            option.value = plan.guid;
            option.textContent = planLabel(plan);
            select.appendChild(option);
        });
        if (wanted) select.value = wanted;
        select.disabled = !catalogReady || !select.options.length;
    }

    // The native setter writes both indexes and verifies them before replying.
    // Keep at most one call and one newest user intention per GUID/setting.
    // A client-side deadline cannot cancel a Windows write; never let one
    // release the next write. Other plans and parameters do not share this lane.
    async function queuePlanWrite(writes, payload, settled) {
        const key = payload.planGuid + ':' + payload.settingKey;
        let lane = writes.get(key);
        if (lane) { lane.latest = payload; return; }
        lane = { latest: payload, failed: false, removed: false };
        writes.set(key, lane);
        for (;;) {
            const sent = lane.latest;
            let success = false;
            try {
                success = (await Host.call('setPlanParameter', sent, { timeoutMs: 0 }))?.success === true;
            } catch (_) { /* A rejected write is reconciled from the host below. */ }
            if (sent !== lane.latest) {
                // A concurrent catalog update can remove this plan while the
                // first write is executing. Do not send its queued successor
                // until the newest list still identifies the same plan.
                while (catalogWaiters) await new Promise(resume => catalogWaiters.push(resume));
                if (catalogReady && !lane.removed) continue;
            }
            lane.failed = !success || sent !== lane.latest;
            writes.delete(key);
            settled(!lane.failed);
            return;
        }
    }

    function planWrites(writes, guid) {
        return [...writes.values()].filter(lane => !guid || lane.latest.planGuid === guid);
    }

    // A read may snapshot the old values while a write is still being verified.
    // Merge only the exact pending pair, keeping all other controls available.
    // If that write failed during the read, get its actual (possibly partial)
    // native result instead of restoring a snapshot taken before the rejection.
    function mergePlanWrites(params, lanes) {
        for (const lane of lanes) {
            const { planGuid, settingKey, acValue, dcValue } = lane.latest;
            if (params.planGuid !== planGuid) continue;
            if (lane.failed) return false;
            const available = v => Number.isInteger(v) && v >= 0 && (settingKey !== 'displayBrightness' || v <= 100);
            if (available(params[settingKey + 'Ac']) && available(params[settingKey + 'Dc'])) {
                params[settingKey + 'Ac'] = acValue;
                params[settingKey + 'Dc'] = dcValue;
            }
        }
        return true;
    }

    function formatTimeout(seconds) {
        const value = Math.max(0, Number(seconds) || 0);
        if (value === 0) return t('power_timeout_never');
        if (value % 3600 === 0) {
            const hours = value / 3600;
            return t(hours === 1 ? 'power_timeout_hour' : 'power_timeout_hours').replace('{n}', hours);
        }
        if (value % 60 === 0) {
            const minutes = value / 60;
            return t(minutes === 1 ? 'power_timeout_minute' : 'power_timeout_minutes').replace('{n}', minutes);
        }
        return t('power_timeout_seconds').replace('{n}', value);
    }

    function fillTimeoutSelect(id, currentValue) {
        const select = document.getElementById(id);
        if (!select) return;
        const base = [0, 60, 120, 300, 600, 900, 1200, 1800, 2700, 3600, 7200, 10800, 14400];
        if (!Number.isInteger(currentValue) || currentValue < 0) {
            select.innerHTML = '';
            select.disabled = true;
            return;
        }
        select.disabled = false;
        const value = currentValue;
        const values = base.includes(value) ? base : [...base, value].sort((a, b) => a - b);
        select.innerHTML = values.map(v => `<option value="${v}">${esc(formatTimeout(v))}</option>`).join('');
        select.value = String(value);
    }

    function mountTimeoutUi() {
        if (timeoutMounted) return;
        const mount = document.getElementById('power-timeouts-mount');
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
      <select class="power-timeout-select" id="power-timeout-plan-select"></select>
    </label>
    <span class="text-label-sm text-on-surface-variant" id="power-timeout-plan-note"></span>
  </div>
  <p id="power-timeout-loading" class="text-body-md text-on-surface-variant" role="status"></p>
  <div id="power-timeout-read-error" hidden>
    <p id="power-timeout-error-text" class="text-body-md text-on-surface-variant" role="status"></p>
    <button id="power-timeout-retry" type="button" class="plan-history-action mt-sm"></button>
  </div>
  <div id="power-timeout-fields" hidden><div class="power-timeout-grid">
    ${buildTimeoutCard('display','desktop_windows')}
    ${buildTimeoutCard('sleep','bedtime')}
    ${buildBrightnessCard()}
  </div></div>
  <div class="power-timeout-status" id="power-timeout-status" role="status" aria-live="polite"></div>
</div>`;
        timeoutMounted = true;
        refreshTimeoutLabels();
        checkBatteryPresence();
        window.VoltUiReorg?.syncLaptopOnly?.();
    }

    function buildTimeoutCard(key, icon) {
        return `<div class="power-timeout-card">
  <div class="power-timeout-card-head"><span aria-hidden="true" class="material-symbols-outlined">${icon}</span><div>
    <p class="text-body-md text-on-surface font-semibold" id="power-timeout-${key}-title"></p>
    <p class="text-label-sm text-on-surface-variant mt-1" id="power-timeout-${key}-sub"></p>
  </div></div>
  <label class="power-timeout-side"><span class="power-timeout-side-label"><span aria-hidden="true" class="material-symbols-outlined text-[17px]">power</span><span id="power-timeout-${key}-ac-label"></span></span>
    <select disabled aria-labelledby="power-timeout-${key}-title power-timeout-${key}-ac-label" aria-describedby="power-timeout-${key}-sub" class="power-timeout-select" id="power-timeout-${key}-ac" data-timeout-key="${key}"></select></label>
  <label class="power-timeout-side timeout-dc-section" data-vm-laptop-only><span class="power-timeout-side-label"><span aria-hidden="true" class="material-symbols-outlined text-[17px]">battery_5_bar</span><span id="power-timeout-${key}-dc-label"></span></span>
    <select disabled aria-labelledby="power-timeout-${key}-title power-timeout-${key}-dc-label" aria-describedby="power-timeout-${key}-sub" class="power-timeout-select" id="power-timeout-${key}-dc" data-timeout-key="${key}"></select></label>
</div>`;
    }

    function buildBrightnessCard() {
        return `<div class="power-timeout-card power-brightness-card" id="power-plan-brightness-card" data-vm-brightness-only data-vm-laptop-only>
  <div class="power-timeout-card-head"><span aria-hidden="true" class="material-symbols-outlined">brightness_6</span><div>
    <p class="text-body-md text-on-surface font-semibold" id="power-brightness-title"></p>
    <p class="text-label-sm text-on-surface-variant mt-1" id="power-brightness-sub"></p>
  </div></div>
  <label class="power-timeout-side"><span class="power-timeout-side-label"><span aria-hidden="true" class="material-symbols-outlined text-[17px]">power</span><span id="power-brightness-ac-label"></span></span>
    <select disabled aria-labelledby="power-brightness-title power-brightness-ac-label" aria-describedby="power-brightness-sub" class="power-timeout-select" id="power-brightness-ac" data-timeout-key="brightness"></select></label>
  <label class="power-timeout-side timeout-dc-section" data-vm-laptop-only><span class="power-timeout-side-label"><span aria-hidden="true" class="material-symbols-outlined text-[17px]">battery_5_bar</span><span id="power-brightness-dc-label"></span></span>
    <select disabled aria-labelledby="power-brightness-title power-brightness-dc-label" aria-describedby="power-brightness-sub" class="power-timeout-select" id="power-brightness-dc" data-timeout-key="brightness"></select></label>
</div>`;
    }

    function fillBrightnessSelect(id, value) {
        const select = document.getElementById(id);
        if (!select) return;
        if (!Number.isInteger(value) || value < 0 || value > 100) {
            select.innerHTML = '';
            select.disabled = true;
            return;
        }
        select.disabled = false;
        select.innerHTML = Array.from({ length: 101 }, (_, percent) =>
            `<option value="${percent}">${percent}%</option>`).join('');
        select.value = String(value);
    }

    function refreshTimeoutLabels() {
        const map = {
            'power-timeout-title': 'power_timeout_title',
            'power-timeout-loading': 'changelog_loading',
            'power-timeout-error-text': 'power_timeout_load_err',
            'power-timeout-retry': 'setup_retry',
            'power-timeout-sub': 'power_timeout_sub',
            'power-timeout-plan-label': 'power_timeout_plan',
            'power-timeout-plan-note': 'power_timeout_plan_note',
            'power-timeout-display-title': 'power_timeout_display',
            'power-timeout-display-sub': 'power_timeout_display_sub',
            'power-timeout-sleep-title': 'power_timeout_sleep',
            'power-timeout-sleep-sub': 'power_timeout_sleep_sub',
            'power-brightness-title': 'power_brightness_title',
            'power-brightness-sub': 'power_brightness_sub',
        };
        Object.entries(map).forEach(([id, key]) => {
            const el = document.getElementById(id);
            if (el) el.textContent = t(key);
        });
        ['display','sleep'].forEach(key => {
            const ac = document.getElementById(`power-timeout-${key}-ac-label`);
            const dc = document.getElementById(`power-timeout-${key}-dc-label`);
            if (ac) ac.textContent = t('adv_ac');
            if (dc) dc.textContent = t('adv_dc');
        });
        ['ac', 'dc'].forEach(side => {
            const label = document.getElementById(`power-brightness-${side}-label`);
            if (label) label.textContent = t(side === 'ac' ? 'adv_ac' : 'adv_dc');
        });
        if (timeoutParams) applyTimeoutParams(timeoutParams);
        fillPlanSelect('power-timeout-plan-select', timeoutGuid || activePlanGuid);
    }

    function applyTimeoutParams(params) {
        timeoutParams = params;
        timeoutGuid = params.planGuid;
        fillPlanSelect('power-timeout-plan-select', params.planGuid);
        fillTimeoutSelect('power-timeout-display-ac', params.displayTimeoutAc);
        fillTimeoutSelect('power-timeout-display-dc', params.displayTimeoutDc);
        fillTimeoutSelect('power-timeout-sleep-ac', params.sleepTimeoutAc);
        fillTimeoutSelect('power-timeout-sleep-dc', params.sleepTimeoutDc);
        const brightness = document.getElementById('power-plan-brightness-card');
        if (brightness) brightness.hidden = params.displayBrightnessAc == null && params.displayBrightnessDc == null;
        fillBrightnessSelect('power-brightness-ac', params.displayBrightnessAc);
        fillBrightnessSelect('power-brightness-dc', params.displayBrightnessDc);
        // The native setter accepts an AC/DC pair. Never substitute another
        // source's value for one the host couldn't read.
        for (const prefix of ['power-timeout-display', 'power-timeout-sleep', 'power-brightness']) {
            const ac = document.getElementById(prefix + '-ac'), dc = document.getElementById(prefix + '-dc');
            if (ac && dc && (ac.disabled || dc.disabled)) ac.disabled = dc.disabled = true;
        }
        window.VoltUiReorg?.syncLaptopOnly?.();
    }

    function showTimeoutStatus(message, isError) {
        const el = document.getElementById('power-timeout-status');
        if (!el) return;
        el.textContent = message || '';
        el.className = 'power-timeout-status ' + (isError ? 'is-error' : 'is-ok');
        clearTimeout(timeoutSaveTimer);
        timeoutSaveTimer = setTimeout(() => {
            el.textContent = '';
            el.className = 'power-timeout-status';
        }, 3200);
    }

    function setTimeoutReadState(state) {
        const ready = state === 'ready';
        document.getElementById('power-timeout-fields').hidden = !ready;
        document.getElementById('power-timeout-loading').hidden = state !== 'loading';
        document.getElementById('power-timeout-read-error').hidden = state !== 'error';
        if (!ready) document.querySelectorAll('[data-timeout-key]').forEach(el => { el.disabled = true; });
    }

    function clearTimeoutStatus(busy) {
        clearTimeout(timeoutSaveTimer);
        const status = document.getElementById('power-timeout-status');
        status.textContent = '';
        status.className = 'power-timeout-status';
        status.setAttribute('aria-busy', String(busy));
    }

    function invalidateTimeoutRead(planGuid) {
        ++timeoutRead;
        timeoutGuid = planGuid;
        timeoutParams = null;
        clearTimeoutStatus(planWrites(timeoutWrites, timeoutGuid).length > 0);
        fillPlanSelect('power-timeout-plan-select', timeoutGuid);
        setTimeoutReadState('loading');
    }

    async function loadTimeoutParams(planGuid, afterFailure = false) {
        if (!timeoutActive) return;
        invalidateTimeoutRead(planGuid || activePlanGuid);
        if (afterFailure) showTimeoutStatus(t('power_timeout_save_err'), true);
        const revision = timeoutRead, atStart = planWrites(timeoutWrites, timeoutGuid);
        try {
            const params = await Host.call('getPlanTimeouts', timeoutGuid ? { planGuid: timeoutGuid } : {});
            if (revision !== timeoutRead) return;
            if (params?.error || !params?.planGuid || (timeoutGuid && params.planGuid !== timeoutGuid)) {
                setTimeoutReadState('error');
                return;
            }
            if (!mergePlanWrites(params, atStart)) return loadTimeoutParams(timeoutGuid, true);
            applyTimeoutParams(params);
            setTimeoutReadState('ready');
            if (!afterFailure && planWrites(timeoutWrites, timeoutGuid).length) clearTimeoutStatus(true);
        } catch (err) {
            if (revision !== timeoutRead) return;
            setTimeoutReadState('error');
            console.error('getPlanTimeouts failed', err);
        }
    }

    function saveTimeoutParam(key) {
        const guid = timeoutParams?.planGuid;
        if (!timeoutActive || !catalogReady || !guid || document.getElementById('power-timeout-plan-select').value !== guid) return;
        const prefix = key === 'brightness' ? 'power-brightness' : `power-timeout-${key}`;
        const ac = document.getElementById(`${prefix}-ac`);
        const dc = document.getElementById(`${prefix}-dc`);
        if (!ac || !dc || ac.disabled || dc.disabled) return;
        const settingKey = key === 'brightness' ? 'displayBrightness' : key === 'display' ? 'displayTimeout' : 'sleepTimeout';
        const acValue = Number(ac.value), dcValue = Number(dc.value);
        // A relabel rebuilds both selects from this model, including edits
        // awaiting their turn. Never roll the other source back to an old ack.
        timeoutParams[settingKey + 'Ac'] = acValue;
        timeoutParams[settingKey + 'Dc'] = dcValue;
        clearTimeoutStatus(true);
        void queuePlanWrite(timeoutWrites, { planGuid: guid, settingKey, acValue, dcValue }, success => {
            if (!timeoutActive || timeoutParams?.planGuid !== guid) return;
            if (!success) { void loadTimeoutParams(guid, true); return; }
            if (planWrites(timeoutWrites, guid).length) return;
            clearTimeoutStatus(false);
            showTimeoutStatus(t('power_timeout_saved'), false);
        });
    }

    function wireTimeoutUi() {
        if (timeoutWired) return;
        document.getElementById('power-timeout-retry')?.addEventListener('click', () =>
            catalogReady ? loadTimeoutParams(timeoutGuid) : refreshPlanCatalog());
        document.addEventListener('change', e => {
            const el = e.target;
            if (el?.id === 'power-timeout-plan-select' && timeoutActive && !el.disabled) {
                timeoutFollowActive = el.value === activePlanGuid;
                loadTimeoutParams(el.value);
                return;
            }
            const key = el?.dataset?.timeoutKey;
            if (el?.disabled || (el?.id?.endsWith('-dc') && document.documentElement.dataset.vmHasBattery !== 'true')) return;
            if (key === 'display' || key === 'sleep' || key === 'brightness') saveTimeoutParam(key);
        });
        timeoutWired = true;
    }

    function activateTimeoutPanel() {
        mountTimeoutUi();
        wireTimeoutUi();
        void refreshPlanCatalog();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // ADVANCED PARAMS — mount / render / wire
    // ══════════════════════════════════════════════════════════════════════════

    function mountAdvancedUi() {
        const mount = document.getElementById('vm-power-advanced') || document.getElementById('advanced-params-mount');
        if (!mount) return;
        // The shell supplies both persistent tabpanels before this lazy module
        // mounts. Attach each existing editor group once, never on tab selection.
        const indexRows = mount.querySelector(':scope > #adv-rows');
        let panel = document.getElementById('adv-panel');
        if (!panel) {
            mount.insertAdjacentHTML('beforeend', buildAdvHtml());
            panel = document.getElementById('adv-panel');
        } else if (panel.parentElement !== mount) mount.appendChild(panel);
        if (indexRows) {
            const rows = panel.querySelector('#adv-rows');
            const groups = Array.from(rows.children);
            Array.from(indexRows.children).forEach((pane, i) => pane.appendChild(groups[i]));
            rows.replaceWith(indexRows);
        }
        if (advMounted) return;
        mount.querySelectorAll('.adv-slider').forEach((el) => {
            const min = Number(el.min) || 0;
            const max = Number(el.max) || 100;
            const val = Number(el.value) || 0;
            const pct = max > min ? Math.round((val - min) / (max - min) * 100) : 0;
            el.style.setProperty('--pct', pct + '%');
        });
        advMounted = true;
        refreshAdvLabels();
        checkBatteryPresence();
    }

    function buildAdvHtml() {
        const boostOptions = [0,1,2,3,4,5,6].map(v => ({v, k:`adv_boost_${v}`}));
        const pcieOptions = [{v:0,k:'adv_pcie_0'},{v:1,k:'adv_pcie_1'},{v:2,k:'adv_pcie_2'}];
        const diskOptions = [
            {v:0,k:'power_timeout_never'}, {v:60,k:'adv_disk_1m'}, {v:300,k:'adv_disk_5m'},
            {v:600,k:'adv_disk_10m'}, {v:1200,k:'adv_disk_20m'}, {v:1800,k:'adv_disk_30m'}, {v:3600,k:'adv_disk_60m'}
        ];
        const wakeOptions = [{v:0,k:'adv_wake_0'},{v:1,k:'adv_wake_1'},{v:2,k:'adv_wake_2'}];
        return `
<div class="adv-panel relative z-10" id="adv-panel">
  <p class="text-body-md text-on-surface-variant mb-md" id="adv-sub-text"></p>
  <div class="adv-toolbar mb-md">
    <label class="adv-plan-field"><span class="text-label-sm text-on-surface-variant" id="adv-plan-label"></span>
      <select class="adv-plan-select" id="adv-plan-select"></select>
    </label>
    <div class="flex items-center gap-sm" id="adv-toggle-dc-row" data-vm-laptop-only>
      <button type="button" class="mini-toggle cursor-pointer" id="adv-toggle-dc" data-on="false" role="switch" aria-checked="false" aria-labelledby="adv-show-dc-label"><span class="mini-toggle-knob"></span></button>
      <span class="text-body-sm text-on-surface" id="adv-show-dc-label"></span>
    </div>
  </div>
  <div class="adv-status-bar opacity-0" id="adv-status-bar"></div>
  <p class="text-label-sm text-on-surface-variant mt-1 mb-md hidden" id="adv-status-msg" role="status"></p>
  <p id="adv-loading" class="text-body-md text-on-surface-variant" role="status" data-adv-i18n="changelog_loading"></p>
  <div id="adv-read-error" hidden>
    <p class="text-body-md text-on-surface-variant" role="status" data-adv-i18n="adv_load_err"></p>
    <button id="adv-retry" type="button" class="plan-history-action mt-sm" data-adv-i18n="setup_retry"></button>
  </div>
  <div class="hidden" id="adv-rows">
    ${buildAdvGroup('developer_board','adv_group_cpu','adv_group_cpu_sub', `
      ${buildParamRow('processorMin', 'slider', 0, 100)}
      ${buildParamRow('processorMax', 'slider', 0, 100)}
      ${buildParamRow('processorEpp', 'slider', 0, 100)}
      ${buildParamRow('boostMode', 'select', 0, 6, boostOptions)}
      ${buildParamRow('coreParkingMin', 'slider', 0, 100)}`)}
    ${buildAdvGroup('memory_alt','adv_group_devices','adv_group_devices_sub', `
      ${buildParamRow('pcieLinkState', 'select', 0, 2, pcieOptions)}
      ${buildParamRow('diskIdle', 'select', 0, 3600, diskOptions)}
      ${buildParamRow('wakeTimers', 'select', 0, 2, wakeOptions)}`)}
  </div>
</div>`;
    }

    function buildAdvGroup(icon, titleKey, subKey, content) {
        return `<section class="adv-group">
  <div class="adv-group-head"><span aria-hidden="true" class="adv-group-icon material-symbols-outlined">${icon}</span><div>
    <p class="adv-group-title" data-adv-i18n="${titleKey}"></p><p class="adv-group-sub" data-adv-i18n="${subKey}"></p>
  </div></div>${content}</section>`;
    }

    function buildParamRow(key, type, min, max, options = []) {
        const source = side => {
            const id = `adv-${key}-${side}`;
            const name = `aria-labelledby="adv-lbl-${key} adv-${side}-tag-${key}" aria-describedby="adv-sub-${key}"`;
            const control = type === 'slider'
                ? `<input disabled type="range" class="adv-slider" id="${id}" min="${min}" max="${max}" ${name}>
                   <span class="adv-slider-val" id="${id}-val"></span>`
                : `<select disabled class="adv-select" id="${id}" ${name}>
                   ${options.map(o => `<option value="${o.v}" id="adv-opt-${key}-${side}-${o.v}"></option>`).join('')}</select>`;
            return `<div${side === 'dc' ? ` class="adv-dc-section hidden" id="adv-dc-section-${key}"` : ''}>
              <span class="adv-col-tag adv-col-${side}" id="adv-${side}-tag-${key}"></span>
              <div id="adv-control-${key}-${side}"><div class="adv-slider-wrap">${control}</div></div>
              <span hidden class="text-label-sm text-on-surface-variant" id="adv-unavailable-${key}-${side}" data-adv-i18n="plan_value_unavailable"></span>
            </div>`;
        };
        return `<div class="adv-param-row" id="adv-row-${key}">
          <div class="flex items-start justify-between gap-md mb-sm"><div>
            <p class="text-body-md text-on-surface font-semibold" id="adv-lbl-${key}"></p>
            <p class="text-label-sm text-on-surface-variant mt-1" id="adv-sub-${key}"></p>
          </div></div>
          <div class="space-y-sm">${source('ac')}${source('dc')}</div>
        </div>`;
    }

    function refreshAdvLabels() {
        const map = {
            'adv-sub-text': 'adv_sub',
            'adv-plan-label': 'adv_plan_editing',
            'adv-show-dc-label': 'adv_show_dc',
            'adv-lbl-processorMin': 'adv_proc_min', 'adv-sub-processorMin': 'adv_proc_min_sub',
            'adv-lbl-processorMax': 'adv_proc_max', 'adv-sub-processorMax': 'adv_proc_max_sub',
            'adv-lbl-processorEpp': 'adv_epp', 'adv-sub-processorEpp': 'adv_epp_sub',
            'adv-lbl-boostMode': 'adv_boost', 'adv-sub-boostMode': 'adv_boost_sub',
            'adv-lbl-coreParkingMin': 'adv_core_parking', 'adv-sub-coreParkingMin': 'adv_core_parking_sub',
            'adv-lbl-pcieLinkState': 'adv_pcie', 'adv-sub-pcieLinkState': 'adv_pcie_sub',
            'adv-lbl-diskIdle': 'adv_disk', 'adv-sub-diskIdle': 'adv_disk_sub',
            'adv-lbl-wakeTimers': 'adv_wake', 'adv-sub-wakeTimers': 'adv_wake_sub',
        };
        Object.entries(map).forEach(([id, key]) => {
            const el = document.getElementById(id);
            if (el) el.textContent = t(key);
        });
        document.querySelectorAll('[data-adv-i18n]').forEach(el => {
            el.textContent = t(el.dataset.advI18n);
        });

        const keys = ['processorMin','processorMax','processorEpp','boostMode','coreParkingMin','pcieLinkState','diskIdle','wakeTimers'];
        keys.forEach(k => {
            const ac = document.getElementById(`adv-ac-tag-${k}`);
            const dc = document.getElementById(`adv-dc-tag-${k}`);
            if (ac) ac.textContent = t('adv_ac');
            if (dc) dc.textContent = t('adv_dc');
        });

        const optionGroups = {
            boostMode: [0,1,2,3,4,5,6].map(v => ({v,k:`adv_boost_${v}`})),
            pcieLinkState: [{v:0,k:'adv_pcie_0'},{v:1,k:'adv_pcie_1'},{v:2,k:'adv_pcie_2'}],
            diskIdle: [
                {v:0,k:'power_timeout_never'},{v:60,k:'adv_disk_1m'},{v:300,k:'adv_disk_5m'},
                {v:600,k:'adv_disk_10m'},{v:1200,k:'adv_disk_20m'},{v:1800,k:'adv_disk_30m'},{v:3600,k:'adv_disk_60m'}
            ],
            wakeTimers: [{v:0,k:'adv_wake_0'},{v:1,k:'adv_wake_1'},{v:2,k:'adv_wake_2'}],
        };
        ['ac','dc'].forEach(side => {
            Object.entries(optionGroups).forEach(([key, options]) => {
                options.forEach(o => {
                    const el = document.getElementById(`adv-opt-${key}-${side}-${o.v}`);
                    if (el) el.textContent = t(o.k);
                });
            });
        });
        fillPlanSelect('adv-plan-select', advGuid || activePlanGuid);
        updateDcVisibility();
    }

    function updateDcVisibility() {
        const toggle = document.getElementById('adv-toggle-dc');
        if (toggle) {
            toggle.dataset.on = String(advShowDc);
            toggle.setAttribute('aria-checked', String(advShowDc));
        }
        document.querySelectorAll('.adv-dc-section').forEach(el => {
            el.classList.toggle('hidden', !advShowDc);
        });
    }

    function checkBatteryPresence() {
        window.VoltUiReorg?.syncLaptopOnly?.();
        if (document.documentElement.dataset.vmHasBattery === 'false') {
            advShowDc = false;
            updateDcVisibility();
        }
        if (!checkBatteryPresence._wired) {
            checkBatteryPresence._wired = true;
            document.addEventListener('voltbatteryavailabilitychanged', (e) => {
                if (e?.detail?.hasBattery === false) {
                    advShowDc = false;
                    updateDcVisibility();
                }
            });
        }
    }

    // Only the four optional settings below have native support flags. For
    // all settings the setter needs both reported indexes, including on desktop.
    function applyAdvParams(params) {
        advParams = params;
        advGuid = params.planGuid;
        fillPlanSelect('adv-plan-select', advGuid);
        const flags = {
            processorEpp: 'processorEppSupported', coreParkingMin: 'coreParkingSupported',
            diskIdle: 'diskIdleSupported', wakeTimers: 'wakeTimersSupported',
        };
        for (const key of ['processorMin','processorMax','processorEpp','boostMode','coreParkingMin','pcieLinkState','diskIdle','wakeTimers']) {
            const supported = !flags[key] || params[flags[key]] === true;
            const values = { ac: params[key + 'Ac'], dc: params[key + 'Dc'] };
            const hasValue = side => supported && Number.isInteger(values[side]) && values[side] >= 0;
            const canWrite = hasValue('ac') && hasValue('dc');
            for (const side of ['ac', 'dc']) {
                const control = document.getElementById(`adv-${key}-${side}`);
                control.disabled = !canWrite;
                document.getElementById(`adv-control-${key}-${side}`).hidden = !hasValue(side);
                document.getElementById(`adv-unavailable-${key}-${side}`).hidden = hasValue(side);
                if (hasValue(side)) setSliderOrSelect(key, side, values[side]);
            }
        }
        setAdvReadState('ready');
        if (advRefreshFocus?.guid === advGuid && advActive && document.activeElement === document.body) {
            if (!advRefreshFocus.field.disabled && advRefreshFocus.field.getClientRects().length)
                advRefreshFocus.field.focus({ preventScroll: true });
        }
        advRefreshFocus = null;
    }

    function setSliderOrSelect(key, side, value) {
        const el = document.getElementById(`adv-${key}-${side}`);
        if (!el) return;
        if (el.tagName === 'INPUT') {
            const min = +el.min, max = +el.max;
            el.value = value;
            const pct = max > min ? Math.round((value - min) / (max - min) * 100) : 0;
            el.style.setProperty('--pct', pct + '%');
            const valEl = document.getElementById(`adv-${key}-${side}-val`);
            if (valEl) valEl.textContent = value + '%';
        } else {
            const stringValue = String(value);
            if (![...el.options].some(o => o.value === stringValue)) {
                const option = document.createElement('option');
                option.value = stringValue;
                option.textContent = key === 'diskIdle' ? formatTimeout(value) : stringValue;
                el.appendChild(option);
            }
            el.value = stringValue;
        }
    }

    function showAdvStatus(msg, isError) {
        const bar = document.getElementById('adv-status-bar');
        const txt = document.getElementById('adv-status-msg');
        if (!bar || !txt) return;
        bar.className = 'adv-status-bar ' + (isError ? 'adv-status-err' : 'adv-status-ok');
        txt.textContent = msg;
        txt.classList.remove('hidden');
        clearTimeout(advSaveTimer);
        advSaveTimer = setTimeout(() => {
            bar.className = 'adv-status-bar opacity-0';
            txt.classList.add('hidden');
        }, 3000);
    }

    function setAdvReadState(state) {
        document.getElementById('adv-loading').hidden = state !== 'loading';
        document.getElementById('adv-read-error').hidden = state !== 'error';
        document.getElementById('adv-rows').classList.toggle('hidden', state !== 'ready');
        if (state !== 'ready') document.querySelectorAll('#adv-rows input, #adv-rows select')
            .forEach(el => { el.disabled = true; });
    }

    function clearAdvStatus(busy) {
        clearTimeout(advSaveTimer);
        const status = document.getElementById('adv-status-msg');
        status.textContent = '';
        status.classList.add('hidden');
        status.setAttribute('aria-busy', String(busy));
        document.getElementById('adv-status-bar').className = 'adv-status-bar opacity-0';
    }

    function invalidateAdvRead(planGuid) {
        ++advRead;
        const field = document.activeElement;
        if (advActive && advGuid === planGuid && field?.matches('#adv-rows input, #adv-rows select, #adv-plan-select')) {
            advRefreshFocus = { guid: planGuid, field };
        }
        advGuid = planGuid;
        advParams = null;
        fillPlanSelect('adv-plan-select', advGuid);
        advFailures.clear();
        clearAdvStatus(planWrites(pendingSliders, advGuid).length > 0 || planWrites(advWrites, advGuid).length > 0);
        setAdvReadState('loading');
    }

    async function loadAdvParams(planGuid, afterFailure = false) {
        if (!advActive) return;
        invalidateAdvRead(planGuid || activePlanGuid);
        if (afterFailure) showAdvStatus(t('adv_save_err'), true);
        const revision = advRead;
        const atStart = [...planWrites(advWrites, advGuid), ...planWrites(pendingSliders, advGuid)];
        try {
            const params = await Host.call('getPlanParameters', advGuid ? { planGuid: advGuid } : {});
            if (revision !== advRead) return;
            if (params?.error || !params?.planGuid || (advGuid && params.planGuid !== advGuid)) {
                setAdvReadState('error');
                return;
            }
            // A staged slider may have entered (and even finished) its native
            // lane since this read took its snapshot. Inspect that lane's outcome.
            if (!mergePlanWrites(params, atStart.map(edit => edit.lane || edit))) return loadAdvParams(advGuid, true);
            applyAdvParams(params);
            if (!afterFailure) clearAdvStatus(planWrites(pendingSliders, advGuid).length > 0 || planWrites(advWrites, advGuid).length > 0);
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

    // Called at the original debounce deadline and on acceptance of the
    // newest catalog. A failed/obsolete catalog neither writes nor discards.
    function reconcilePendingSliders() {
        if (!catalogReady) return;
        for (const [key, edit] of pendingSliders) {
            if (!powerPlans.some(plan => plan.guid === edit.latest.planGuid)) {
                clearTimeout(edit.timer);
                pendingSliders.delete(key);
            } else if (edit.timer === null) {
                pendingSliders.delete(key);
                saveSingleParam(edit.latest);
                edit.lane = advWrites.get(key);
            }
        }
    }

    function saveSingleParam(payload) {
        const { planGuid, settingKey } = payload;
        if (advActive && advGuid === planGuid) {
            advFailures.delete(settingKey);
            clearAdvStatus(true);
        }
        void queuePlanWrite(advWrites, payload, success => {
            if (!advActive || advParams?.planGuid !== planGuid || pendingSliders.has(planGuid + ':' + settingKey)) return;
            if (!success) advFailures.add(settingKey);
            const staged = planWrites(pendingSliders, planGuid).length;
            if (advFailures.size && !staged) { void loadAdvParams(planGuid, true); return; }
            if (staged || planWrites(advWrites, planGuid).length) return;
            clearAdvStatus(false);
            showAdvStatus(t('adv_save_ok'), false);
        });
        // Recover a failed field without cancelling other gestures or waiting
        // for an unrelated native acknowledgement.
        if (advActive && advGuid === planGuid && advFailures.size && !planWrites(pendingSliders, planGuid).length) {
            void loadAdvParams(planGuid, true);
        }
    }

    function editedPair(key) {
        if (!advActive || !catalogReady || !advParams || document.getElementById('adv-plan-select').value !== advParams.planGuid) return null;
        const ac = document.getElementById(`adv-${key}-ac`);
        const dc = document.getElementById(`adv-${key}-dc`);
        if (!ac || !dc || ac.disabled || dc.disabled) return null;
        return { planGuid: advParams.planGuid, settingKey: key, acValue: +ac.value, dcValue: +dc.value };
    }

    function wireAdvancedUi() {
        if (advWired) return;
        document.getElementById('adv-retry')?.addEventListener('click', () =>
            catalogReady ? loadAdvParams(advGuid) : refreshPlanCatalog());

        // DC toggle
        document.addEventListener('click', e => {
            const dcToggle = e.target.closest('#adv-toggle-dc');
            if (dcToggle && document.documentElement.dataset.vmHasBattery === 'true') {
                advShowDc = !advShowDc;
                updateDcVisibility();
            }
        });

        // Sliders — live update value display, debounced save
        document.addEventListener('input', e => {
            const el = e.target;
            if (!el || el.tagName !== 'INPUT' || el.type !== 'range') return;
            const match = el.id && el.id.match(/^adv-([\w]+)-(ac|dc)$/);
            if (!match) return;
            const [, key, side] = match;
            if (el.disabled || (side === 'dc' && !advShowDc)) return;
            const min = +el.min, max = +el.max, val = +el.value;
            const pct = max > min ? Math.round((val - min) / (max - min) * 100) : 0;
            el.style.setProperty('--pct', pct + '%');
            const unit = ['processorMin','processorMax','processorEpp','coreParkingMin'].includes(key) ? '%' : '';
            const valEl = document.getElementById(`adv-${key}-${side}-val`);
            if (valEl) valEl.textContent = val + unit;
            const payload = editedPair(key);
            if (!payload) return;
            advFailures.delete(key);
            clearAdvStatus(true);
            const id = payload.planGuid + ':' + key;
            clearTimeout(pendingSliders.get(id)?.timer);
            const edit = { latest: payload, timer: null };
            edit.timer = setTimeout(() => {
                edit.timer = null;
                reconcilePendingSliders();
            }, 600);
            pendingSliders.set(id, edit);
        });

        // Selects — immediate save
        document.addEventListener('change', e => {
            const el = e.target;
            if (!el || el.tagName !== 'SELECT') return;
            if (el.id === 'adv-plan-select' && advActive && !el.disabled) {
                if (el.value !== advGuid) cancelPendingSliders(advGuid);
                advFollowActive = el.value === activePlanGuid;
                loadAdvParams(el.value);
                return;
            }
            const match = el.id && el.id.match(/^adv-([\w]+)-(ac|dc)$/);
            if (!match) return;
            const [, key, side] = match;
            if (el.disabled || (side === 'dc' && !advShowDc)) return;
            const payload = editedPair(key);
            if (payload) saveSingleParam(payload);
        });

        advWired = true;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // RAM STATUS — mount and render
    // ══════════════════════════════════════════════════════════════════════════

    function mountRamUi() {
        const mount = document.getElementById('vm-system-memory') || document.getElementById('ram-status-mount');
        const existing = document.getElementById('ram-panel');
        if (existing) {
            if (mount && existing.parentElement !== mount) mount.appendChild(existing);
            ramMounted = true;
            return;
        }
        if (!mount) return;
        mount.innerHTML = buildRamHtml();
        ramMounted = true;
        refreshRamLabels();
    }

    function buildRamHtml() {
        return `
<div class="ram-panel relative z-10" id="ram-panel">
  <div class="flex flex-col sm:flex-row sm:items-start justify-between gap-md mb-lg">
    <p class="text-body-md text-on-surface-variant max-w-2xl" id="ram-sub-text"></p>
  </div>

  <!-- Memory bar -->
  <div class="mb-md">
    <div class="ram-bar-outer" aria-hidden="true">
      <div class="ram-bar-inuse" id="ram-bar-inuse"></div>
      <div class="ram-bar-standby" id="ram-bar-standby"></div>
      <div class="ram-bar-free"></div>
    </div>
    <div class="flex items-center gap-lg mt-sm flex-wrap">
      <div class="ram-legend">
        <div class="ram-legend-dot ram-legend-dot--inuse"></div>
        <span id="ram-legend-inuse"></span>
      </div>
      <div class="ram-legend">
        <div class="ram-legend-dot ram-legend-dot--standby"></div>
        <span id="ram-legend-standby"></span>
      </div>
      <div class="ram-legend">
        <div class="ram-legend-dot ram-legend-dot--free"></div>
        <span id="ram-legend-free"></span>
      </div>
    </div>
  </div>

  <!-- Stat cards -->
  <div class="grid grid-cols-3 gap-sm mb-lg" id="ram-stats-grid">
    <div class="ram-stat-card">
      <div class="ram-stat-val" id="ram-val-inuse">—</div>
      <div class="ram-stat-label" id="ram-lbl-inuse"></div>
    </div>
    <div class="ram-stat-card ram-stat-card--standby">
      <div class="ram-stat-val" id="ram-val-standby">—</div>
      <div class="ram-stat-label" id="ram-lbl-standby"></div>
    </div>
    <div class="ram-stat-card">
      <div class="ram-stat-val" id="ram-val-free">—</div>
      <div class="ram-stat-label" id="ram-lbl-free"></div>
    </div>
  </div>

  <p class="text-label-sm text-on-surface-variant">
    <span id="ram-total-label"></span>
    <span class="text-on-surface font-semibold ml-1" id="ram-total-val">—</span>
  </p>
</div>`;
    }

    function refreshRamLabels() {
        const map = {
            'ram-sub-text':      'ram_sub',
            'ram-legend-inuse':  'ram_inuse',
            'ram-legend-standby':'ram_standby',
            'ram-legend-free':   'ram_free',
            'ram-lbl-inuse':     'ram_inuse',
            'ram-lbl-standby':   'ram_standby',
            'ram-lbl-free':      'ram_free',
            'ram-total-label':   'ram_total',
        };
        Object.entries(map).forEach(([id, key]) => {
            const el = document.getElementById(id);
            if (el) el.textContent = t(key);
        });
    }

    function applyRamStatus(status) {
        if (!status) return;

        const pctInUse   = Math.max(0, Math.min(100, status.inUsePct));
        const pctStandby = Math.max(0, Math.min(100 - pctInUse, status.standbyPct));

        const barInUse   = document.getElementById('ram-bar-inuse');
        const barStandby = document.getElementById('ram-bar-standby');
        if (barInUse)   barInUse.style.width   = pctInUse + '%';
        if (barStandby) barStandby.style.width  = pctStandby + '%';

        const setVal = (id, gb) => {
            const el = document.getElementById(id);
            if (!el) return;
            const text = (Number.isFinite(Number(gb)) ? Number(gb).toFixed(1) : '--') + ' GB';
            if (el.textContent !== text) el.textContent = text;
        };
        setVal('ram-val-inuse',   status.inUseGb);
        setVal('ram-val-standby', status.standbyGb);
        setVal('ram-val-free',    status.freeGb);

        const total = document.getElementById('ram-total-val');
        if (total) {
            const totalText = (Number.isFinite(Number(status.totalGb)) ? Number(status.totalGb).toFixed(1) : '--') + ' GB';
            if (total.textContent !== totalText) total.textContent = totalText;
        }

    }

    function ramWindowVisible() {
        return !document.hidden && window.VoltResourceProfile?.uiVisible !== false;
    }

    async function loadRamStatus(session) {
        if (session !== ramSession || !ramWindowVisible() || ramPending.has(session)) return;
        // The bridge can't abort a read. Leave room to refresh on return even if
        // the previous visit stalled; if both slots are occupied, coalesce resumes.
        if (ramPending.size >= 2) {
            session.waiting = true;
            return;
        }
        session.waiting = false;
        ramPending.add(session);
        try {
            const s = await Host.call('getMemoryStatus');
            if (session === ramSession && ramWindowVisible()) applyRamStatus(s);
        } catch (err) {
            if (session === ramSession && ramWindowVisible()) console.error('getMemoryStatus failed', err);
        } finally {
            ramPending.delete(session);
            if (ramSession?.waiting) void loadRamStatus(ramSession);
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // View lifecycle — mount + auto-refresh when accordion opens
    // ══════════════════════════════════════════════════════════════════════════

    function activateAdvPanel() {
        mountAdvancedUi();
        wireAdvancedUi();
        void refreshPlanCatalog();
    }

    function syncRamVisibility() {
        if (!ramWindowVisible()) {
            stopRamRefresh();
            return;
        }
        if (ramSession) return;
        const session = { timer: null, waiting: false };
        ramSession = session;
        session.timer = setInterval(() => loadRamStatus(session), 5000);
        void loadRamStatus(session);
    }

    function stopRamRefresh() {
        if (!ramSession) return;
        clearInterval(ramSession.timer);
        ramSession = null;
    }

    function activateRamPanel() {
        mountRamUi();
        document.addEventListener('visibilitychange', syncRamVisibility);
        document.addEventListener('resourceprofilechange', syncRamVisibility);
        syncRamVisibility();
    }

    function deactivateRamPanel() {
        document.removeEventListener('visibilitychange', syncRamVisibility);
        document.removeEventListener('resourceprofilechange', syncRamVisibility);
        stopRamRefresh();
    }

    if (window.VoltViewLifecycle) {
        const legacyAdvanced = route => route.view === 'power' && route.subviews.power === 'advanced';
        // Both shells use this same button. Opening its modal is a user action,
        // not an effect of visiting a route or mounting the parameter editor.
        const openCleanup = () => window.ExtraPlansCleanup?.open();
        VoltViewLifecycle.register('advanced-cleanup', {
            matches: route => legacyAdvanced(route) ||
                (route.view === 'power-plans' && route.subviews['power-plans'] === 'advanced' && route.detail === 'cleanup'),
            init() {
                const button = document.getElementById('btn-clean-extra-plans');
                if (button) { button.addEventListener('click', openCleanup); button.disabled = false; }
            },
            dispose() { document.getElementById('btn-clean-extra-plans')?.removeEventListener('click', openCleanup); },
        });

        VoltViewLifecycle.register('power-timeouts', {
            matches: route => route.view === 'power-plans' && route.subviews['power-plans'] === 'source' && route.detail !== 'battery',
            init() { mountTimeoutUi(); wireTimeoutUi(); },
            activate() { timeoutActive = true; void activateTimeoutPanel(); },
            deactivate() { timeoutActive = false; ++timeoutRead; },
            dispose() {
                timeoutActive = false;
                ++timeoutRead;
                clearTimeout(timeoutSaveTimer);
                timeoutSaveTimer = null;
            },
        });

        VoltViewLifecycle.register('advanced-parameters', {
            matches: route =>
                legacyAdvanced(route) ||
                (route.view === 'power-plans' && route.subviews['power-plans'] === 'advanced' && route.detail !== 'cleanup'),
            init() { mountAdvancedUi(); wireAdvancedUi(); },
            activate() { advActive = true; void activateAdvPanel(); },
            deactivate() { advActive = false; ++advRead; advRefreshFocus = null; },
            dispose() {
                advActive = false;
                ++advRead;
                cancelPendingSliders();
                advRefreshFocus = null;
                clearTimeout(advSaveTimer);
                advSaveTimer = null;
            },
        });

        VoltViewLifecycle.register('memory-status', {
            matches: route =>
                (route.view === 'power' && route.subviews.power === 'ram') ||
                (route.view === 'system-tools' && route.subviews['system-tools'] === 'memory'),
            init() { mountRamUi(); },
            activate: activateRamPanel,
            deactivate: deactivateRamPanel,
            dispose: deactivateRamPanel,
        });
    }

    // Refresh labels on language change.
    document.addEventListener('langchanged', () => {
        if (timeoutMounted) refreshTimeoutLabels();
        if (advMounted) refreshAdvLabels();
        if (ramMounted) refreshRamLabels();
    });

    // Keep "follow active plan" behavior until the user explicitly chooses a
    // different plan from either selector.
    Host.on('activePlanChanged', refreshPlanCatalog);

    window.VoltAdvanced = Object.assign(window.VoltAdvanced || {}, {
        reloadPowerPlans: refreshPlanCatalog,
    });
})();

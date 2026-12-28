/**
 * Active power plan segmented control, manual override modal, power-source toggle,
 * and home gaming-mode shortcut. Shares source state via window.__voltBatteryChannel.
 */
(function () {
    const byId = id => document.getElementById(id);
    const planButtons = Array.from(document.querySelectorAll('#plan-control button'));
    const pill = byId('plan-pill');
    const overrideChip = byId('manual-override-chip');
    const overrideLabel = byId('manual-override-label');
    const clearOverrideBtn = byId('btn-clear-manual-override');
    const powerSourcePlanHome = byId('pref-power-source-plan-home');
    const powerSourcePlanHomeToggle = byId('toggle-power-source-plan-home');
    const lowBatteryThresholdInput = byId('low-battery-threshold-input');
    const activePlanReasonText = byId('active-plan-reason-text');
    const activePlanReasonIcon = byId('active-plan-reason-icon');
    const openPlanHistoryButton = byId('open-plan-history');
    const gamingModeHome = byId('pref-gaming-mode-home');
    const gamingModeHomeToggle = byId('toggle-gaming-mode-home');
    const overrideOverlay = byId('manual-override-overlay');
    const overridePlanLabel = byId('manual-override-plan');
    const overrideWarning = byId('manual-override-warning');
    const overrideConfirm = byId('btn-manual-override-confirm');
    const overrideCancel = byId('btn-manual-override-cancel');
    const overrideOptions = Array.from(document.querySelectorAll('.manual-override-option'));
    const planOrder = ['powerSaver', 'balanced', 'performance'];
    const planKeys = { powerSaver: 'dash_plan_saver', balanced: 'dash_plan_balanced', performance: 'dash_plan_performance' };

    let activeOverride = null, overrideTimer = null, switching = false;
    let pendingPlan = null, pendingForever = false, pendingHours = null, activePlanReasonState = null;
    let powerSourcePlanRevision = 0, powerSwitchRevision = 0, powerSourceReceipt = 0;
    let lastPowerSourcePlanEvent = null, dashboardSettingsReady = false;

    const t = key => (window.I18n?.t ? I18n.t(key) : key);
    const receivePlanSource = state => {
        if (typeof state?.powerSourceKnown === 'boolean') window.__voltBatteryChannel?.receivePlanSource?.(state);
    };
    const currentSourceReceipt = () => window.__voltBatteryChannel?.getSourceReceipt?.() ?? powerSourceReceipt;
    const planName = plan => (planKeys[plan] ? t(planKeys[plan]) : plan);

    function reflectPlan(plan) {
        const index = planOrder.indexOf(plan);
        planButtons.forEach(b => {
            b.classList.remove('text-secondary-container', 'font-semibold');
            b.classList.add('text-on-surface-variant');
        });
        if (!pill) return;
        if (index < 0) { pill.style.opacity = '0'; return; }
        pill.style.opacity = '1';
        pill.style.transform = 'translateX(' + (index * 102) + '%)';
        planButtons[index]?.classList.add('text-secondary-container', 'font-semibold');
        planButtons[index]?.classList.remove('text-on-surface-variant');
    }

    function renderActivePlanReason(state) {
        activePlanReasonState = state || { source: 'system', detail: '' };
        if (!activePlanReasonText) return;
        const source = activePlanReasonState.source || 'system';
        const detail = String(activePlanReasonState.detail || '');
        const lowBatt = detail.startsWith('low_battery');
        const map = {
            manualOverride: ['lock', 'plan_reason_manual'],
            powerSource: [lowBatt ? 'battery_alert' : 'power', lowBatt ? 'plan_reason_low_battery' : 'plan_reason_power_source'],
            idle: ['bedtime', 'plan_reason_idle'],
            appProfile: ['app_shortcut', 'plan_reason_app_profile'],
            heavyApp: ['sports_esports', 'plan_reason_heavy_app'],
            cpuAutomation: ['speed', 'plan_reason_cpu'],
            system: ['settings', 'plan_reason_system'],
        };
        const [icon, key] = map[source] || map.system;
        if (activePlanReasonIcon) activePlanReasonIcon.textContent = icon;
        let text = t(key);
        if ((source === 'appProfile' || source === 'heavyApp') && detail) text += ' · ' + detail;
        activePlanReasonText.textContent = text;
    }

    function formatRemaining(expiresAtUtc) {
        const ms = Math.max(0, new Date(expiresAtUtc).getTime() - Date.now());
        const totalMinutes = Math.ceil(ms / 60000);
        const hours = Math.floor(totalMinutes / 60);
        return hours > 0 ? hours + 'h ' + (totalMinutes % 60) + 'm' : (totalMinutes % 60) + 'm';
    }

    function renderOverrideStatus(override) {
        activeOverride = override || null;
        if (overrideTimer) { clearInterval(overrideTimer); overrideTimer = null; }
        if (!overrideChip) return;
        if (!activeOverride) {
            overrideChip.classList.add('hidden');
            overrideChip.classList.remove('flex');
            return;
        }
        const update = () => {
            overrideChip.classList.remove('hidden');
            overrideChip.classList.add('flex');
            if (!overrideLabel) return;
            overrideLabel.textContent = !activeOverride.expiresAtUtc
                ? t('override_locked_forever')
                : t('override_locked_until') + formatRemaining(activeOverride.expiresAtUtc);
        };
        update();
        if (activeOverride.expiresAtUtc && !document.hidden) overrideTimer = setInterval(update, 30000);
    }

    function setMiniToggle(el, on) {
        if (!el) return;
        el.dataset.on = on ? 'true' : 'false';
        el.dataset.state = on ? 'on' : 'off';
        el.setAttribute(el.getAttribute?.('role') === 'switch' ? 'aria-checked' : 'aria-pressed', on ? 'true' : 'false');
    }

    function normalizePowerSourcePlan(settings) {
        if (!settings.powerSourcePlan) {
            settings.powerSourcePlan = { enabled: true, pluggedPlan: 'performance', unpluggedMode: 'previous', lowBatteryThresholdPercent: 20 };
        }
        settings.powerSourcePlan.enabled = settings.powerSourcePlan.enabled !== false;
        const threshold = Number(settings.powerSourcePlan.lowBatteryThresholdPercent);
        settings.powerSourcePlan.lowBatteryThresholdPercent = Number.isFinite(threshold) ? Math.max(5, Math.min(50, Math.round(threshold))) : 20;
        return settings.powerSourcePlan;
    }

    function renderPowerSourcePlanState(state) {
        const enabled = state ? !!state.enabled : true;
        setMiniToggle(powerSourcePlanHomeToggle, enabled);
        const hasThreshold = state && Number.isFinite(Number(state.lowBatteryThresholdPercent));
        if (lowBatteryThresholdInput && hasThreshold) lowBatteryThresholdInput.value = String(state.lowBatteryThresholdPercent);
        if (window.__voltSettings) {
            const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
            const cfg = normalizePowerSourcePlan(settings);
            cfg.enabled = enabled;
            if (hasThreshold) cfg.lowBatteryThresholdPercent = Number(state.lowBatteryThresholdPercent);
        }
    }

    function renderGamingModeState(data) {
        const state = (data && data.state) || data || { active: false };
        setMiniToggle(gamingModeHomeToggle, !!state.active);
    }

    async function setGamingModeFromHome(enabled) {
        if (!Host.available) return;
        renderGamingModeState({ active: enabled });
        try {
            const res = window.__voltGamingMode?.setEnabled
                ? await window.__voltGamingMode.setEnabled(enabled)
                : await Host.call('setGamingMode', { enabled });
            renderGamingModeState(res);
        } catch (err) {
            renderGamingModeState({ active: !enabled });
            Host.fail(err);
        }
    }

    function showOverrideError(msg) {
        if (!overrideWarning) return;
        overrideWarning.textContent = msg;
        overrideWarning.classList.remove('hidden');
    }

    function resetOverrideModal() {
        pendingForever = false;
        pendingHours = null;
        overrideWarning?.classList.add('hidden');
        overrideConfirm?.classList.add('hidden');
        overrideOptions.forEach(option => option.classList.remove('bg-white/10', 'text-secondary-container'));
    }

    function closeOverrideModal() {
        if (!overrideOverlay) return;
        overrideOverlay.style.display = 'none';
        overrideOverlay.classList.add('hidden');
        overrideOverlay.classList.remove('flex');
        pendingPlan = null;
        resetOverrideModal();
    }

    function openOverrideModal(plan) {
        if (!overrideOverlay) return;
        pendingPlan = plan;
        resetOverrideModal();
        if (overridePlanLabel) overridePlanLabel.textContent = planName(plan);
        overrideOverlay.style.display = 'flex';
        overrideOverlay.classList.remove('hidden');
        overrideOverlay.classList.add('flex');
    }

    async function applyOverride() {
        if (!pendingPlan || switching) return;
        switching = true;
        const previous = planButtons.find(b => b.classList.contains('text-secondary-container'));
        reflectPlan(pendingPlan);
        try {
            const payload = pendingForever ? { plan: pendingPlan } : { plan: pendingPlan, hours: pendingHours };
            const res = await Host.call('setManualOverride', payload);
            if (!res.success && previous) reflectPlan(previous.dataset.plan);
            renderOverrideStatus(res.override);
            closeOverrideModal();
        } catch (err) {
            if (previous) reflectPlan(previous.dataset.plan);
            Host.fail(err, showOverrideError);
        } finally {
            switching = false;
        }
    }

    openPlanHistoryButton?.addEventListener('click', () => {
        if (window.VoltUiReorg?.activateView && window.VoltUiReorg?.activateSubview) {
            const disclosure = byId('vm-power-history-disclosure');
            if (disclosure) disclosure.open = true;
            VoltUiReorg.activateView('power-plans', true);
            VoltUiReorg.activateSubview('power-plans', 'active');
            disclosure?.scrollIntoView({ block: 'start' });
            return;
        }
        document.querySelector('#nav-list a[data-view="power"]')?.click();
        setTimeout(() => document.querySelector('#view-power .pm-seg[data-pm="history"]')?.click(), 0);
    });

    planButtons.forEach(btn => btn.addEventListener('click', () => { if (!switching) openOverrideModal(btn.dataset.plan); }));
    overrideOptions.forEach(option => option.addEventListener('click', async () => {
        overrideOptions.forEach(o => o.classList.remove('bg-white/10', 'text-secondary-container'));
        option.classList.add('bg-white/10', 'text-secondary-container');
        pendingForever = option.dataset.forever === 'true';
        pendingHours = pendingForever ? null : Number(option.dataset.hours);
        overrideWarning?.classList.toggle('hidden', !pendingForever);
        overrideConfirm?.classList.toggle('hidden', !pendingForever);
        if (!pendingForever) await applyOverride();
    }));
    overrideConfirm?.addEventListener('click', applyOverride);
    overrideCancel?.addEventListener('click', closeOverrideModal);
    overrideOverlay?.addEventListener('click', e => { if (e.target === overrideOverlay) closeOverrideModal(); });
    clearOverrideBtn?.addEventListener('click', async () => {
        try { renderOverrideStatus((await Host.call('clearManualOverride')).override); }
        catch (err) { Host.fail(err, showOverrideError); }
    });

    powerSourcePlanHome?.addEventListener('click', async () => {
        if (!Host.available) return;
        const enable = powerSourcePlanHomeToggle?.dataset.on !== 'true';
        const revision = ++powerSwitchRevision;
        powerSourcePlanRevision++;
        setMiniToggle(powerSourcePlanHomeToggle, enable);
        try {
            const state = await Host.call('setPowerSourcePlanSwitch', { enabled: enable });
            if (revision === powerSwitchRevision && typeof state?.enabled === 'boolean') renderPowerSourcePlanState({ enabled: state.enabled });
        } catch (err) {
            if (revision !== powerSwitchRevision) return;
            const confirmed = window.__voltSettings?.get?.()?.powerSourcePlan?.enabled;
            setMiniToggle(powerSourcePlanHomeToggle, typeof confirmed === 'boolean' ? confirmed : !enable);
            Host.fail(err);
        }
    });

    lowBatteryThresholdInput?.addEventListener('change', () => {
        const value = Math.max(5, Math.min(50, Math.round(Number(lowBatteryThresholdInput.value) || 20)));
        lowBatteryThresholdInput.value = String(value);
        if (!window.__voltSettings) return;
        powerSourcePlanRevision++;
        const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
        normalizePowerSourcePlan(settings).lowBatteryThresholdPercent = value;
        window.__voltSettings.save?.();
    });

    gamingModeHome?.addEventListener('click', () => setGamingModeFromHome(gamingModeHomeToggle?.dataset.on !== 'true'));

    function applyDashboardSettings() {
        if (dashboardSettingsReady) return;
        const settings = window.__voltSettings?.get?.();
        if (!settings) return;
        dashboardSettingsReady = true;
        renderOverrideStatus(settings.override);
        renderPowerSourcePlanState(normalizePowerSourcePlan(settings));
        if (powerSourcePlanRevision > 0 && lastPowerSourcePlanEvent) renderPowerSourcePlanState(lastPowerSourcePlanEvent);
        if (!Host.available) return;
        const revision = powerSourcePlanRevision;
        const receipt = currentSourceReceipt();
        Host.call('getPowerSourcePlanState').then(state => {
            if (receipt === currentSourceReceipt() && typeof state?.powerSourceKnown === 'boolean') receivePlanSource(state);
            if (state && revision === powerSourcePlanRevision) renderPowerSourcePlanState(state);
        }).catch(() => {});
    }

    Host.on('activePlanChanged', data => reflectPlan(data?.plan || null));
    Host.on('activePlanReasonChanged', renderActivePlanReason);
    Host.on('automationStateChanged', data => renderOverrideStatus(data?.override));
    Host.on('manualOverrideChanged', data => renderOverrideStatus(data?.override));
    Host.on('powerSourcePlanChanged', state => {
        if (typeof state?.powerSourceKnown === 'boolean') receivePlanSource(state);
        if (typeof state?.enabled !== 'boolean') return;
        powerSwitchRevision++;
        powerSourcePlanRevision++;
        lastPowerSourcePlanEvent = state;
        renderPowerSourcePlanState(state);
    });

    document.addEventListener('gamingmodechanged', e => renderGamingModeState(e.detail));
    document.addEventListener('settingsloaded', applyDashboardSettings);
    document.addEventListener('langchanged', () => {
        renderOverrideStatus(activeOverride);
        renderActivePlanReason(activePlanReasonState);
    });
    document.addEventListener('visibilitychange', () => {
        if (document.hidden && overrideTimer) { clearInterval(overrideTimer); overrideTimer = null; }
        else if (!document.hidden) renderOverrideStatus(activeOverride);
    });

    window.openOverrideModal = openOverrideModal;
    window.VoltDashboardPower = { reflectPlan, renderOverrideStatus, renderActivePlanReason, receivePlanSource, openOverrideModal };
    if (window.__voltGamingMode?.isActive) renderGamingModeState({ active: window.__voltGamingMode.isActive() });
    applyDashboardSettings();
    if (Host.available) {
        Host.call('getActivePlan').then(p => { if (p?.planId) reflectPlan(p.planId); }).catch(() => {});
        Host.call('getActivePlanReason').then(renderActivePlanReason).catch(() => renderActivePlanReason(null));
    }
})();

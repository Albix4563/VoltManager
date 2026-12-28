/**
 * Appearance settings orchestration: language, font, animation level,
 * powerSourcePlan host sync, settingsloaded/langchanged coordination, and prepareReveal.
 */
(function () {
    if (!window.Host || !Host.available || !window.VoltSettingsCore) return;

    const { tr, showRiskConfirm } = window.VoltSettingsCore;

    function animText(key) {
        return tr(key, key);
    }

    function animationLevelText(level) {
        if (level === 'low') return animText('set_animation_low');
        if (level === 'high') return animText('set_animation_high');
        return animText('set_animation_medium');
    }

    function animationHardwareTier() {
        return window.VoltAnimationLevel?.hardwareTier?.()
            || document.documentElement.dataset.hwTier
            || null;
    }

    function refreshAnimationLevelUi() {
        const select = document.getElementById('animation-level-select');
        const note = document.getElementById('animation-level-note');
        if (!select || !window.VoltAnimationLevel) return;
        const store = window.__voltSettings;
        const settings = store && (store.get ? store.get() : store);
        const setting = settings && ['auto', 'low', 'medium', 'high'].includes(settings.animationLevel)
            ? settings.animationLevel
            : 'auto';
        const recommended = window.VoltAnimationLevel.recommended();
        const autoOption = select.querySelector('option[value="auto"]');
        if (autoOption) {
            autoOption.textContent = animText('set_animation_auto')
                .replace('{level}', animationLevelText(recommended));
        }
        select.value = setting;
        if (!note) return;
        const hwTier = animationHardwareTier();
        const exceeds = !!hwTier && window.VoltAnimationLevel.exceedsHardwareLimit(setting, hwTier);
        note.style.color = exceeds ? '#ffc857' : '';
        note.textContent = exceeds ? animText('set_animation_over')
            : animText('nav_widgets') + ' · ' + animationLevelText(window.VoltAnimationLevel.resolveLevel(setting, hwTier));
    }

    function wireAnimationLevelUi() {
        const select = document.getElementById('animation-level-select');
        if (!select || select.dataset.wired === 'true' || !window.VoltAnimationLevel) return;
        select.dataset.wired = 'true';
        select.addEventListener('change', async () => {
            const store = window.__voltSettings;
            if (!store) return;
            const settings = store.get ? store.get() : store;
            const previous = ['auto', 'low', 'medium', 'high'].includes(settings.animationLevel)
                ? settings.animationLevel
                : 'auto';
            const next = select.value;
            const hwTier = animationHardwareTier();

            if (hwTier && window.VoltAnimationLevel.exceedsHardwareLimit(next, hwTier)) {
                select.value = previous;
                const accepted = await showRiskConfirm({
                    title: animText('set_animation_warn_title'),
                    body: animText('set_animation_warn_body'),
                    confirm: animText('set_animation_warn_confirm'),
                    cancel: animText('set_animation_warn_cancel'),
                });
                if (!accepted) {
                    refreshAnimationLevelUi();
                    return;
                }
            }

            settings.animationLevel = next;
            try {
                if (store.saveNow) await store.saveNow();
                else if (store.save) store.save();
            } catch {
                settings.animationLevel = previous;
                refreshAnimationLevelUi();
                return;
            }
            refreshAnimationLevelUi();
            document.dispatchEvent(new CustomEvent('animationlevelchange', {
                detail: { level: next },
            }));
        });
    }

    function normalizePowerSourcePlan(settings) {
        if (!settings.powerSourcePlan) {
            settings.powerSourcePlan = { enabled: true, pluggedPlan: 'performance', unpluggedMode: 'previous' };
        }
        settings.powerSourcePlan.enabled = settings.powerSourcePlan.enabled !== false;
        if (!['performance', 'balanced', 'powerSaver'].includes(settings.powerSourcePlan.pluggedPlan)) {
            settings.powerSourcePlan.pluggedPlan = 'performance';
        }
        settings.powerSourcePlan.unpluggedMode = 'previous';
        return settings.powerSourcePlan;
    }

    function setFontUi(font) {
        let normalized = VoltFont.apply(font);
        const stack = VoltFont.stackFor(normalized);

        const select = document.getElementById('font-select');
        if (select) {
            let hasOption = false;
            for (let i = 0; i < select.options.length; i++) {
                if (select.options[i].value === normalized) { hasOption = true; break; }
            }
            select.value = hasOption ? normalized : 'inter';
            if (!hasOption) normalized = 'inter';
        }

        const preview = document.getElementById('font-specimen-preview');
        if (preview) {
            preview.style.fontFamily = stack;
        }
        return normalized;
    }

    function prepareReveal(route) {
        if (route === 'widgets/launcher') {
            return window.VoltWidgetsLauncher?.prepareReveal?.() === true;
        }
        return window.VoltWidgetsCatalog?.prepareReveal?.() === true;
    }

    document.addEventListener('settingsloaded', () => {
        const store = window.__voltSettings;
        if (!store) return;
        const settings = store.get ? store.get() : store;

        window.VoltSettingsHotkeys?.mountGlobalHotkeysUi(settings);
        wireAnimationLevelUi();
        refreshAnimationLevelUi();

        window.VoltSettingsUpdates?.syncFromSettings(settings);

        window.VoltWidgetsCatalog?.mountWidgetsUi();
        window.VoltWidgetsShared?.mountWidgetAppearanceUi();
        window.VoltWidgetsLauncher?.mountLauncherManageUi();
        window.VoltWidgetsCatalog?.ensureBootstrapped(settings);

        const langSelect = document.getElementById('lang-select');
        if (langSelect && window.I18n && I18n.getLang) {
            langSelect.value = I18n.getLang();
            if (langSelect.dataset.wired !== 'true') {
                langSelect.dataset.wired = 'true';
                langSelect.addEventListener('change', (e) => I18n.setLang(e.target.value));
            }
        }

        window.VoltThemeChooser?.normalizeThemeColor(settings);
        window.VoltThemeChooser?.wireThemeChooser(settings);

        const fontSelect = document.getElementById('font-select');
        if (fontSelect) {
            settings.font = setFontUi(settings.font || 'inter');
            if (fontSelect.dataset.wired !== 'true') {
                fontSelect.dataset.wired = 'true';
                fontSelect.addEventListener('change', (e) => {
                    settings.font = setFontUi(e.target.value);
                    if (window.__voltSettings.save) window.__voltSettings.save();
                });
            }
        }

        // Host may push font changes (import, multi-window); keep select + UI in sync.
        if (!window.__voltFontListenerWired && window.Host && Host.on) {
            window.__voltFontListenerWired = true;
            Host.on('fontChanged', (data) => {
                if (!data || !data.font) return;
                const current = window.__voltSettings && (window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings);
                const applied = setFontUi(data.font);
                if (current) current.font = applied;
            });
        }
    });

    document.addEventListener('langchanged', () => {
        window.VoltSettingsUpdatesModal?.refreshLabels();
        window.VoltSettingsUpdates?.refreshLabels();
        window.VoltSettingsHotkeys?.refreshLabels();
        if (window.__voltSettings) {
            const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
            window.VoltWidgetsCatalog?.refreshForLang();
            window.VoltWidgetsLauncher?.renderLauncherManage();
            const channel = window.VoltSettingsUpdates?.normalizeAutoUpdates(settings).updateChannel;
            if (channel) window.VoltSettingsUpdates?.setChannelUi(channel);
            window.VoltThemeChooser?.refreshForLang(settings);
        }
        refreshAnimationLevelUi();
    });

    document.addEventListener('perftierchange', refreshAnimationLevelUi);
    document.addEventListener('systeminfoloaded', refreshAnimationLevelUi);

    Host.on('powerSourcePlanChanged', (state) => {
        if (!state || !window.__voltSettings) return;
        const settings = window.__voltSettings.get ? window.__voltSettings.get() : window.__voltSettings;
        normalizePowerSourcePlan(settings).enabled = !!state.enabled;
    });

    window.VoltSettingsCore.prepareReveal = prepareReveal;
})();

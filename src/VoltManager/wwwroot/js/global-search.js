/**
 * Global navigation search for VoltManager.
 * Indexes stable application routes and controls without executing actions.
 */
(function () {
    'use strict';

    const api = window.VoltGlobalSearch = window.VoltGlobalSearch || {};
    const MAX_RESULTS = 8;
    const HIGHLIGHT_MS = 1800;
    const TARGET_WAIT_MS = 3000;

    const catalog = [
        { id: 'overview', labelKey: 'overview_title', descriptionKey: 'search_desc_overview', keywords: ['search_kw_home', 'search_kw_dashboard'], icon: 'dashboard', category: 'overview', view: 'overview', subview: null, targetId: null },
        { id: 'monitoring', labelKey: 'monitoring_title', descriptionKey: 'search_desc_monitoring', keywords: ['search_kw_monitor', 'search_kw_hardware'], icon: 'monitoring', category: 'monitoring', view: 'monitoring', subview: 'hardware', targetId: 'vm-monitoring-hardware' },
        { id: 'power-plans', labelKey: 'power_title', descriptionKey: 'search_desc_power', keywords: ['search_kw_power', 'search_kw_energy'], icon: 'bolt', category: 'power', view: 'power-plans', subview: 'active', targetId: 'vm-power-active' },
        { id: 'automations', labelKey: 'automations_title', descriptionKey: 'search_desc_automations', keywords: ['search_kw_automation', 'search_kw_rules'], icon: 'automation', category: 'automations', view: 'automations', subview: 'rules', targetId: 'vm-automation-rules' },
        { id: 'system-tools', labelKey: 'system_title', descriptionKey: 'search_desc_system', keywords: ['search_kw_system', 'search_kw_tools'], icon: 'construction', category: 'system', view: 'system-tools', subview: 'storage', targetId: 'storage-summary' },
        { id: 'widgets', labelKey: 'widgets_title', descriptionKey: 'search_desc_widgets', keywords: ['search_kw_widgets', 'search_kw_desktop'], icon: 'widgets', category: 'widgets', view: 'widgets', subview: null, targetId: 'vm-widgets-content' },
        { id: 'settings', labelKey: 'settings_title', descriptionKey: 'search_desc_settings', keywords: ['search_kw_settings', 'search_kw_preferences'], icon: 'settings', category: 'settings', view: 'settings', subview: 'general', targetId: 'vm-settings-window', detail: 'window', focusId: 'toggle-autostart' },

        { id: 'monitor-hardware', labelKey: 'tab_hardware', descriptionKey: 'search_desc_hardware', keywords: ['search_kw_cpu', 'search_kw_gpu', 'search_kw_ram', 'search_kw_disk'], icon: 'memory', category: 'monitoring', view: 'monitoring', subview: 'hardware', targetId: 'vm-monitoring-hardware' },
        { id: 'monitor-processes', labelKey: 'tab_processes', descriptionKey: 'search_desc_processes', keywords: ['search_kw_processes', 'search_kw_tasks'], icon: 'process_chart', category: 'monitoring', view: 'monitoring', subview: 'processes', targetId: 'vm-monitoring-processes' },
        { id: 'monitor-battery', labelKey: 'tab_battery', descriptionKey: 'search_desc_battery', keywords: ['search_kw_battery', 'search_kw_health'], icon: 'battery_horiz_075', category: 'monitoring', view: 'monitoring', subview: 'battery', targetId: 'vm-monitoring-battery', laptopOnly: true },

        { id: 'power-active', labelKey: 'tab_active_plan', descriptionKey: 'search_desc_active_plan', keywords: ['search_kw_plan', 'search_kw_power'], icon: 'bolt', category: 'power', view: 'power-plans', subview: 'active', targetId: 'vm-power-active' },
        { id: 'power-source', labelKey: 'tab_power_source', descriptionKey: 'search_desc_timeouts', keywords: ['search_kw_power', 'search_kw_screen', 'search_kw_source'], icon: 'power', category: 'power', view: 'power-plans', subview: 'source', targetId: 'power-timeouts-mount', detail: 'screen', focusId: 'power-timeout-plan-select' },
        { id: 'power-timeouts', labelKey: 'power_timeout_title', descriptionKey: 'search_desc_timeouts', keywords: ['search_kw_sleep', 'search_kw_screen', 'search_kw_timeout'], icon: 'bedtime', category: 'power', view: 'power-plans', subview: 'source', targetId: 'power-timeouts-mount', detail: 'screen', focusId: 'power-timeout-display-ac' },
        { id: 'source-battery', labelKey: 'detail_battery', descriptionKey: 'search_desc_power_source', keywords: ['search_kw_ac', 'search_kw_battery', 'search_kw_source'], icon: 'battery_horiz_075', category: 'power', view: 'power-plans', subview: 'source', targetId: 'vm-power-source', detail: 'battery', focusId: 'toggle-power-source-plan-home', laptopOnly: true },
        { id: 'power-keep-awake', labelKey: 'tab_keep_awake', descriptionKey: 'search_desc_keep_awake', keywords: ['search_kw_awake', 'search_kw_sleep'], icon: 'bedtime_off', category: 'power', view: 'power-plans', subview: 'keep-awake', targetId: 'vm-keep-awake' },
        { id: 'power-history', labelKey: 'tab_plan_history', descriptionKey: 'search_desc_history', keywords: ['search_kw_history', 'search_kw_plan'], icon: 'history', category: 'power', view: 'power-plans', subview: 'active', targetId: 'vm-power-history', disclosureId: 'vm-power-history-disclosure' },
        { id: 'power-advanced', labelKey: 'tab_advanced', descriptionKey: 'search_desc_advanced', keywords: ['search_kw_advanced', 'search_kw_cpu'], icon: 'tune', category: 'power', view: 'power-plans', subview: 'advanced', targetId: 'vm-power-advanced', detail: 'cpu', focusId: 'adv-plan-select' },
        { id: 'advanced-devices', labelKey: 'detail_devices', descriptionKey: 'adv_group_devices_sub', keywords: ['search_kw_pcie', 'search_kw_disk'], icon: 'memory_alt', category: 'power', view: 'power-plans', subview: 'advanced', targetId: 'vm-detail-panel-advanced-devices', detail: 'devices', focusId: 'adv-pcieLinkState-ac' },
        { id: 'advanced-cleanup', labelKey: 'detail_cleanup', descriptionKey: 'advanced_cleanup_hint', keywords: ['search_kw_advanced', 'search_kw_plan'], icon: 'delete_sweep', category: 'power', view: 'power-plans', subview: 'advanced', targetId: 'vm-power-advanced-actions', detail: 'cleanup', focusId: 'btn-clean-extra-plans' },

        { id: 'automation-rules', labelKey: 'tab_cpu_rules', descriptionKey: 'search_desc_rules', keywords: ['search_kw_cpu', 'search_kw_rules', 'search_kw_threshold'], icon: 'tune', category: 'automations', view: 'automations', subview: 'rules', targetId: 'vm-automation-rules' },
        { id: 'automation-master', labelKey: 'power_master_title', descriptionKey: 'search_desc_master_automation', keywords: ['search_kw_automation', 'search_kw_background'], icon: 'autorenew', category: 'automations', view: 'automations', subview: 'rules', targetId: 'master-toggle' },
        { id: 'automation-profiles', labelKey: 'tab_app_profiles', descriptionKey: 'search_desc_profiles', keywords: ['search_kw_apps', 'search_kw_profiles', 'search_kw_plan'], icon: 'app_shortcut', category: 'automations', view: 'automations', subview: 'profiles', targetId: 'vm-automation-profiles' },
        { id: 'automation-gaming', labelKey: 'tab_gaming', descriptionKey: 'search_desc_gaming', keywords: ['search_kw_gaming', 'search_kw_heavy'], icon: 'sports_esports', category: 'automations', view: 'automations', subview: 'gaming', targetId: 'vm-automation-gaming', detail: 'detection', focusId: 'toggle-gaming-mode-home' },
        { id: 'automation-gaming-mode', labelKey: 'dash_gaming_title', descriptionKey: 'search_desc_gaming_mode', keywords: ['search_kw_gaming', 'search_kw_performance'], icon: 'sports_esports', category: 'automations', view: 'automations', subview: 'gaming', targetId: 'pref-gaming-mode-home', detail: 'detection', focusId: 'toggle-gaming-mode-home', highlightRow: true },
        { id: 'gaming-detection', labelKey: 'detail_detection', descriptionKey: 'search_desc_gaming', keywords: ['search_kw_gaming', 'search_kw_heavy'], icon: 'tune', category: 'automations', view: 'automations', subview: 'gaming', targetId: 'vm-gaming-detection-settings', detail: 'detection', focusId: 'heavy-app-target-plan' },
        { id: 'gaming-rules', labelKey: 'detail_rules', descriptionKey: 'search_desc_gaming', keywords: ['search_kw_apps', 'search_kw_gaming', 'search_kw_rules'], icon: 'rule', category: 'automations', view: 'automations', subview: 'gaming', targetId: 'vm-gaming-app-rules', detail: 'rules' },

        { id: 'system-scheduled', labelKey: 'tab_scheduled', descriptionKey: 'search_desc_scheduled', keywords: ['search_kw_schedule', 'search_kw_shutdown', 'search_kw_restart'], icon: 'schedule', category: 'automations', view: 'automations', subview: 'scheduled', targetId: 'vm-system-scheduled' },
        { id: 'storage', labelKey: 'tab_storage', descriptionKey: 'search_desc_storage', keywords: ['search_kw_storage'], icon: 'hard_drive', category: 'system', view: 'system-tools', subview: 'storage', targetId: 'storage-summary' },
        { id: 'protections', labelKey: 'tab_protections', descriptionKey: 'search_desc_protections', keywords: ['search_kw_protections'], icon: 'health_and_safety', category: 'automations', view: 'automations', subview: 'gaming', targetId: 'vm-gaming-idle-settings', detail: 'idle', focusId: 'idle-minutes-input' },
        { id: 'widgets-appearance', labelKey: 'tab_widgets_appearance', descriptionKey: 'search_desc_widgets_appearance', keywords: ['search_kw_widgets'], icon: 'palette', category: 'widgets', view: 'widgets', subview: 'appearance', targetId: 'vm-widgets-appearance' },
        { id: 'widgets-launcher', labelKey: 'tab_widgets_launcher', descriptionKey: 'search_desc_widgets_launcher', keywords: ['search_kw_launcher'], icon: 'apps', category: 'widgets', view: 'widgets', subview: 'launcher', targetId: 'vm-widgets-launcher' },
        { id: 'settings-changelog', labelKey: 'changelog_panel', descriptionKey: 'search_desc_updates', keywords: ['search_kw_history', 'search_kw_update'], icon: 'history', category: 'settings', view: 'settings', subview: 'updates', targetId: 'vm-settings-changelog', detail: 'history', focusId: 'vm-changelog-summary', disclosureId: 'vm-changelog-disclosure' },
        { id: 'system-startup', labelKey: 'tab_startup', descriptionKey: 'search_desc_startup', keywords: ['search_kw_startup', 'search_kw_apps'], icon: 'rocket_launch', category: 'system', view: 'system-tools', subview: 'startup', targetId: 'vm-system-startup' },
        { id: 'system-memory', labelKey: 'tab_memory', descriptionKey: 'search_desc_memory', keywords: ['search_kw_ram', 'search_kw_memory'], icon: 'memory', category: 'system', view: 'system-tools', subview: 'memory', targetId: 'vm-system-memory' },

        { id: 'settings-general', labelKey: 'tab_general', descriptionKey: 'search_desc_general', keywords: ['search_kw_settings', 'search_kw_preferences'], icon: 'settings', category: 'settings', view: 'settings', subview: 'general', targetId: 'vm-settings-window', detail: 'window', focusId: 'toggle-autostart' },
        { id: 'settings-autostart', labelKey: 'set_pref_autostart', descriptionKey: 'search_desc_autostart_setting', keywords: ['search_kw_startup', 'search_kw_windows'], icon: 'login', category: 'settings', view: 'settings', subview: 'general', targetId: 'pref-autostart', detail: 'window', focusId: 'toggle-autostart' },
        { id: 'settings-interface', labelKey: 'settings_controls_group', descriptionKey: 'set_show_tour_sub', keywords: ['set_show_tour', 'set_show_welcome', 'set_animation_label'], icon: 'tour', category: 'settings', view: 'settings', subview: 'general', targetId: 'vm-settings-controls', detail: 'interface', focusId: 'animation-level-select' },
        { id: 'settings-shortcuts', labelKey: 'detail_shortcuts', descriptionKey: 'hotkeysSub', descriptionFeature: 'settings', keywords: ['detail_shortcuts'], icon: 'key', category: 'settings', view: 'settings', subview: 'general', targetId: 'vm-settings-shortcuts', detail: 'shortcuts', focusId: 'toggle-global-hotkeys' },
        { id: 'settings-appearance', labelKey: 'tab_appearance', descriptionKey: 'search_desc_appearance', keywords: ['search_kw_theme', 'search_kw_language', 'search_kw_font'], icon: 'palette', category: 'settings', view: 'settings', subview: 'appearance', targetId: 'vm-settings-appearance' },
        { id: 'settings-language', labelKey: 'set_pref_lang', descriptionKey: 'search_desc_language', keywords: ['search_kw_language', 'search_kw_locale'], icon: 'language', category: 'settings', view: 'settings', subview: 'appearance', targetId: 'pref-lang' },
        { id: 'settings-theme', labelKey: 'set_pref_theme', descriptionKey: 'search_desc_theme', keywords: ['search_kw_theme', 'search_kw_color'], icon: 'palette', category: 'settings', view: 'settings', subview: 'appearance', targetId: 'pref-theme' },
        { id: 'settings-font', labelKey: 'set_pref_font', descriptionKey: 'search_desc_font', keywords: ['search_kw_font', 'search_kw_text'], icon: 'text_fields', category: 'settings', view: 'settings', subview: 'appearance', targetId: 'pref-font' },
        { id: 'settings-maintenance', labelKey: 'tab_maintenance', descriptionKey: 'search_desc_maintenance', keywords: ['search_kw_backup', 'search_kw_diagnostics'], icon: 'build', category: 'settings', view: 'settings', subview: 'maintenance', targetId: 'pref-backup', detail: 'backup', focusId: 'btn-export-settings' },
        { id: 'settings-updates', labelKey: 'tab_updates', descriptionKey: 'search_desc_updates', keywords: ['search_kw_update', 'search_kw_channel'], icon: 'system_update', category: 'settings', view: 'settings', subview: 'updates', targetId: 'vm-settings-updates', detail: 'current', focusId: 'btn-check-updates' },
        { id: 'settings-info', labelKey: 'tab_info', descriptionKey: 'search_desc_info', keywords: ['search_kw_info', 'search_kw_version'], icon: 'info', category: 'settings', view: 'settings', subview: 'updates', targetId: 'vm-settings-info', detail: 'info', focusId: 'vm-info-heading' },
        { id: 'settings-backup', labelKey: 'set_backup', descriptionKey: 'set_backup_sub', keywords: ['search_kw_backup'], icon: 'backup', category: 'settings', view: 'settings', subview: 'maintenance', targetId: 'pref-backup', detail: 'backup', focusId: 'btn-export-settings' },
        { id: 'settings-automatic', labelKey: 'detail_automatic', descriptionKey: 'search_desc_automatic_updates', keywords: ['search_kw_update'], icon: 'autorenew', category: 'settings', view: 'settings', subview: 'maintenance', targetId: 'vm-auto-update-preferences', detail: 'auto', focusId: 'toggle-auto-updates' },
        { id: 'settings-diagnostics', labelKey: 'set_diagnostics', descriptionKey: 'set_diagnostics_sub', keywords: ['search_kw_diagnostics'], icon: 'build', category: 'settings', view: 'settings', subview: 'maintenance', targetId: 'pref-diagnostics', detail: 'diagnostics', focusId: 'btn-export-diagnostics' },
    ];

    let dialog = null;
    let input = null;
    let resultList = null;
    let selectedIndex = 0;
    let visibleResults = [];
    let previousFocus = null;
    let highlightTimer = 0, navigation = 0;

    function normalize(value) {
        return String(value == null ? '' : value)
            .normalize('NFD')
            .replace(/[\u0300-\u036f]/g, '')
            .toLocaleLowerCase()
            .trim()
            .replace(/\s+/g, ' ');
    }

    function rankEntries(query, entries) {
        const q = normalize(query);
        const source = Array.isArray(entries) ? entries : [];
        if (!q) return source.slice(0, MAX_RESULTS);

        return source
            .map((entry, index) => {
                const label = normalize(entry.label);
                const description = normalize(entry.description);
                const keywords = (entry.keywords || []).map(normalize);
                const words = label.split(/\s+/);
                let score = Number.POSITIVE_INFINITY;

                if (label.startsWith(q)) score = 0;
                else if (words.some(word => word.startsWith(q))) score = 1;
                else if (label.includes(q)) score = 2;
                else if (keywords.some(keyword => keyword.includes(q))) score = 3;
                else if (description.includes(q)) score = 4;

                return { entry, index, score };
            })
            .filter(item => Number.isFinite(item.score))
            .sort((a, b) => a.score - b.score || a.index - b.index)
            .slice(0, MAX_RESULTS)
            .map(item => item.entry);
    }

    function translate(key) {
        if (!key) return '';
        const reorg = window.VoltUiReorg;
        if (reorg && typeof reorg.t === 'function') {
            const value = reorg.t(key);
            if (value && value !== key) return value;
        }
        if (window.I18n && typeof window.I18n.t === 'function') {
            const value = window.I18n.t(key);
            if (value && value !== key) return value;
        }
        return key;
    }

    function localizedCatalog() {
        return catalog.filter(entry => !entry.laptopOnly || document.documentElement?.dataset.vmHasBattery === 'true').map(entry => ({
            ...entry,
            label: translate(entry.labelKey),
            description: entry.descriptionFeature && window.I18n?.feature ? I18n.feature(entry.descriptionFeature, entry.descriptionKey) : translate(entry.descriptionKey),
            keywords: entry.keywords.map(translate),
        }));
    }

    function categoryLabel(category) {
        const groups = { overview: 'nav_main', monitoring: 'nav_main', power: 'nav_energy', automations: 'nav_energy', system: 'nav_tools', widgets: 'nav_tools', settings: 'nav_settings' };
        return translate(groups[category] || 'nav_tools');
    }

    function escapeHtml(value) {
        return String(value == null ? '' : value)
            .replaceAll('&', '&amp;')
            .replaceAll('<', '&lt;')
            .replaceAll('>', '&gt;')
            .replaceAll('"', '&quot;')
            .replaceAll("'", '&#39;');
    }

    function setSelected(index) {
        if (!visibleResults.length) {
            selectedIndex = 0;
            input?.removeAttribute('aria-activedescendant');
            return;
        }
        selectedIndex = (index + visibleResults.length) % visibleResults.length;
        resultList?.querySelectorAll('.vm-search-option').forEach((node, optionIndex) => {
            const active = optionIndex === selectedIndex;
            node.classList.toggle('is-active', active);
            node.setAttribute('aria-selected', active ? 'true' : 'false');
            if (active) {
                input?.setAttribute('aria-activedescendant', node.id);
                node.scrollIntoView({ block: 'nearest' });
            }
        });
    }

    function resultMarkup(entry, index) {
        const description = entry.description
            ? '<span class="vm-search-option__description">' + escapeHtml(entry.description) + '</span>'
            : '';
        return `<button type="button" role="option" id="vm-search-option-${escapeHtml(entry.id)}"
            class="vm-search-option${index === selectedIndex ? ' is-active' : ''}"
            aria-selected="${index === selectedIndex ? 'true' : 'false'}" data-search-index="${index}">
            <span class="vm-search-option__icon material-symbols-outlined" aria-hidden="true">${escapeHtml(entry.icon)}</span>
            <span class="vm-search-option__content">
                <span class="vm-search-option__label">${escapeHtml(entry.label)}</span>
                <span class="vm-search-option__path">${escapeHtml(categoryLabel(entry.category))}</span>
                ${description}
            </span>
        </button>`;
    }

    function renderResults() {
        if (!resultList || !input) return;
        visibleResults = rankEntries(input.value, localizedCatalog());
        selectedIndex = Math.min(selectedIndex, Math.max(0, visibleResults.length - 1));

        if (!visibleResults.length) {
            resultList.innerHTML = `<div class="vm-search-empty" role="status">${escapeHtml(translate('search_empty'))}</div>`;
            input.removeAttribute('aria-activedescendant');
            return;
        }

        resultList.innerHTML = visibleResults.map(resultMarkup).join('');
        setSelected(selectedIndex);
    }

    function ensureDialog() {
        if (dialog) return dialog;
        dialog = document.createElement('div');
        dialog.id = 'vm-global-search';
        dialog.className = 'vm-search-overlay hidden';
        dialog.setAttribute('aria-hidden', 'true');
        dialog.innerHTML = `
            <section class="vm-search-dialog" role="dialog" aria-modal="true" aria-labelledby="vm-search-title">
                <h2 class="sr-only" id="vm-search-title">${escapeHtml(translate('search_title'))}</h2>
                <div class="vm-search-input-row">
                    <span class="material-symbols-outlined" aria-hidden="true">search</span>
                    <input id="vm-global-search-input" class="vm-search-input" type="search"
                        autocomplete="off" spellcheck="false" role="combobox"
                        aria-autocomplete="list" aria-expanded="true"
                        aria-controls="vm-global-search-results"
                        placeholder="${escapeHtml(translate('search_placeholder'))}">
                    <kbd class="vm-search-kbd">Ctrl K</kbd>
                </div>
                <div id="vm-global-search-results" class="vm-search-results" role="listbox"
                    aria-label="${escapeHtml(translate('search_title'))}"></div>
                <footer class="vm-search-footer">
                    <span>${escapeHtml(translate('search_hint'))}</span>
                </footer>
            </section>`;
        document.body.appendChild(dialog);
        input = dialog.querySelector('#vm-global-search-input');
        resultList = dialog.querySelector('#vm-global-search-results');

        input.addEventListener('input', () => {
            selectedIndex = 0;
            renderResults();
        });
        input.addEventListener('keydown', onInputKeydown);
        resultList.addEventListener('mousemove', event => {
            const option = event.target.closest?.('[data-search-index]');
            if (!option) return;
            const nextIndex = Number(option.dataset.searchIndex);
            if (nextIndex !== selectedIndex) setSelected(nextIndex);
        });
        resultList.addEventListener('click', event => {
            const option = event.target.closest?.('[data-search-index]');
            if (!option) return;
            const entry = visibleResults[Number(option.dataset.searchIndex)];
            if (entry) openResult(entry);
        });
        dialog.addEventListener('mousedown', event => {
            if (event.target === dialog) close();
        });
        return dialog;
    }

    function updateLocalizedUi() {
        updateSearchButton();
        if (!dialog) return;
        const title = dialog.querySelector('#vm-search-title');
        const footer = dialog.querySelector('.vm-search-footer span');
        if (title) title.textContent = translate('search_title');
        if (input) input.placeholder = translate('search_placeholder');
        if (resultList) resultList.setAttribute('aria-label', translate('search_title'));
        if (footer) footer.textContent = translate('search_hint');
        renderResults();
    }

    function updateSearchButton() {
        const button = document.getElementById('vm-global-search-button');
        if (!button) return;
        const label = translate('search_button');
        button.setAttribute('aria-label', label);
        button.title = label + ' (Ctrl+K)';
    }

    function open() {
        ensureDialog();
        if (!dialog.classList.contains('hidden')) return;
        ++navigation;
        previousFocus = typeof HTMLElement !== 'undefined' && document.activeElement instanceof HTMLElement
            ? document.activeElement : null;
        selectedIndex = 0;
        input.value = '';
        updateLocalizedUi();
        dialog.classList.remove('hidden');
        dialog.setAttribute('aria-hidden', 'false');
        document.documentElement.classList.add('vm-search-open');
        const focusInput = () => { if (!dialog.classList.contains('hidden')) input.focus({ preventScroll: true }); };
        if (typeof requestAnimationFrame === 'function') requestAnimationFrame(focusInput);
        else setTimeout(focusInput, 0);
    }

    function close(options) {
        if (!dialog || dialog.classList.contains('hidden')) return;
        dialog.classList.add('hidden');
        dialog.setAttribute('aria-hidden', 'true');
        document.documentElement.classList.remove('vm-search-open');
        input?.removeAttribute('aria-activedescendant');
        if (options?.restoreFocus !== false && previousFocus && document.contains(previousFocus)) {
            previousFocus.focus({ preventScroll: true });
        }
        previousFocus = null;
    }

    function onInputKeydown(event) {
        if (event.key === 'ArrowDown') {
            event.preventDefault();
            setSelected(selectedIndex + 1);
        } else if (event.key === 'ArrowUp') {
            event.preventDefault();
            setSelected(selectedIndex - 1);
        } else if (event.key === 'Enter') {
            event.preventDefault();
            const entry = visibleResults[selectedIndex];
            if (entry) openResult(entry);
        } else if (event.key === 'Escape') {
            event.preventDefault();
            close();
        }
    }

    function waitFrame() {
        return new Promise(resolve => {
            if (typeof requestAnimationFrame === 'function') requestAnimationFrame(resolve);
            else setTimeout(resolve, 16);
        });
    }

    async function waitForTarget(targetId) {
        if (!targetId) return null;
        const started = Date.now();
        while (Date.now() - started < TARGET_WAIT_MS) {
            const target = document.getElementById(targetId);
            if (target && target.isConnected) return target;
            await waitFrame();
        }
        return document.getElementById(targetId);
    }

    const focusSelector = 'button, a[href], input, select, textarea, summary, [tabindex]:not([tabindex="-1"])';

    function visible(element) {
        return !!element && element.isConnected !== false && !element.hidden &&
            !element.closest?.('[hidden], [inert], [aria-hidden="true"]') &&
            (!element.getClientRects || element.getClientRects().length > 0) &&
            (!window.getComputedStyle || window.getComputedStyle(element).visibility === 'visible');
    }

    function canFocus(element) {
        return visible(element) && !element.disabled && element.getAttribute?.('aria-disabled') !== 'true';
    }

    function findFocusable(target) {
        if (!target) return null;
        if (target.matches(focusSelector) && canFocus(target)) return target;
        const first = target.querySelector?.(focusSelector);
        if (canFocus(first)) return first;
        return Array.from(target.querySelectorAll?.(focusSelector) || []).find(canFocus);
    }

    function prefersReducedMotion() {
        return typeof matchMedia === 'function' &&
            matchMedia('(prefers-reduced-motion: reduce)').matches;
    }

    function highlightTarget(target) {
        if (!target) return;
        clearTimeout(highlightTimer);
        document.querySelectorAll('.vm-search-target-highlight')
            .forEach(node => node.classList.remove('vm-search-target-highlight'));
        target.classList.add('vm-search-target-highlight');
        highlightTimer = setTimeout(() => {
            target.classList.remove('vm-search-target-highlight');
        }, HIGHLIGHT_MS);
    }

    async function navigate(entry) {
        const router = window.VoltUiReorg;
        if (!router || typeof router.activateView !== 'function') {
            return { navigated: false, focused: false };
        }

        const token = ++navigation;
        if (router.navigateTo) {
            if (!router.navigateTo(entry.view, entry.subview, entry.detail)) return { navigated: false, focused: false };
        } else {
            router.activateView(entry.view, true);
            if (entry.subview) router.activateSubview?.(entry.view, entry.subview);
        }
        if (entry.disclosureId) {
            const disclosure = document.getElementById(entry.disclosureId);
            if (disclosure) disclosure.open = true;
        }

        const before = document.activeElement;
        await waitFrame();
        // Indexed pages have a real, persistent selected tab. If a lazy control
        // is missing or disabled now, focus the tab once, not the control later.
        const target = entry.detail ? document.getElementById(entry.targetId) : await waitForTarget(entry.targetId);
        const state = router.state;
        if (token !== navigation || (state && (state.view !== entry.view ||
            (entry.subview && state.subviews[state.view] !== entry.subview) ||
            (entry.detail && state.details[entry.subview] !== entry.detail))) ||
            (document.activeElement && document.activeElement !== before && document.activeElement !== document.body))
            return { navigated: true, focused: false, cancelled: true };

        let focusable = entry.focusId ? document.getElementById(entry.focusId) : findFocusable(target);
        if (!canFocus(focusable)) {
            const tabs = [entry.detail && 'vm-detail-tab-' + entry.subview + '-' + entry.detail,
                entry.subview && 'vm-tab-' + entry.view + '-' + entry.subview];
            focusable = tabs.map(id => id && document.getElementById(id)).find(canFocus);
        }
        const destination = focusable && (entry.detail || entry.focusId) ? focusable : visible(target) ? target : focusable;
        if (destination) {
            destination.scrollIntoView({
                behavior: prefersReducedMotion() ? 'auto' : 'smooth',
                block: 'center',
                inline: 'nearest'
            });
            if (focusable) focusable.focus({ preventScroll: true });
            highlightTarget(entry.highlightRow && visible(target) ? target : destination);
        }
        return { navigated: true, focused: !!focusable && document.activeElement === focusable };
    }

    async function openResult(entry) {
        const origin = previousFocus;
        close({ restoreFocus: false });
        const result = await navigate(entry);
        if (!result.focused && !result.cancelled && origin && document.contains(origin) &&
            (!document.activeElement || document.activeElement === document.body || document.activeElement === input)) {
            origin.focus({ preventScroll: true });
        }
    }

    function onDocumentKeydown(event) {
        if (event.ctrlKey && !event.altKey && !event.shiftKey && event.key.toLowerCase() === 'k') {
            event.preventDefault();
            open();
            return;
        }
        if (event.key === 'Escape' && dialog && !dialog.classList.contains('hidden')) {
            event.preventDefault();
            close();
        }
    }

    function wireSearchButton() {
        const button = document.getElementById('vm-global-search-button');
        if (!button || button.dataset.vmSearchWired === 'true') return;
        button.dataset.vmSearchWired = 'true';
        button.addEventListener('click', open);
        button.disabled = false;
        button.classList.remove('opacity-50', 'pointer-events-none');
        updateSearchButton();
    }

    function boot() {
        wireSearchButton();
        document.addEventListener('voltuiready', wireSearchButton);
        document.addEventListener('langchanged', updateLocalizedUi);
        document.addEventListener('voltbatteryavailabilitychanged', () => { if (dialog) renderResults(); });
        document.addEventListener('keydown', onDocumentKeydown);
    }

    api.catalog = catalog;
    api.normalize = normalize;
    api.rankEntries = rankEntries;
    api.localizedCatalog = localizedCatalog;
    api.open = open;
    api.close = close;
    api.navigate = navigate;

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', boot, { once: true });
    } else {
        boot();
    }
})();


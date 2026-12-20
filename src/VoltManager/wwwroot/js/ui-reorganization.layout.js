/**
 * Static view and navigation layout for the VoltManager UI reorganization.
 */
(function () {
    'use strict';

    const api = window.VoltUiReorg = window.VoltUiReorg || {};

    api.lang = function () {
        return window.I18n && I18n.getLang ? I18n.getLang() : 'it';
    };

    api.t = function (key, params) {
        const lang = api.lang();
        let value = window.I18n && I18n.feature
            ? I18n.feature('uiReorganization', key, lang)
            : key;
        Object.entries(params || {}).forEach(([name, replacement]) => {
            value = value.replaceAll('{' + name + '}', String(replacement));
        });
        return value;
    };

    api.el = id => document.getElementById(id);

    function statusCard(icon, label, id, laptopOnly) {
        return `<div class="vm-status-card"${laptopOnly ? ' data-vm-laptop-only' : ''}>
            <div class="vm-status-card__header">
                <span class="material-symbols-outlined" aria-hidden="true">${icon}</span>
                <span class="vm-status-card__label" data-vm-i18n="${label}"></span>
            </div>
            <strong id="${id}">--</strong>
        </div>`;
    }

    function quick(icon, label, action) {
        return `<button type="button" class="vm-quick-action" data-vm-action="${action}">
            <span class="material-symbols-outlined" aria-hidden="true">${icon}</span><span data-vm-i18n="${label}"></span>
        </button>`;
    }

    function metric(icon, label, id, meter) {
        return `<article class="vm-compact-metric">
            <div class="vm-compact-metric__top"><span class="material-symbols-outlined" aria-hidden="true">${icon}</span><span data-vm-i18n="${label}"></span><strong id="${id}">--</strong></div>
            <div class="vm-meter"><span id="${meter}"></span></div>
        </article>`;
    }

    function summary(icon, label, id) {
        return `<div class="vm-summary-row"><span class="material-symbols-outlined" aria-hidden="true">${icon}</span><span data-vm-i18n="${label}"></span><strong id="${id}">--</strong></div>`;
    }

    function subnav(group, items) {
        return `<div class="vm-subnav" role="tablist" data-vm-subnav="${group}">
            ${items.map((item, index) => `<button type="button" class="vm-subnav__item${index ? '' : ' active'}"
                id="vm-tab-${group}-${item.id}" aria-controls="vm-panel-${group}-${item.id}"
                data-vm-subnav-group="${group}" data-vm-subnav-target="${item.id}"${group === 'monitoring' && item.id === 'battery' ? ' data-vm-laptop-only' : ''}
                role="tab" aria-selected="${index ? 'false' : 'true'}" tabindex="${index ? '-1' : '0'}">
                <span class="material-symbols-outlined" aria-hidden="true">${item.icon}</span><span data-vm-i18n="${item.label}"></span>
            </button>`).join('')}
        </div>`;
    }

    function panel(group, id, html, active) {
        return `<div class="vm-subview vm-ui-group${active ? ' active' : ' hidden'}" id="vm-panel-${group}-${id}"
            data-vm-panel-group="${group}" data-vm-panel="${id}" role="tabpanel"
            aria-labelledby="vm-tab-${group}-${id}">${html}</div>`;
    }

    function denseShell(group, items, panels) {
        return `<div class="vm-dense-shell vm-ui-group" data-vm-dense="${group}">
            <aside class="vm-dense-shell__rail">${subnav(group, items)}</aside>
            <div class="vm-subview-stack vm-dense-shell__content vm-ui-group">${panels}</div>
        </div>`;
    }

    function view(id, title, subtitle, html) {
        const section = document.createElement('section');
        section.id = api.el('view-' + id) ? 'vm-view-' + id : 'view-' + id;
        section.className = 'view vm-reorg-view flex-1 flex-col hidden';
        section.dataset.vmView = id;
        section.innerHTML = `<div class="vm-view-heading"><div class="vm-ui-group">
            <h2 class="vm-view-title text-on-surface" data-vm-i18n="${title}"></h2>
            <p class="vm-view-subtitle text-on-surface-variant" data-vm-i18n="${subtitle}"></p>
        </div></div>${html}`;
        return section;
    }

    function overview() {
        return view('overview', 'overview_title', 'overview_subtitle', `
            <div class="vm-overview-grid">
                <section class="vm-ui-panel vm-section-card vm-overview-controls">
                  <div class="vm-overview-status">
                    <h3 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">info</span><span data-vm-i18n="overview_current_state"></span></h3>
                    <div class="vm-status-grid">
                        ${statusCard('electric_bolt', 'status_plan', 'ov-status-plan')}
                        ${statusCard('power', 'status_power', 'ov-status-power', true)}
                        ${statusCard('monitor_heart', 'status_monitoring', 'ov-status-monitoring')}
                        ${statusCard('lock_clock', 'status_override', 'ov-status-override')}
                        ${statusCard('automation', 'status_automation', 'ov-status-automation')}
                    </div>
                  </div>
                  <div class="vm-overview-actions">
                    <h3 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">bolt</span><span data-vm-i18n="overview_quick_controls"></span></h3>
                    <div class="vm-quick-grid">
                        ${quick('battery_saver', 'quick_saver', 'saver')}
                        ${quick('balance', 'quick_balanced', 'balanced')}
                        ${quick('speed', 'quick_performance', 'performance')}
                        ${quick('autorenew', 'quick_automatic', 'automatic')}
                        ${quick('sports_esports', 'quick_gaming', 'gaming')}
                        ${quick('bedtime_off', 'quick_keep_awake', 'keep-awake')}
                    </div>
                  </div>
                </section>
                <section class="vm-ui-panel vm-section-card vm-overview-readings">
                    <div class="vm-section-title-row">
                        <h3 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">memory</span><span data-vm-i18n="overview_metrics"></span></h3>
                        <button type="button" class="btn-ghost vm-ui-control vm-section-action" data-vm-go="monitoring"><span data-vm-i18n="open_monitoring"></span></button>
                    </div>
                    <div class="vm-compact-metrics">
                        ${metric('developer_board', 'metric_cpu', 'ov-metric-cpu', 'ov-meter-cpu')}
                        ${metric('dns', 'metric_gpu', 'ov-metric-gpu', 'ov-meter-gpu')}
                        ${metric('memory_alt', 'metric_ram', 'ov-metric-ram', 'ov-meter-ram')}
                        ${metric('hard_drive', 'metric_disk', 'ov-metric-disk', 'ov-meter-disk')}
                    </div>
                </section>
            </div>
            <section id="vm-brightness-card" class="vm-ui-panel vm-section-card" data-vm-brightness-only data-vm-laptop-only>
                <h3 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">brightness_6</span><span data-vm-i18n="brightness_title"></span></h3>
                <p class="vm-brightness-sub" data-vm-i18n="brightness_sub"></p>
                <div class="vm-brightness-controls">
                    <button type="button" id="vm-brightness-decrease" class="vm-brightness-button" aria-label="Decrease brightness"><span class="material-symbols-outlined" aria-hidden="true">brightness_low</span></button>
                    <input id="vm-brightness-range" type="range" min="0" max="100" step="1" value="50" aria-label="Screen brightness">
                    <button type="button" id="vm-brightness-increase" class="vm-brightness-button" aria-label="Increase brightness"><span class="material-symbols-outlined" aria-hidden="true">brightness_high</span></button>
                    <output id="vm-brightness-value" for="vm-brightness-range">--%</output>
                </div>
            </section>
            <section class="vm-ui-panel vm-section-card">
                <div class="vm-section-title-row">
                    <h3 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">automation</span><span data-vm-i18n="overview_automation"></span></h3>
                    <button type="button" class="btn-ghost vm-ui-control vm-section-action" data-vm-go="automations"><span data-vm-i18n="open_automations"></span></button>
                </div>
                <div class="vm-automation-summary">
                    ${summary('tune', 'auto_cpu_rules', 'ov-auto-rules')}
                    ${summary('app_shortcut', 'auto_app_profile', 'ov-auto-profile')}
                    ${summary('sports_esports', 'auto_gaming', 'ov-auto-gaming')}
                    ${summary('schedule', 'auto_scheduled', 'ov-auto-scheduled')}
                </div>
            </section>`);
    }

    function monitoring() {
        return view('monitoring', 'monitoring_title', 'monitoring_subtitle',
            denseShell('monitoring', [
                { id: 'hardware', icon: 'memory', label: 'tab_hardware' },
                { id: 'processes', icon: 'process_chart', label: 'tab_processes' },
                { id: 'battery', icon: 'battery_horiz_075', label: 'tab_battery' }
            ], `
                ${panel('monitoring', 'hardware', '<section class="vm-ui-panel vm-section-card"><div id="vm-monitoring-hardware" class="vm-ui-group"></div></section>', true)}
                ${panel('monitoring', 'processes', '<section class="vm-ui-panel vm-section-card"><div id="vm-monitoring-processes" class="vm-ui-group"></div></section>', false)}
                ${panel('monitoring', 'battery', '<section class="vm-ui-panel vm-section-card" data-vm-laptop-only><div id="vm-monitoring-battery" class="vm-stack vm-ui-group"><p id="battery-data-status" class="vm-read-status hidden" role="status"></p></div></section>', false)}
            `));
    }

    function storageCard() {
        return `<section class="vm-ui-panel vm-section-card vm-storage">
                    <div class="vm-section-title-row">
                        <h3 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">hard_drive</span><span data-vm-i18n="tab_storage"></span></h3>
                        <button type="button" class="btn-ghost vm-ui-control" id="storage-refresh" disabled><span class="material-symbols-outlined" aria-hidden="true">refresh</span><span data-vm-i18n="storage_refresh"></span></button>
                    </div>
                    <div class="vm-storage-drive-picker">
                        <label for="storage-drive" class="vm-storage-drive-label" data-vm-i18n="storage_drive"></label>
                        <select id="storage-drive" class="vm-storage-drive-select" disabled></select>
                    </div>
                    <dl id="storage-summary" class="vm-storage-summary"></dl>
                    <div class="vm-divider"></div>
                    <div class="vm-section-title-row vm-storage-details-head">
                        <h4 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">folder_open</span><span data-vm-i18n="storage_details"></span></h4>
                        <button type="button" class="btn-primary vm-ui-control" id="storage-analyze" disabled><span class="material-symbols-outlined" aria-hidden="true">search</span><span data-vm-i18n="storage_analyze"></span></button>
                    </div>
                    <p class="vm-panel-hint text-on-surface-variant" data-vm-i18n="storage_hint"></p>
                    <p id="storage-status" role="status" aria-live="polite"></p>
                    <div class="vm-storage-table-wrap"><table class="vm-storage-table"><caption class="sr-only" data-vm-i18n="storage_details"></caption>
                        <thead><tr><th scope="col" data-vm-i18n="storage_name"></th><th scope="col" data-vm-i18n="storage_size"></th></tr></thead>
                        <tbody id="storage-entries"></tbody></table></div>
                </section>`;
    }

    function powerPlans() {
        return view('power-plans', 'power_title', 'power_subtitle',
            denseShell('power-plans', [
                { id: 'active', icon: 'bolt', label: 'tab_active_plan' },
                { id: 'source', icon: 'power', label: 'tab_power_source' },
                { id: 'keep-awake', icon: 'bedtime_off', label: 'tab_keep_awake' },
                { id: 'advanced', icon: 'tune', label: 'tab_advanced' }
            ], `
                ${panel('power-plans', 'active', `<section class="vm-ui-panel vm-section-card">
                    <p class="vm-panel-hint text-on-surface-variant" data-vm-i18n="active_plan_hint"></p><div id="vm-power-active" class="vm-power-module"></div>
                </section><section class="vm-ui-panel vm-section-card vm-plan-history-card"><details class="vm-disclosure" id="vm-power-history-disclosure"><summary><span class="material-symbols-outlined" aria-hidden="true">history</span><span data-vm-i18n="tab_plan_history"></span></summary><div class="vm-disclosure__body"><div id="vm-power-history"></div></div></details></section>`, true)}
                ${panel('power-plans', 'source', `<section class="vm-ui-panel vm-section-card">
                    <div class="vm-detail-index" data-vm-detail-group="source">${detailIndex('power-plans', 'source', [
                        { key: 'screen', icon: 'bedtime', label: 'detail_screen', body: '<div id="power-timeouts-mount"></div>' },
                        { key: 'battery', icon: 'battery_horiz_075', label: 'detail_battery', body: `
                            <h3 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">tune</span><span data-vm-i18n="power_source_behavior_title"></span></h3>
                            <div id="vm-power-source" class="vm-stack"></div>` }
                    ])}</div>
                </section>`, false)}
                ${panel('power-plans', 'keep-awake', `<section class="vm-ui-panel vm-section-card">
                    <div id="vm-keep-awake"></div>
                </section>`, false)}
                ${panel('power-plans', 'advanced', `<section class="vm-ui-panel vm-section-card">${advancedIndex()}</section>`, false)}
            `));
    }

    function automations() {
        return view('automations', 'automations_title', 'automations_subtitle',
            denseShell('automations', [
                { id: 'rules', icon: 'tune', label: 'tab_cpu_rules' },
                { id: 'profiles', icon: 'app_shortcut', label: 'tab_app_profiles' },
                { id: 'gaming', icon: 'sports_esports', label: 'tab_gaming' },
                { id: 'scheduled', icon: 'schedule', label: 'tab_scheduled' }
            ], `
                ${panel('automations', 'rules', `<section class="vm-ui-panel vm-section-card">
                    <div id="vm-automation-master" class="vm-automation-master"></div>
                    <div class="vm-ui-section vm-rules-summary">
                        <span class="material-symbols-outlined" aria-hidden="true">rule</span><span data-vm-i18n="rules_summary"></span><strong id="vm-rules-count">--</strong>
                    </div><div id="vm-automation-rules" class="vm-ui-group"></div>
                    <details class="vm-disclosure vm-disclosure--secondary" id="vm-rules-sampling">
                        <summary><span class="material-symbols-outlined" aria-hidden="true">schedule</span><span data-vm-i18n="rules_sampling_details"></span></summary>
                        <div class="vm-disclosure__body" id="vm-automation-sampling"></div>
                    </details>
                </section>`, true)}
                ${panel('automations', 'profiles', '<section class="vm-ui-panel vm-section-card"><div id="vm-automation-profiles" class="vm-ui-group"></div></section>', false)}
                ${panel('automations', 'gaming', `<section class="vm-ui-panel vm-section-card vm-gaming-stack">
                    <div id="vm-automation-gaming"></div>
                    <div id="vm-automation-detection"></div>
                    <div id="vm-automation-protections"></div>
                    <div class="vm-detail-index" data-vm-detail-group="gaming">${detailIndex('automations', 'gaming', [
                        { key: 'detection', icon: 'tune', label: 'detail_detection', body: '<div id="vm-gaming-detection-settings"></div>' },
                        { key: 'rules', icon: 'rule', label: 'detail_rules', body: '<div id="vm-gaming-app-rules"></div>' },
                        { key: 'idle', icon: 'schedule', label: 'detail_idle', body: '<div id="vm-gaming-idle-settings"></div>' }
                    ])}</div>
                </section>`, false)}
                ${panel('automations', 'scheduled', '<section class="vm-ui-panel vm-section-card"><div id="vm-system-scheduled" class="vm-ui-group"></div></section>', false)}
            `));
    }

    function systemTools() {
        return view('system-tools', 'system_title', 'system_subtitle',
            denseShell('system-tools', [
                { id: 'storage', icon: 'hard_drive', label: 'tab_storage' },
                { id: 'startup', icon: 'rocket_launch', label: 'tab_startup' },
                { id: 'memory', icon: 'memory', label: 'tab_memory' }
            ], `
                ${panel('system-tools', 'storage', storageCard(), true)}
                ${panel('system-tools', 'startup', '<section class="vm-ui-panel vm-section-card"><div id="vm-system-startup" class="vm-ui-group"></div></section>', false)}
                ${panel('system-tools', 'memory', '<section class="vm-ui-panel vm-section-card"><p class="vm-panel-hint text-on-surface-variant" data-vm-i18n="memory_hint"></p><div id="vm-system-memory" class="vm-stack vm-ui-group"></div></section>', false)}
            `));
    }

    function widgets() {
        return view('widgets', 'widgets_title', 'widgets_subtitle',
            denseShell('widgets', [
                { id: 'widget', icon: 'widgets', label: 'tab_widgets_catalog' },
                { id: 'appearance', icon: 'palette', label: 'tab_widgets_appearance' },
                { id: 'launcher', icon: 'apps', label: 'tab_widgets_launcher' }
            ], `
                ${panel('widgets', 'widget', `<section class="vm-ui-panel vm-section-card vm-widgets-catalog">
                    <div class="vm-widget-filters" role="group" aria-labelledby="vm-tab-widgets-widget">
                        <button type="button" class="vm-widget-filter active" data-widget-filter="all" aria-pressed="true"><span data-vm-i18n="filter_all"></span></button>
                        <button type="button" class="vm-widget-filter" data-widget-filter="active" aria-pressed="false"><span data-vm-i18n="filter_active"></span></button>
                        <button type="button" class="vm-widget-filter" data-widget-filter="disabled" aria-pressed="false"><span data-vm-i18n="filter_disabled"></span></button>
                    </div>
                    <p class="vm-empty-state hidden" id="vm-widget-filter-empty" role="status" aria-hidden="true">
                        <span class="material-symbols-outlined" aria-hidden="true">filter_alt_off</span>
                        <span data-vm-i18n="widget_filter_empty"></span>
                        <button type="button" class="btn-ghost vm-ui-control" data-widget-filter="all" data-vm-i18n="widget_filter_show_all"></button>
                    </p>
                    <div id="vm-widgets-content" class="vm-ui-group"></div>
                </section>`, true)}
                ${panel('widgets', 'appearance', '<section class="vm-ui-panel vm-section-card"><div id="vm-widgets-appearance" class="vm-ui-group"></div></section>', false)}
                ${panel('widgets', 'launcher', '<section class="vm-ui-panel vm-section-card"><div id="vm-widgets-launcher" class="vm-ui-group"></div></section>', false)}
            `));
    }

    // The local index is deliberately separate from the page router's subnav.
    // Each entry owns a single persistent panel; only its visibility changes.
    function detailNav(view, group, entries) {
        const caption = 'vm-detail-caption-' + group;
        return `<div class="vm-detail-nav"${group === 'source' ? ' data-vm-laptop-only' : ''}>
            <p class="vm-detail-caption" id="${caption}" data-vm-i18n="detail_index"></p>
            <div class="vm-detail-tabs" role="tablist" data-vm-detail-list="${group}"
                 aria-labelledby="vm-tab-${view}-${group} ${caption}" aria-orientation="horizontal">
                ${entries.map(({key, icon, label}, i) => `<button type="button" role="tab"
                    id="vm-detail-tab-${group}-${key}" data-vm-detail-tab="${key}" aria-controls="vm-detail-panel-${group}-${key}"
                    aria-selected="${i === 0}" tabindex="${i === 0 ? 0 : -1}">
                    <span class="material-symbols-outlined" aria-hidden="true">${icon}</span><span data-vm-i18n="${label}"></span></button>`).join('')}
            </div>
        </div>`;
    }

    function detailPane(group, key, body, first) {
        return `<section class="vm-detail-pane" role="tabpanel"
            id="vm-detail-panel-${group}-${key}" data-vm-detail-panel="${key}" aria-labelledby="vm-detail-tab-${group}-${key}"
            ${key === 'info' ? 'tabindex="0"' : ''}${first ? '' : ' hidden'}>${body}</section>`;
    }

    function detailIndex(view, group, entries) {
        return detailNav(view, group, entries) +
            entries.map(({key, body}, i) => detailPane(group, key, body, i === 0)).join('');
    }

    function advancedIndex() {
        // The two reader panels share one toolbar, read state and parameter snapshot.
        // Cleanup is independent and can be entered without ever mounting the editor.
        return `<div class="vm-detail-index" data-vm-detail-group="advanced">
            ${detailNav('power-plans', 'advanced', [
                { key: 'cpu', icon: 'developer_board', label: 'detail_cpu' },
                { key: 'devices', icon: 'memory_alt', label: 'detail_devices' },
                { key: 'cleanup', icon: 'delete_sweep', label: 'detail_cleanup' }
            ])}
            <div class="vm-detail-pane">
                <div id="vm-advanced-editor">
                    <div class="vm-advanced-warning"><span class="material-symbols-outlined" aria-hidden="true">info</span><span data-vm-i18n="advanced_hint"></span></div>
                    <div id="vm-power-advanced"><div class="hidden" id="adv-rows">
                        ${detailPane('advanced', 'cpu', '', true)}${detailPane('advanced', 'devices', '', false)}
                    </div></div>
                </div>
                ${detailPane('advanced', 'cleanup', `<div class="vm-advanced-cleanup">
                    <h3 class="vm-section-title"><span class="material-symbols-outlined" aria-hidden="true">delete_sweep</span><span data-vm-i18n="advanced_cleanup_title"></span></h3>
                    <p class="vm-panel-hint text-on-surface-variant" data-vm-i18n="advanced_cleanup_hint"></p>
                    <div id="vm-power-advanced-actions" class="vm-panel-actions"></div></div>`, false)}
            </div></div>`;
    }

    function settings() {
        return view('settings', 'settings_title', 'settings_subtitle',
            denseShell('settings', [
                { id: 'general', icon: 'settings', label: 'tab_general' },
                { id: 'appearance', icon: 'palette', label: 'tab_appearance' },
                { id: 'maintenance', icon: 'build', label: 'tab_maintenance' },
                { id: 'updates', icon: 'system_update', label: 'tab_updates' }
            ], `
                ${panel('settings', 'general', `<section class="vm-ui-panel vm-section-card">
                    <div id="vm-settings-general" class="vm-detail-index" data-vm-detail-group="general">
                        ${detailIndex('settings', 'general', [
                            { key: 'window', icon: 'desktop_windows', label: 'settings_window_group', body: '<div class="vm-setting-group" id="vm-settings-window"></div>' },
                            { key: 'interface', icon: 'tour', label: 'settings_controls_group', body: '<div class="vm-setting-group" id="vm-settings-controls"></div>' },
                            { key: 'shortcuts', icon: 'key', label: 'detail_shortcuts', body: '<div class="vm-setting-group" id="vm-settings-shortcuts"></div>' }
                        ])}
                    </div>
                </section>`, true)}
                ${panel('settings', 'appearance', `<section class="vm-ui-panel vm-section-card">
                    <p class="vm-panel-hint text-on-surface-variant" data-vm-i18n="settings_appearance_hint"></p><div id="vm-settings-appearance" class="vm-settings-list"></div>
                </section>`, false)}
                ${panel('settings', 'maintenance', `<div id="vm-settings-maintenance" class="vm-detail-index" data-vm-detail-group="maintenance">
                    ${detailIndex('settings', 'maintenance', [
                        { key: 'backup', icon: 'backup', label: 'detail_backup', body:
                            '<p id="vm-backup-status" class="vm-detail-status" role="status" aria-live="polite"></p>' },
                        { key: 'auto', icon: 'autorenew', label: 'detail_automatic', body:
                            '<h3 class="vm-detail-heading" data-vm-i18n="detail_automatic"></h3>' },
                        { key: 'diagnostics', icon: 'build', label: 'detail_diagnostics', body:
                            '<p id="vm-diagnostics-status" class="vm-detail-status" role="status" aria-live="polite"></p>' }
                    ])}</div>`, false)}
                ${panel('settings', 'updates', `<div class="vm-detail-index" data-vm-detail-group="updates">
                    ${detailIndex('settings', 'updates', [
                        { key: 'current', icon: 'system_update', label: 'detail_updates', body:
                            '<div id="vm-settings-updates" class="vm-stack vm-ui-group"></div>' },
                        { key: 'history', icon: 'history', label: 'changelog_panel', body: `
                            <details class="vm-disclosure" id="vm-changelog-disclosure">
                                <summary id="vm-changelog-summary"><span class="material-symbols-outlined" aria-hidden="true">history</span><span data-vm-i18n="changelog_panel"></span></summary>
                                <div class="vm-disclosure__body"><div class="vm-section-title-row">
                                    <p class="vm-panel-hint text-on-surface-variant" data-vm-i18n="changelog_compact_hint"></p>
                                    <div id="vm-changelog-actions"></div>
                                </div><div id="vm-settings-changelog" class="vm-stack"></div></div>
                            </details>` },
                        { key: 'info', icon: 'info', label: 'tab_info', body: `
                            <h3 class="vm-detail-heading"><span class="material-symbols-outlined" aria-hidden="true">info</span><span data-vm-i18n="detail_system_info"></span></h3>
                            <div id="vm-settings-info" class="vm-ui-group"></div>` }
                    ])}</div>`, false)}
            `));
    }

    api.installViews = function () {
        const main = api.el('main-content');
        if (!main || main.querySelector('.vm-reorg-view')) return;
        const first = main.querySelector('.view');
        const fragment = document.createDocumentFragment();
        [overview(), monitoring(), powerPlans(), automations(), systemTools(), widgets(), settings()]
            .forEach(section => fragment.appendChild(section));
        if (first) main.insertBefore(fragment, first);
        else main.appendChild(fragment);
        main.querySelectorAll('.view:not(.vm-reorg-view)').forEach(section => {
            section.classList.add('hidden', 'vm-legacy-view');
            section.setAttribute('aria-hidden', 'true');
        });
    };

    api.installSidebar = function () {
        const nav = api.el('nav-list');
        if (!nav) return;
        const item = (id, icon, label, footer = false) => `<li${footer ? ' class="vm-nav-footer-item"' : ''}><a class="nav-item flex items-center gap-3 text-on-surface-variant font-medium px-4 py-3 opacity-80 hover:bg-white/5 hover:text-secondary-fixed rounded-lg active:scale-[0.98]"
            data-view="${id}" href="#${id}"><span class="material-symbols-outlined" aria-hidden="true">${icon}</span><span class="text-body-md" data-vm-i18n="${label}"></span></a></li>`;
        nav.innerHTML = `
            <li class="nav-section-label is-first" aria-hidden="true" data-vm-i18n="nav_main"></li>
            ${item('overview', 'dashboard', 'nav_overview')}${item('monitoring', 'monitoring', 'nav_monitoring')}
            <li class="nav-section-label" aria-hidden="true" data-vm-i18n="nav_energy"></li>
            ${item('power-plans', 'bolt', 'nav_power_plans')}${item('automations', 'automation', 'nav_automations')}
            <li class="nav-section-label" aria-hidden="true" data-vm-i18n="nav_tools"></li>
            ${item('system-tools', 'construction', 'nav_system_tools')}${item('widgets', 'widgets', 'nav_widgets')}
            ${item('settings', 'settings', 'nav_settings', true)}
            <li class="hidden" aria-hidden="true"><a data-view="system" href="#"></a></li>`;
    };

    api.installTopStatus = function () {
        const header = document.querySelector('#app-main > header');
        if (!header || api.el('vm-top-status')) return;
        header.classList.add('vm-topbar');
        const actions = header.querySelector('.ml-auto');
        const strip = document.createElement('div');
        strip.id = 'vm-top-status';
        strip.className = 'vm-top-status';
        strip.innerHTML = `
            <div class="vm-status-rail">
                <div class="vm-status-item vm-status-item--plan"><span class="material-symbols-outlined" aria-hidden="true">bolt</span><span class="vm-status-item__label" data-vm-i18n="top_plan"></span><strong id="vm-top-plan">--</strong></div>
                <div class="vm-status-item vm-status-item--battery" id="vm-top-battery-chip"><span class="material-symbols-outlined" aria-hidden="true">battery_horiz_075</span><span class="vm-status-item__label" data-vm-i18n="top_battery"></span><strong id="vm-top-battery">--</strong></div>
                <div class="vm-status-item vm-status-item--automation"><span class="material-symbols-outlined" aria-hidden="true">automation</span><span class="vm-status-item__label" data-vm-i18n="top_automation"></span><strong id="vm-top-automation">--</strong></div>
            </div>
            <button type="button" id="vm-global-search-button" class="vm-search-trigger opacity-50 pointer-events-none" disabled aria-label="${api.t('search_button')}" title="${api.t('search_button')} (Ctrl+K)">
                <span class="material-symbols-outlined" aria-hidden="true">search</span>
            </button>`;
        if (actions) header.insertBefore(strip, actions);
        else header.appendChild(strip);
    };

    api.applyTranslations = function () {
        document.querySelectorAll('[data-vm-i18n]').forEach(node => {
            node.textContent = api.t(node.dataset.vmI18n);
        });
    };

    api.positionIndicator = function (link) {
        const indicator = api.el('nav-indicator');
        if (!indicator || !link) return;
        const parent = indicator.offsetParent || indicator.parentElement;
        if (!parent) return;
        const parentRect = parent.getBoundingClientRect();
        const linkRect = link.getBoundingClientRect();
        indicator.style.top = (linkRect.top - parentRect.top) + 'px';
        indicator.style.height = linkRect.height + 'px';
    };
})();

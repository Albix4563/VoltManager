import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { createI18n, loadSurfaceCatalogs } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { namespaces } from './i18n-catalogs.mjs';

function source(path) {
    return readFileSync(new URL('../' + path, import.meta.url), 'utf8');
}

const settings = [
    source('src/VoltManager/wwwroot/js/sections/settings/core.js'),
    source('src/VoltManager/wwwroot/js/sections/settings/updates-modal.js'),
    source('src/VoltManager/wwwroot/js/sections/settings/updates-section.js'),
    source('src/VoltManager/wwwroot/js/sections/settings/theme-chooser.js'),
    source('src/VoltManager/wwwroot/js/sections/settings/hotkeys.js'),
    source('src/VoltManager/wwwroot/js/sections/settings/appearance-settings.js'),
].join('\n');
const app = source('src/VoltManager/wwwroot/js/sections/overview/shell.js') + '\n' +
  source('src/VoltManager/wwwroot/js/sections/automations/scheduled.js');
const i18nIndex = source('src/VoltManager/wwwroot/js/i18n/index.js');
const i18nSerialized = JSON.stringify(namespaces);
const bridge = source('src/VoltManager/WebView/HostBridge.cs');
const router = source('src/VoltManager/wwwroot/js/core/router.js');
const indexHtml = source('src/VoltManager/wwwroot/index.html');

test('dynamically generated widget size keys remain translated in every language', async () => {
    const expected = { en: ['Mini', 'Medium', 'Large'], it: ['Mini', 'Medio', 'Grande'],
        es: ['Mini', 'Mediano', 'Grande'], zh: ['迷你', '中等', '大型'] };
    for (const [lang, labels] of Object.entries(expected)) {
        const doc = { documentElement: { lang: '' }, querySelectorAll: () => [], addEventListener() {}, dispatchEvent() {} };
        const view = { addEventListener() {} };
        const api = createI18n({
            surface: 'widget',
            load: loadSurfaceCatalogs,
            view,
            doc,
            storage: { getItem: () => lang, setItem() {} },
            Event: class {},
        });
        await api.ready;
        ['mini', 'medium', 'large'].forEach((size, index) =>
            assert.equal(api.t('widget_size_' + size), labels[index]));
    }
});

test('legacy Settings auto-shutdown UI stays removed while current scheduling remains wired', () => {
    assert.doesNotMatch(settings, /auto-shutdown-panel|normalizeAutoShutdownSettings|mountAutoShutdownUi|wireAutoShutdownUi/);
    assert.doesNotMatch(app, /removeLegacyAutoShutdownPanel/);
    assert.doesNotMatch(i18nSerialized, /set_pref_autoshutdown/);
    assert.match(app, /Host\.call\('schedulePowerAction'/);
    assert.match(app, /Host\.call\('getScheduledPowerAction'/);
});

test('frontend-orphaned bridge RPC cases stay removed', () => {
    for (const method of ['setActivePlan', 'setPreviewUpdates', 'refreshAppPowerProfiles']) {
        assert.doesNotMatch(bridge, new RegExp(`case "${method}"`));
    }
});

test('reorganized sidebar uses its hidden legacy route sentinel without a redundant mutation observer', () => {
    assert.match(indexHtml, /<li class="hidden" aria-hidden="true"><a data-view="system"/);
    assert.doesNotMatch(router, /suppressLegacySystemItem/);
});

test('orphaned i18n keys stay removed from every language block', () => {
    const orphanedKeys = [
        'adv_loading',
        'adv_title',
        'dash_detecting_cpu',
        'dash_detecting_gpu',
        'ram_title',
        'set_changelog_latest',
        'set_changelog_title',
        'set_pref_power_source_plan',
        'set_pref_power_source_plan_sub',
        'set_startup_add',
        'set_startup_disabled',
        'set_startup_enabled',
        'set_startup_refresh',
        'set_startup_sub',
        'set_startup_title',
        'upd_banner_install',
        'upd_banner_sub',
        'upd_banner_title',
        'upd_toast_msg',
        'welcome_theme_sub',
        'widget_calendar_sub',
        'widget_clock_sub',
        'widget_plans_sub',
        'widget_position_auto',
        'widget_power_sub',
        'widget_temps_sub',
        'widget_usage_sub',
    ];
    for (const key of orphanedKeys) {
        for (const catalog of Object.values(namespaces.core)) {
            assert.equal(Object.hasOwn(catalog, key), false, `"${key}" must not be defined in core i18n`);
        }
    }
});

test('unused Tailwind utility rules stay removed from compiled base.css', () => {
    const appCss = source('src/VoltManager/wwwroot/css/base.css');
    const deadRules = [
        '.bg-gradient-to-r{background-image:linear-gradient(to right,var(--tw-gradient-stops))}',
        '.bg-primary-fixed-dim\\/5{background-color:rgba(191,197,228,.05)}',
        '.bottom-0{bottom:0}',
        '.break-all{word-break:break-all}',
        '.cursor-default{cursor:default}',
        '.h-96{height:24rem}',
        '.max-w-5xl{max-width:64rem}',
        '.mr-auto{margin-right:auto}',
        '.mt-xl{margin-top:32px}',
        '.pb-8{padding-bottom:2rem}',
        '.pt-8{padding-top:2rem}',
        '.pt-lg{padding-top:24px}',
        '.right-1\\/4{right:25%}',
        '.to-secondary-container{--tw-gradient-to:#00f1fe var(--tw-gradient-to-position)}',
        '.w-96{width:24rem}',
        '.left-1\\/4{left:25%}',
        '.h-\\[500px\\]{height:500px}',
        '.w-\\[500px\\]{width:500px}',
        '.from-\\[\\#006a70\\]',
        '.blur-\\[100px\\]',
        '.lg\\:col-span-5{',
        '.lg\\:col-span-7{',
        '.shadow-\\[0_0_10px_rgba',
        '.shadow-\\[0_0_20px_rgba',
        '.shadow-\\[0_0_8px_\\#00f1fe\\]',
        '.shadow-\\[0_0_8px_rgba',
        '.hover\\:shadow-\\[0_0_15px_rgba',
        '.mx-2{',
        '.blur-3xl',
    ];
    for (const rule of deadRules) {
        assert.equal(appCss.includes(rule), false, `unused CSS rule must stay removed: ${rule}`);
    }
});

test('removed frontend helpers, globals and aliases stay removed', () => {
    assert.equal(existsSync(new URL('../src/VoltManager/wwwroot/js/ui-reorganization.i18n.js', import.meta.url)), false);
    assert.equal(existsSync(new URL('../src/VoltManager/wwwroot/js/i18n.catalogs.js', import.meta.url)), false);
    assert.equal(existsSync(new URL('../src/VoltManager/wwwroot/js/i18n.js', import.meta.url)), false);
    assert.doesNotMatch(source('src/VoltManager/wwwroot/js/core/overlays/changelog.js'), /ui-reorganization\.i18n\.js/);
    assert.doesNotMatch(i18nIndex, /function\s+(getLanguages|getSupportedCodes|tf)\s*\(|const\s+translations\b|data-i18n-(title|placeholder|value)/);
    assert.doesNotMatch(i18nIndex, /^\s+(metadata|getSupportedCodes|normalizeLang|getLanguages|tf):/m);
    assert.doesNotMatch(i18nSerialized, /"empty_hardware"/);
    for (const file of ['sections/automations/app-profiles.js', 'sections/automations/detection.js']) {
        assert.doesNotMatch(source('src/VoltManager/wwwroot/js/' + file), /function\s+saveSettingsNow\b/);
    }
    assert.doesNotMatch(source('src/VoltManager/wwwroot/js/core/overlays/tips.js'), /__loadEnergyTipsFeature/);
    assert.doesNotMatch(source('src/VoltManager/wwwroot/js/core/overlays/tour.js'), /__loadTourFeature/);
    assert.doesNotMatch(source('src/VoltManager/wwwroot/js/theme.js'), /\bcolors:/);
    assert.doesNotMatch(source('src/VoltManager/wwwroot/js/core/font.js'), /\b(fonts|keys):/);
    assert.doesNotMatch(source('src/VoltManager/wwwroot/js/core/overlays/welcome.js'), /welcomeopened/);
    assert.doesNotMatch(settings, /upd_modal_snooze|upd_modal_skip|msg_update_snoozed|msg_update_skipped/);
});

test('unused power panel selectors stay removed from stylesheets', () => {
    for (const file of ['components.css', 'sections/automations.css', 'sections/power-plans.css', 'theme.css']) {
        const css = source('src/VoltManager/wwwroot/css/' + file);
        assert.doesNotMatch(css, /\.heavy-app-panel(?!-inner)/, file);
        assert.doesNotMatch(css, /\.keep-awake-panel(?!-inner)/, file);
    }
});

test('removed host members stay removed', () => {
    assert.doesNotMatch(source('src/VoltManager/Features/Monitoring/MemoryStatusService.cs'), /TrimParkedWorkingSets|EmptyWorkingSet/);
    assert.doesNotMatch(source('src/VoltManager/Features/Updates/UpdateCoordinator.cs'), /PromptRequested|TakeDeferredInstall|HasDeferredInstall/);
    assert.doesNotMatch(source('src/VoltManager/App.xaml.cs'), /TakeDeferredUpdateUrl|HasDeferredUpdate/);
    for (const file of ['IdlePowerGuardService.cs', 'PowerSourcePlanService.cs']) {
        assert.doesNotMatch(source('src/VoltManager/Features/Power/' + file), /\bClearSession\s*\(/, file);
    }
    assert.doesNotMatch(source('src/VoltManager/Features/SystemTools/StartupAppsService.cs'), /PickExecutablePath/);
    assert.doesNotMatch(source('src/VoltManager/Features/Widgets/WidgetManager.cs'), /HasOpenWindows/);
    assert.doesNotMatch(bridge, /_attachedCore/);
    assert.doesNotMatch(source('src/VoltManager.Supervisor/SupervisorContracts.cs'), /class\s+ProcessChild\b/);
    assert.doesNotMatch(source('src/VoltManager.Setup/Engine/I18n.cs'), /uninst_progress/);
});

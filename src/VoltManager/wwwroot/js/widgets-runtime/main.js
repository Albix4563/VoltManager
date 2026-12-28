import { Host as sharedHost, installBridge } from '../core/bridge.js';
import { apply as applyFont } from '../core/font.js';
import { classifyHardwareTier, resolveLevel } from '../core/animation-level.js';
import { publish } from '../core/host-globals.js';
import { I18n, createI18n } from '../i18n/index.js';
import {
    SIZES,
    WIDGET_TYPES,
    applyWidgetAppearance,
    mountShell,
    normalizeAppearance,
    reflectKeepAwake,
    reflectPin,
} from './chrome.js';

const RENDERER_LOADERS = {
    usage: () => import('./renderers/usage.js').then((m) => m.createUsageWidget),
    power: () => import('./renderers/power.js').then((m) => m.createPowerWidget),
    plans: () => import('./renderers/plans.js').then((m) => m.createPlansWidget),
    actions: () => import('./renderers/actions.js').then((m) => m.createActionsWidget),
    brightness: () => import('./renderers/brightness.js').then((m) => m.createBrightnessWidget),
};

export async function startWidgetRuntime({
    win = window,
    doc = document,
    Host = sharedHost,
    i18n = I18n,
    timers = {
        setTimeout: (...a) => win.setTimeout(...a),
        clearTimeout: (...a) => win.clearTimeout(...a),
        setInterval: (...a) => win.setInterval(...a),
        clearInterval: (...a) => win.clearInterval(...a),
    },
    DateCtor = Date,
    IntlObj = Intl,
    loadRenderer,
    installPlanOverride,
    publishThemeCatalog = () => {},
} = {}) {
    const params = new URLSearchParams(win.location.search);
    const type = WIDGET_TYPES.includes(params.get('w')) ? params.get('w') : 'actions';
    const size = SIZES.includes(params.get('s')) ? params.get('s') : 'medium';
    const root = doc.getElementById('widget-root');

    doc.documentElement.dataset.size = size;

    const state = {
        pinned: false,
        keepAwake: false,
        settingKeepAwake: false,
        resourceProfile: 'full',
        resourceReducedEffects: false,
        animationSetting: 'auto',
        animationHardwareTier: null,
        widgetAppearance: normalizeAppearance(null),
        locale: i18n?.getLocale ? i18n.getLocale() : 'it-IT',
    };

    let renderer = null;
    let pollTimer = null;
    let pollingBusy = false;

    const polling = {
        async run() {
            if (!renderer?.poll || doc.hidden || pollingBusy) return;
            pollingBusy = true;
            try { await renderer.poll(); } catch { }
            finally { pollingBusy = false; }
        },
        sync() {
            if (pollTimer != null) timers.clearInterval(pollTimer);
            pollTimer = null;
            if (!renderer?.poll || doc.hidden) return;
            void polling.run();
            const delay = state.resourceProfile === 'critical'
                ? 15000
                : (state.resourceProfile === 'gaming' || state.resourceProfile === 'workload') ? 10000 : 5000;
            pollTimer = timers.setInterval(() => { void polling.run(); }, delay);
        },
    };

    function setResolvedAnimationLevel(resolved) {
        doc.documentElement.dataset.animationLevel = resolved;
        doc.documentElement.dataset.anim = resolved;
    }

    function applyAnimationLevel(level) {
        state.animationSetting = ['auto', 'low', 'medium', 'high'].includes(level) ? level : 'auto';
        if (state.animationSetting !== 'auto') {
            setResolvedAnimationLevel(state.animationSetting);
            return;
        }
        if (!state.animationHardwareTier) return;
        setResolvedAnimationLevel(resolveLevel(state.animationSetting, state.animationHardwareTier));
    }

    function applyAnimationHardware(info) {
        if (!info) return;
        state.animationHardwareTier = classifyHardwareTier(info.ramTotalGb, info.logicalCores);
        doc.documentElement.dataset.hwTier = state.animationHardwareTier;
        applyAnimationLevel(state.animationSetting);
    }

    async function applySettings(res) {
        if (!res || !res.settings) return;
        if (i18n?.initFromSettings) await i18n.initFromSettings(res);
        applyAnimationLevel(res.settings.animationLevel || 'auto');
        applyFont(res.settings.font || 'inter');
        state.locale = i18n?.getLocale ? i18n.getLocale() : state.locale;
        publishThemeCatalog(res.themeCatalog || {});
        if (res.theme && win.VoltTheme) {
            win.VoltTheme.apply(res.theme.themeColor || res.settings.themeColor, res.theme.palette);
        }
        const item = res.settings.widgets && Array.isArray(res.settings.widgets.items)
            ? res.settings.widgets.items.find((i) => i.type === type)
            : null;
        const globalAppearance = res.settings.widgets && res.settings.widgets.appearance;
        state.widgetAppearance = applyWidgetAppearance(doc, root, item && item.appearance ? item.appearance : globalAppearance);
        state.pinned = !!(item && item.pinned);
        reflectPin(doc, state.pinned);
    }

    // Prevent external file drops outside the widget from navigating the WebView.
    doc.addEventListener('dragover', (e) => e.preventDefault());
    doc.addEventListener('drop', (e) => e.preventDefault());

    Host.on('themeChanged', (data) => {
        if (!data || !data.themeColor || !data.palette || !win.VoltTheme) return;
        const catalog = win.__voltThemeCatalog || {};
        catalog[data.themeColor] = data.palette;
        publishThemeCatalog(catalog);
        win.VoltTheme.apply(data.themeColor, data.palette);
    });
    Host.on('fontChanged', (data) => {
        if (data && data.font) applyFont(data.font);
    });
    Host.on('animationLevelChanged', (data) => applyAnimationLevel(data && data.level));
    Host.on('widgetAppearanceChanged', (value) => {
        state.widgetAppearance = applyWidgetAppearance(doc, root, value);
    });
    Host.on('widgetTopmostChanged', (data) => {
        state.pinned = !!(data && data.topmost);
        reflectPin(doc, state.pinned);
    });
    Host.on('keepAwakeChanged', (next) => {
        state.keepAwake = !!(next && next.enabled);
        reflectKeepAwake(doc, state.keepAwake);
    });
    doc.addEventListener('langchanged', () => {
        state.locale = i18n?.getLocale ? i18n.getLocale() : state.locale;
        renderer?.onLocaleChange?.();
    });
    Host.on('resourceProfileChanged', (next) => {
        const profile = next && next.profile;
        if (!['full', 'balanced', 'gaming', 'workload', 'critical'].includes(profile)) return;
        const reducedEffects = !!(next && next.reducedEffects);
        if (profile === state.resourceProfile && reducedEffects === state.resourceReducedEffects) return;
        state.resourceProfile = profile;
        state.resourceReducedEffects = reducedEffects;
        doc.documentElement.dataset.resourceProfile = profile;
        doc.documentElement.dataset.perf = reducedEffects ? 'lite' : 'full';
        polling.sync();
    });
    doc.addEventListener('visibilitychange', () => {
        renderer?.onVisibilityChange?.();
        polling.sync();
    });

    if (type === 'plans') {
        if (installPlanOverride) await installPlanOverride();
        else {
            const mod = await import('./plan-override.js');
            mod.install(win, Host, i18n);
        }
    }

    const factory = await (loadRenderer ? loadRenderer(type) : RENDERER_LOADERS[type]());
    renderer = factory({
        doc,
        win,
        Host,
        root,
        type,
        size,
        state,
        timers,
        polling,
        Date: DateCtor,
        Intl: IntlObj,
        mount(bodyHtml) {
            mountShell({
                doc,
                win,
                Host,
                root,
                type,
                size,
                bodyHtml,
                state,
            });
        },
    });
    renderer.start();

    if (Host.available) {
        Host.call('getSystemInfo').then(applyAnimationHardware).catch(() => {});
        Host.call('getSettings').then(applySettings).catch(() => {});
    }

    return {
        type,
        state,
        renderer,
        polling,
        dispose() {
            if (pollTimer != null) timers.clearInterval(pollTimer);
            pollTimer = null;
            renderer?.dispose?.();
        },
    };
}

if (typeof window !== 'undefined' && typeof document !== 'undefined' && document.getElementById('widget-root')) {
    installBridge();
    const i18n = createI18n({ surface: 'widget' });
    publish('I18n', i18n);
    await i18n.ready;
    await startWidgetRuntime({
        publishThemeCatalog: (catalog) => publish('__voltThemeCatalog', catalog),
    });
}

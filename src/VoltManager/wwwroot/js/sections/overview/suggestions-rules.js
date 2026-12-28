/**
 * Pure energy suggestion rules and priority evaluation engine.
 * Safe to run standalone in VM/CJS contexts without DOM access.
 */
(function () {
    'use strict';

    const CATALOG = 'energySuggestions';
    const MAX_VISIBLE = 2;

    function translate(key, params) {
        const root = typeof window !== 'undefined' ? window : globalThis;
        const i18n = root.I18n;
        const lang = i18n && i18n.getLang ? i18n.getLang() : 'it';
        let value = i18n && i18n.feature ? i18n.feature(CATALOG, key, lang) : key;
        Object.keys(params || {}).forEach(name => {
            value = value.split('{' + name + '}').join(String(params[name]));
        });
        return value;
    }

    function percentValue(value) {
        const match = String(value == null ? '' : value).replace(',', '.').match(/-?\d+(?:\.\d+)?/);
        const number = match ? Number(match[0]) : NaN;
        return Number.isFinite(number) ? Math.max(0, Math.min(100, Math.round(number))) : null;
    }

    const RULES = [
        {
            id: 'low-battery',
            priority: 100,
            tone: 'critical',
            icon: 'battery_alert',
            tipId: 'tip1',
            titleKey: 'lowBattery_title',
            bodyKey: 'lowBattery_body',
            ctaKey: 'lowBattery_cta',
            action: { kind: 'switch-plan', plan: 'powerSaver' },
            match: s => s.hasBattery && s.onAc === false && s.batteryPercent != null &&
                s.batteryPercent <= 20 && s.plan !== 'powerSaver',
        },
        {
            id: 'performance-on-battery',
            priority: 90,
            tone: 'recommended',
            icon: 'speed',
            tipId: 'tip1',
            titleKey: 'performance_title',
            bodyKey: 'performance_body',
            ctaKey: 'performance_cta',
            action: { kind: 'switch-plan', plan: 'balanced' },
            match: s => s.hasBattery && s.onAc === false && s.plan === 'performance' && !s.override,
        },
        {
            id: 'keep-awake-on-battery',
            priority: 80,
            tone: 'recommended',
            icon: 'bedtime_off',
            titleKey: 'keepAwake_title',
            bodyKey: 'keepAwake_body',
            ctaKey: 'keepAwake_cta',
            action: { kind: 'disable-keep-awake' },
            match: s => s.hasBattery && s.onAc === false && s.keepAwake,
        },
        {
            id: 'gaming-on-battery',
            priority: 75,
            tone: 'recommended',
            icon: 'sports_esports',
            titleKey: 'gaming_title',
            bodyKey: 'gaming_body',
            ctaKey: 'gaming_cta',
            action: { kind: 'disable-gaming' },
            match: s => s.hasBattery && s.onAc === false && s.gaming,
        },
        {
            id: 'override-on-battery',
            priority: 70,
            tone: 'recommended',
            icon: 'lock',
            tipId: 'tip8',
            titleKey: 'override_title',
            bodyKey: 'override_body',
            ctaKey: 'override_cta',
            action: { kind: 'clear-override' },
            match: s => s.hasBattery && s.onAc === false && s.override &&
                (s.overridePlan === 'performance' || s.plan === 'performance'),
        },
        {
            id: 'brightness-high',
            priority: 60,
            tone: 'tip',
            icon: 'brightness_6',
            tipId: 'tip3',
            titleKey: 'brightness_title',
            bodyKey: 'brightness_body',
            ctaKey: 'brightness_cta',
            action: { kind: 'dim-brightness' },
            match: s => s.hasBattery && s.onAc === false && s.brightness != null &&
                s.brightness >= 70 && (s.batteryPercent == null || s.batteryPercent < 60),
        },
        {
            id: 'auto-boost-off',
            priority: 50,
            tone: 'recommended',
            icon: 'power',
            tipId: 'tip2',
            titleKey: 'autoBoost_title',
            bodyKey: 'autoBoost_body',
            ctaKey: 'autoBoost_cta',
            action: { kind: 'enable-auto-boost' },
            match: s => s.hasBattery && s.automation && !s.powerSourcePlan && !s.override,
        },
        {
            id: 'automation-off',
            priority: 40,
            tone: 'recommended',
            icon: 'automation',
            tipId: 'tip8',
            titleKey: 'automation_title',
            bodyKey: 'automation_body',
            ctaKey: 'automation_cta',
            action: { kind: 'open-automations' },
            match: s => !s.automation,
        },
    ];

    function suggestionFor(rule, state, tFn) {
        const values = { percent: state.batteryPercent == null ? '--' : state.batteryPercent };
        return {
            id: rule.id,
            priority: rule.priority,
            tone: rule.tone,
            icon: rule.icon,
            context: true,
            tipId: rule.tipId || null,
            title: tFn(rule.titleKey, values),
            body: tFn(rule.bodyKey, values),
            cta: tFn(rule.ctaKey, values),
            action: rule.action,
        };
    }

    function generalSuggestion(tFn) {
        return {
            id: 'general-tip',
            priority: 10,
            tone: 'general',
            icon: 'tips_and_updates',
            context: false,
            tipId: null,
            title: tFn('general_title'),
            body: tFn('general_body'),
            cta: tFn('general_cta'),
            action: { kind: 'open-tips' },
        };
    }

    function evaluate(state, tFn) {
        const t = typeof tFn === 'function' ? tFn : translate;
        const current = state || {};
        const matched = [];
        RULES.forEach(rule => {
            try {
                if (rule.match(current)) matched.push(suggestionFor(rule, current, t));
            } catch (_) {
                // A malformed snapshot must never break the Home card.
            }
        });
        matched.sort((a, b) => b.priority - a.priority);
        return matched.length ? matched : [generalSuggestion(t)];
    }

    function getPreferredTipIds(state, tFn) {
        const ids = evaluate(state, tFn).map(item => item.tipId).filter(Boolean);
        return Array.from(new Set(ids));
    }

    const root = typeof window !== 'undefined' ? window : globalThis;
    root.VoltSuggestionsRules = {
        CATALOG,
        MAX_VISIBLE,
        RULES,
        translate,
        percentValue,
        evaluate,
        generalSuggestion,
        getPreferredTipIds,
    };
})();

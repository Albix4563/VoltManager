import metadata from './metadata.js';

export let I18n = null;

const storageKey = 'volt_lang';
const sections = ['overview', 'monitoring', 'power-plans', 'automations', 'system-tools', 'settings'];

export function normalizeLang(code) {
    if (typeof code !== 'string') return '';
    const normalized = code.trim().toLowerCase().replace(/_/g, '-');
    const language = normalized.split('-')[0];
    return Object.hasOwn(metadata, language) ? language : '';
}

export async function loadSurfaceCatalogs(language, surface) {
    if (!Object.hasOwn(metadata, language)) throw new RangeError('Unsupported language: ' + language);
    const core = import(`./core/${language}.js`).then(module => module.default);

    const [shared, ...pages] = await Promise.all([
        core,
        ...sections.map(section => import(`./sections/${section}/${language}.js`).then(module => module.default)),
    ]);
    const current = { core: { ...shared } };
    for (const page of pages) {
        Object.assign(current.core, page.core);
        for (const [name, strings] of Object.entries(page)) {
            if (name !== 'core') current[name] = strings;
        }
    }
    return current;
}

export function createI18n({
    surface,
    load = loadSurfaceCatalogs,
    view = window,
    doc = document,
    storage = localStorage,
    Event = CustomEvent,
    warn = console.warn,
} = {}) {
    const catalogs = new Map();
    const pending = new Map();
    // A native language event can update localStorage before the first settings
    // read succeeds. Only the value already present at boot is a legacy preference.
    const legacyAtBoot = normalizeLang(storage.getItem(storageKey));
    let lang = legacyAtBoot || 'it';
    let generation = 0;
    let remoteWrite = Promise.resolve();
    let pendingBackendLanguage = '';

    function ensureLoaded(code) {
        if (catalogs.has(code)) return Promise.resolve();
        if (!pending.has(code)) {
            const request = load(code, surface)
                .then(strings => catalogs.set(code, strings))
                .finally(() => pending.delete(code));
            pending.set(code, request);
        }
        return pending.get(code);
    }

    function catalog(namespace) {
        const all = {};
        for (const [code, strings] of catalogs) {
            if (strings[namespace]) all[code] = strings[namespace];
        }
        return all;
    }

    function feature(namespace, key, language, fallback) {
        const requested = normalizeLang(language || lang) || 'en';
        const value = catalogs.get(requested)?.[namespace]?.[key];
        if (typeof value === 'string' && value.length) return value;
        return catalogs.get('en')?.[namespace]?.[key] || fallback || key;
    }

    const t = key => feature('core', key, lang, key);

    function format(template, values = {}) {
        return String(template ?? '').replace(/\{(\d+|[A-Za-z_][A-Za-z0-9_]*)\}/g, (match, name) =>
            values[name] == null ? match : String(values[name]));
    }

    const localeFor = language => metadata[normalizeLang(language || lang) || 'en'].locale;

    function apply() {
        doc.documentElement.lang = lang;
        for (const el of doc.querySelectorAll('[data-i18n]')) {
            const key = el.getAttribute('data-i18n');
            if (!key) continue;
            const value = t(key);
            if (value === key) continue;
            if (el.tagName === 'INPUT' && (el.type === 'button' || el.type === 'submit')) el.value = value;
            else el.innerHTML = value;
        }
        for (const el of doc.querySelectorAll('[data-i18n-aria-label]')) {
            const key = el.getAttribute('data-i18n-aria-label');
            if (key && t(key) !== key) el.setAttribute('aria-label', t(key));
        }
    }

    function persistToBackend(language) {
        if (!view.Host?.available) return;
        pendingBackendLanguage = language;
        remoteWrite = remoteWrite.then(async () => {
            if (pendingBackendLanguage !== language) return;
            try { await view.Host.call('setLanguage', { language }); }
            catch (error) { warn('[i18n] setLanguage bridge error:', error); }
            finally {
                if (pendingBackendLanguage === language) pendingBackendLanguage = '';
            }
        });
    }

    async function select(code, { fromUser = false, migrate = false } = {}) {
        const version = ++generation;
        try { await ensureLoaded(code); }
        catch (error) {
            warn('[i18n] Could not load language:', code, error);
            return false;
        }
        if (version !== generation) return false;
        const changed = code !== lang;
        lang = code;
        storage.setItem(storageKey, code);
        if (fromUser) {
            const settings = view.__voltSettings?.get?.() ?? view.__voltSettings;
            if (settings) settings.language = code;
        }
        if (changed) {
            apply();
            doc.dispatchEvent(new Event('langchanged', { detail: code }));
        }
        if (migrate || fromUser && changed) persistToBackend(code);
        return changed;
    }

    const ready = ensureLoaded(lang).catch(async error => {
        warn('[i18n] Could not load language:', lang, error);
        if (lang !== 'en') {
            lang = 'en';
            await ensureLoaded(lang);
        } else throw error;
    }).then(apply);

    function onHostLanguageChanged(data) {
        const code = normalizeLang(data?.language);
        if (!code || pendingBackendLanguage && code !== pendingBackendLanguage) return Promise.resolve(false);
        return select(code);
    }

    function initFromSettings(result, { migrateLegacy = true } = {}) {
        if (!result) return Promise.resolve(false);
        const explicit = normalizeLang(result.settings?.language);
        const stored = normalizeLang(storage.getItem(storageKey));
        const hostResolved = normalizeLang(result.resolvedLanguage);
        const legacy = migrateLegacy ? legacyAtBoot : null;
        const resolved = explicit || legacy || hostResolved || stored;
        if (!resolved) return Promise.resolve(false);
        return select(resolved, { migrate: !explicit && Boolean(legacy) });
    }

    if (typeof view.Host?.on === 'function') {
        view.Host.on('languageChanged', data => { void onHostLanguageChanged(data); });
    } else {
        doc.addEventListener('languageChanged', event => { void onHostLanguageChanged(event.detail); });
    }
    view.addEventListener('storage', event => {
        const code = event.key === storageKey && normalizeLang(event.newValue);
        if (code) void select(code);
    });

    const instance = {
        ready,
        isSupported: code => Boolean(normalizeLang(code)),
        setLang(code) {
            const normalized = normalizeLang(code);
            if (normalized) return select(normalized, { fromUser: true });
            warn('[i18n] Unsupported language: ' + code);
            return Promise.resolve(false);
        },
        getLang: () => lang,
        getLocale: () => localeFor(lang),
        catalog,
        feature,
        t,
        format,
        number: (value, language, options) => new Intl.NumberFormat(localeFor(language), options).format(value),
        date: (value, language, options) => new Intl.DateTimeFormat(localeFor(language), options).format(new Date(value)),
        plural(count, forms, language) {
            const rule = new Intl.PluralRules(localeFor(language)).select(count);
            return format(forms?.[rule] ?? forms?.other, { count });
        },
        apply,
        onHostLanguageChanged,
        initFromSettings,
    };
    I18n = instance;
    return instance;
}

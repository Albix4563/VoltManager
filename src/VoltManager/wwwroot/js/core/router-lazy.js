/**
 * Lazy ESM loader for route sections and deferred features with concurrency deduplication.
 */
const sectionLoaders = new Map();

function resolveAssetHref(win, doc, relativePath) {
    const versioned = win.VM_ASSET_URL ? win.VM_ASSET_URL(relativePath) : relativePath;
    if (doc?.baseURI) return new URL(versioned, doc.baseURI).href;
    return '../' + relativePath.replace(/^js\//, '');
}

export function createSectionLoader({
    win = typeof window !== 'undefined' ? window : globalThis,
    doc = typeof document !== 'undefined' ? document : null,
    importer = (href) => import(href),
} = {}) {
    const loadedModules = new Map();
    const loadedSections = new Set();
    const pendingModules = new Map();
    const pendingSections = new Map();
    const localLoaders = new Map();

    function loadModuleOnce(relativePath) {
        if (loadedModules.has(relativePath)) return Promise.resolve(loadedModules.get(relativePath));
        if (pendingModules.has(relativePath)) return pendingModules.get(relativePath);

        const promise = Promise.resolve()
            .then(() => importer(resolveAssetHref(win, doc, relativePath)))
            .then((mod) => {
                loadedModules.set(relativePath, mod || true);
                pendingModules.delete(relativePath);
                return mod;
            })
            .catch((err) => {
                pendingModules.delete(relativePath);
                throw err;
            });

        pendingModules.set(relativePath, promise);
        return promise;
    }

    function registerSection(view, paths) {
        localLoaders.set(view, Array.isArray(paths) ? paths : [paths]);
    }

    function ensureSection(view) {
        if (loadedSections.has(view)) return Promise.resolve(false);
        if (pendingSections.has(view)) return pendingSections.get(view);
        const paths = localLoaders.get(view) ?? sectionLoaders.get(view);
        if (!paths || !paths.length) return Promise.resolve(false);

        const promise = Promise.resolve()
            .then(async () => {
                for (const path of paths) await loadModuleOnce(path);
                loadedSections.add(view);
                pendingSections.delete(view);
                return true;
            })
            .catch((err) => {
                pendingSections.delete(view);
                throw err;
            });

        pendingSections.set(view, promise);
        return promise;
    }

    return { loadModuleOnce, registerSection, ensureSection };
}

export function registerSectionModules(view, paths) {
    sectionLoaders.set(view, Array.isArray(paths) ? paths : [paths]);
}

const defaultLoader = createSectionLoader();
export const loadModuleOnce = (path) => defaultLoader.loadModuleOnce(path);
export const ensureSection = (view) => defaultLoader.ensureSection(view);

if (typeof globalThis !== 'undefined') {
    globalThis.VoltSectionLoader = { createSectionLoader, registerSectionModules, loadModuleOnce, ensureSection };
}

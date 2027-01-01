/** Dynamic imports keep the three power editors out of the initial dashboard load. */
const deferredPowerModules = [
    ['plan-catalog', () => import('../sections/power-plans/plan-catalog.js')],
    ['timeouts', () => import('../sections/power-plans/timeouts.js'), 'initTimeouts'],
    ['advanced-params', () => import('../sections/power-plans/advanced-params.js'), 'initAdvancedParams'],
];

let powerScriptsLoaded = false;
let planCatalogModule = null;

export function isPowerScriptsLoaded() {
    return powerScriptsLoaded;
}

export function reloadPowerPlans() {
    return planCatalogModule?.refresh?.();
}

export function createPowerScriptLoader(steps = deferredPowerModules) {
    let pending = null;
    const done = new Set();

    return function ensure() {
        const isDefault = steps === deferredPowerModules;
        if (isDefault && powerScriptsLoaded) return Promise.resolve();
        if (pending) return pending;

        pending = steps.reduce((chain, [key, load, initName]) => chain.then(async () => {
            if (done.has(key)) return;
            const mod = await load();
            if (isDefault && key === 'plan-catalog') planCatalogModule = mod;
            done.add(key); // init runs once even if it throws: a retry must not wire listeners twice
            if (typeof mod?.[initName] === 'function') mod[initName]();
        }), Promise.resolve()).then(() => {
            if (isDefault) powerScriptsLoaded = true;
        }).finally(() => {
            pending = null;
        });
        return pending;
    };
}

let defaultPowerScriptLoader = createPowerScriptLoader();

export function ensurePowerScripts() {
    return defaultPowerScriptLoader();
}

export function needsPowerScripts(name) {
    return name === 'power' || name === 'power-plans';
}

export function resetPowerScriptLoader() {
    powerScriptsLoaded = false;
    planCatalogModule = null;
    defaultPowerScriptLoader = createPowerScriptLoader();
}

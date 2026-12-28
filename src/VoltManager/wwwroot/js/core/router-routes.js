/**
 * Route inventory and legacy alias resolution for the 7-section VoltManager shell.
 */
export const DETAIL_ROUTES = {
    advanced: ['power-plans', 'cpu', 'devices', 'cleanup'],
    source: ['power-plans', 'screen', 'battery'],
    gaming: ['automations', 'detection', 'rules', 'idle'],
    general: ['settings', 'window', 'interface', 'shortcuts'],
    maintenance: ['settings', 'backup', 'auto', 'diagnostics'],
    updates: ['settings', 'current', 'history', 'info'],
};

export const ROUTES = {
    overview: [],
    monitoring: ['hardware', 'processes', 'battery'],
    'power-plans': ['active', 'source', 'keep-awake', 'advanced'],
    automations: ['rules', 'profiles', 'gaming', 'scheduled'],
    'system-tools': ['storage', 'startup', 'memory'],
    widgets: ['widget', 'appearance', 'launcher'],
    settings: ['general', 'appearance', 'maintenance', 'updates'],
};

export const ALIASES = {
    home: ['power-plans', 'active'],
    power: ['automations', 'rules'],
    system: ['automations', 'scheduled'],
    changelog: ['settings', 'updates', 'vm-changelog-disclosure', 'history'],
    'monitoring/storage': ['system-tools', 'storage'],
    'power-plans/history': ['power-plans', 'active', 'vm-power-history-disclosure'],
    'power/history': ['power-plans', 'active', 'vm-power-history-disclosure'],
    'power/idle': ['automations', 'gaming', null, 'idle'],
    'automations/protections': ['automations', 'gaming', null, 'idle'],
    'system-tools/scheduled': ['automations', 'scheduled'],
    'settings/info': ['settings', 'updates', null, 'info'],
    'settings/changelog': ['settings', 'updates', 'vm-changelog-disclosure', 'history'],
};

export const LEGACY_VIEWS = {
    overview: 'home',
    monitoring: 'home',
    'power-plans': 'power',
    automations: 'power',
    'system-tools': 'system',
    widgets: 'widgets',
    settings: 'settings',
};

export const SCROLLABLE_TAB_GROUPS = ['automations', 'power-plans', 'settings'];

export function resolveRoute(view, subview) {
    const key = subview ? view + '/' + subview : view;
    const alias = Object.prototype.hasOwnProperty.call(ALIASES, key) ? ALIASES[key] : null;
    const result = alias || [view, subview];
    if (!Object.prototype.hasOwnProperty.call(ROUTES, result[0]) ||
        (result[1] && !ROUTES[result[0]].includes(result[1]))) {
        return null;
    }
    return result;
}

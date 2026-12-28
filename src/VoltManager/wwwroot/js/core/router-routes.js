/**
 * Route inventory and legacy alias resolution for the 6-section VoltManager shell.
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
    widgets: ['widget', 'appearance'],
    settings: ['general', 'appearance', 'maintenance', 'updates'],
};

export const ALIASES = {
    home: ['power-plans', 'active'],
    power: ['automations', 'rules'],
    system: ['automations', 'scheduled'],
    changelog: ['settings', 'updates', 'vm-changelog-disclosure', 'history'],
    'monitoring/storage': ['monitoring', 'hardware'],
    'power-plans/history': ['power-plans', 'active', 'vm-power-history-disclosure'],
    'power/history': ['power-plans', 'active', 'vm-power-history-disclosure'],
    'power/idle': ['automations', 'gaming', null, 'idle'],
    'automations/protections': ['automations', 'gaming', null, 'idle'],
    'system-tools': ['monitoring', 'hardware'],
    'system-tools/storage': ['monitoring', 'hardware'],
    'system-tools/startup': ['monitoring', 'hardware'],
    'system-tools/memory': ['monitoring', 'hardware'],
    'system-tools/scheduled': ['automations', 'scheduled'],
    'widgets/launcher': ['widgets', 'widget'],
    'settings/info': ['settings', 'updates', null, 'info'],
    'settings/changelog': ['settings', 'updates', 'vm-changelog-disclosure', 'history'],
};

export const LEGACY_VIEWS = {
    overview: 'home',
    monitoring: 'home',
    'power-plans': 'power',
    automations: 'power',
    widgets: 'widgets',
    settings: 'settings',
};

export const SCROLLABLE_TAB_GROUPS = ['automations', 'power-plans', 'settings'];

export function resolveRoute(view, subview) {
    const key = subview ? view + '/' + subview : view;
    const alias = Object.prototype.hasOwnProperty.call(ALIASES, key) ? ALIASES[key] : null;
    const result = alias || (view === 'system-tools' ? ['monitoring', 'hardware'] : [view, subview]);
    if (!Object.prototype.hasOwnProperty.call(ROUTES, result[0]) ||
        (result[1] && !ROUTES[result[0]].includes(result[1]))) {
        return null;
    }
    return result;
}

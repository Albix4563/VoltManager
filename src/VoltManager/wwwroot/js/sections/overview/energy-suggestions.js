/**
 * Context-aware energy suggestions presenter and DOM controller.
 * Delegates pure rule evaluation to suggestions-rules.js.
 * Optimization: gates #vm-energy-suggestions DOM rebuilds on active Overview visibility.
 */
import { Host } from '../../core/bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId } from '../../core/dom.js';
import { ui } from '../../core/ui.js';
import { currentSettings } from '../../core/state.js';
import { reportActionFailure } from '../../core/action-feedback.js';
import { isSettingsLoaded } from '../../shared/settings-store.js';
import { isGamingModeActive, setGamingMode } from '../../shared/monitoring-actions.js';
import { MAX_VISIBLE, translate, percentValue, evaluate as evaluateRules } from './suggestions-rules.js';

let powerState = null;
let keepAwake = null;
let lastPowerRefresh = 0;
let mounted = false;
let wired = false;
let card = null;
let listEl = null;
let headingEl = null;
let footEl = null;
let rendered = [];
let renderedSignature = '';
let domSignature = '';
let domDirty = false;

function readPlan() {
    const buttons = document.querySelectorAll('#plan-control [data-plan]');
    for (let i = 0; i < buttons.length; i += 1) {
        const btn = buttons[i];
        if (btn.classList.contains('text-secondary-container') ||
            btn.getAttribute('aria-pressed') === 'true' || btn.dataset.active === 'true') {
            return btn.dataset.plan || null;
        }
    }
    return null;
}

function readBrightness() {
    const out = percentValue(byId('vm-brightness-value')?.textContent);
    if (out != null) return out;
    const range = byId('vm-brightness-range');
    return range && String(range.value || '') !== '' ? percentValue(range.value) : null;
}

function readOverride(settings) {
    let active = false, plan = null;
    const ov = settings && settings.override;
    if (ov && typeof ov === 'object') {
        plan = typeof ov.plan === 'string' ? ov.plan : null;
        const expires = ov.expiresAtUtc ? Date.parse(ov.expiresAtUtc) : NaN;
        active = !ov.expiresAtUtc || Number.isNaN(expires) || expires > Date.now();
    }
    const chip = byId('manual-override-chip');
    if (chip && !chip.classList.contains('hidden')) active = true;
    return { active, plan: plan || readPlan() };
}

export function snapshot() {
    const settings = currentSettings();
    const ov = readOverride(settings);
    const hostPct = powerState && Number.isFinite(Number(powerState.batteryPercent))
        ? percentValue(powerState.batteryPercent) : null;
    const master = byId('master-toggle');
    return {
        hasBattery: document.documentElement.dataset.vmHasBattery === 'true',
        onAc: powerState && powerState.powerSourceKnown ? !!powerState.pluggedIn : null,
        batteryPercent: hostPct != null ? hostPct : percentValue(byId('power-flow-percent')?.textContent),
        plan: readPlan(),
        automation: settings && typeof settings.masterAutomationEnabled === 'boolean'
            ? settings.masterAutomationEnabled : (master ? master.checked !== false : true),
        powerSourcePlan: powerState ? !!powerState.enabled
            : !(settings && settings.powerSourcePlan && settings.powerSourcePlan.enabled === false),
        override: ov.active,
        overridePlan: ov.plan,
        keepAwake: keepAwake != null ? !!keepAwake : !!(settings && settings.keepAwake && settings.keepAwake.enabled),
        gaming: isGamingModeActive(),
        brightness: readBrightness(),
    };
}

export function evaluate(state) {
    return evaluateRules(state, translate);
}

const isOverviewVisible = () => !ui.state?.view || ui.state.view === 'overview';

function clickNode(node) {
    if (!node) return false;
    if (typeof node.click === 'function') { node.click(); return true; }
    const evt = typeof MouseEvent === 'function'
        ? new MouseEvent('click', { bubbles: true, cancelable: true, view: window })
        : { type: 'click', bubbles: true, cancelable: true };
    node.dispatchEvent(evt);
    return true;
}

function navigate(view, subview) {
    if (ui.activateView) {
        ui.activateView(view, true);
        if (subview && ui.activateSubview) ui.activateSubview(view, subview);
        return true;
    }
    return clickNode(document.querySelector('#nav-list a[data-view="power"]'));
}

function actionBlocked(action) {
    return Host.available && !isSettingsLoaded() &&
        !['open-automations', 'dim-brightness'].includes(action.kind);
}

async function runAction(action, trigger) {
    if (!action || actionBlocked(action)) return;
    if (trigger) trigger.disabled = true;
    try {
        if (action.kind === 'switch-plan') {
            if (!clickNode(document.querySelector('#plan-control [data-plan="' + action.plan + '"]'))) navigate('power-plans', 'active');
        } else if (action.kind === 'enable-auto-boost' && Host.available) {
            const result = await Host.call('setPowerSourcePlanSwitch', { enabled: true });
            if (result?.enabled !== true) throw new Error('setPowerSourcePlanSwitch was not acknowledged.');
        } else if (action.kind === 'disable-keep-awake') {
            if (Host.available) {
                const result = await Host.call('setKeepAwake', { enabled: false });
                if (result?.enabled !== false) throw new Error('setKeepAwake was not acknowledged.');
            }
            keepAwake = false;
        } else if (action.kind === 'disable-gaming') {
            await setGamingMode(false);
        } else if (action.kind === 'dim-brightness') {
            clickNode(byId('vm-brightness-decrease'));
        } else if (action.kind === 'clear-override') {
            if (!clickNode(byId('btn-clear-manual-override')) && Host.available) {
                const result = await Host.call('clearManualOverride');
                if (result?.success !== true) throw new Error('clearManualOverride was not acknowledged.');
            }
        } else if (action.kind === 'open-automations') navigate('automations', 'rules');
    } catch (error) {
        reportActionFailure(error);
    } finally {
        if (trigger) trigger.disabled = actionBlocked(action);
        renderedSignature = '';
        render();
    }
}

function createEl(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined) node.textContent = text;
    return node;
}

function renderItem(item) {
    const article = createEl('article', 'vm-suggestion');
    article.setAttribute('data-suggestion-id', item.id);
    article.setAttribute('data-tone', item.tone);
    const icon = createEl('div', 'vm-suggestion__icon');
    const glyph = createEl('span', 'material-symbols-outlined', item.icon);
    glyph.setAttribute('aria-hidden', 'true');
    icon.appendChild(glyph);
    const copy = createEl('div', 'vm-suggestion__copy');
    copy.appendChild(createEl('span', 'vm-suggestion__meta', translate(item.tone === 'critical' ? 'priority_now' : 'priority_recommended')));
    copy.appendChild(createEl('h4', 'vm-suggestion__title', item.title));
    copy.appendChild(createEl('p', 'vm-suggestion__body', item.body));
    article.appendChild(icon);
    article.appendChild(copy);
    const action = createEl('button', 'vm-suggestion__action', item.cta);
    action.type = 'button';
    action.disabled = actionBlocked(item.action);
    action.setAttribute('data-suggestion-action', item.id);
    article.appendChild(action);
    return article;
}

function mount() {
    if (mounted && card) return true;
    const grid = document.querySelector('#view-overview .vm-overview-grid');
    if (!byId('view-overview') || !grid) return false;
    card = createEl('section', 'vm-ui-panel vm-section-card vm-row-panel vm-suggestions-card');
    card.id = 'vm-energy-suggestions';
    card.setAttribute('aria-labelledby', 'vm-suggestions-title');
    const header = createEl('div', 'vm-section-title-row');
    const title = createEl('h3', 'vm-section-title');
    title.id = 'vm-suggestions-title';
    const icon = createEl('span', 'material-symbols-outlined', 'tips_and_updates');
    icon.setAttribute('aria-hidden', 'true');
    headingEl = createEl('span', '', translate('card_title'));
    title.appendChild(icon);
    title.appendChild(headingEl);
    header.appendChild(title);
    listEl = createEl('div', 'vm-suggestions-list');
    listEl.id = 'vm-suggestions-list';
    footEl = createEl('p', 'vm-suggestions-foot', translate('card_subtitle'));
    card.appendChild(header);
    card.appendChild(listEl);
    card.appendChild(footEl);
    card.addEventListener('click', onCardClick);
    grid.appendChild(card);
    mounted = true;
    return true;
}

function flushCardDom() {
    if (!domDirty || !isOverviewVisible() || !mount()) return;
    headingEl.textContent = translate('card_title');
    footEl.textContent = translate('card_subtitle');
    const nodes = rendered.map(renderItem);
    if (typeof listEl.replaceChildren === 'function') listEl.replaceChildren(...nodes);
    else { listEl.textContent = ''; nodes.forEach(n => listEl.appendChild(n)); }
    card.setAttribute('data-count', String(rendered.length));
    card.hidden = rendered.length === 0;
    if (card.hidden) card.setAttribute('hidden', '');
    else card.removeAttribute('hidden');
    domSignature = renderedSignature;
    domDirty = false;
}

function render() {
    const suggestions = evaluate(snapshot());
    const visible = suggestions.slice(0, MAX_VISIBLE);
    const signature = JSON.stringify({
        lang: I18n.getLang(),
        ready: isSettingsLoaded(),
        entries: visible.map(item => [item.id, item.title, item.body, item.cta]),
    });
    if (signature === renderedSignature) {
        if (domDirty && isOverviewVisible()) flushCardDom();
        return;
    }
    renderedSignature = signature;
    rendered = visible;
    domDirty = signature !== domSignature;
    if (domDirty && isOverviewVisible()) flushCardDom();
}

function onCardClick(event) {
    const target = event?.target;
    if (!target || typeof target.closest !== 'function') return;
    const trigger = target.closest('[data-suggestion-action]');
    if (!trigger) return;
    event.preventDefault();
    const item = rendered.find(entry => entry.id === trigger.getAttribute('data-suggestion-action'));
    if (item) void runAction(item.action, trigger);
}

function refreshPowerState() {
    if (!Host.available) return;
    lastPowerRefresh = Date.now();
    Host.call('getPowerSourcePlanState').then(state => {
        if (!state) return;
        powerState = state;
        renderedSignature = '';
        render();
    }).catch(error => console.error('getPowerSourcePlanState failed for suggestions', error));
}

function refreshKeepAwake() {
    if (!Host.available) return;
    Host.call('getKeepAwakeState').then(state => {
        keepAwake = !!(state && state.enabled);
        renderedSignature = '';
        render();
    }).catch(error => console.error('getKeepAwakeState failed for suggestions', error));
}

function onViewActivated(e) {
    const view = e?.detail?.view;
    if (!view || view === 'overview') {
        if (!mounted && mount()) domDirty = true;
        flushCardDom();
    }
}

function wire() {
    if (wired) return;
    wired = true;
    const invalidate = () => { renderedSignature = ''; render(); };
    document.addEventListener('voltuiready', () => { if (!mounted && mount()) domDirty = true; flushCardDom(); });
    document.addEventListener('viewchange', onViewActivated);
    document.addEventListener('voltuiviewchanged', onViewActivated);
    document.addEventListener('settingsloaded', invalidate);
    document.addEventListener('voltsettingsaccesschanged', invalidate);
    document.addEventListener('voltbatteryavailabilitychanged', () => { refreshPowerState(); invalidate(); });
    document.addEventListener('gamingmodechanged', invalidate);
    document.addEventListener('langchanged', invalidate);
    document.addEventListener('visibilitychange', () => { if (!document.hidden) refreshPowerState(); });
    Host.on('powerSourcePlanChanged', state => { if (state) powerState = state; invalidate(); });
    Host.on('keepAwakeChanged', state => { keepAwake = !!(state && state.enabled); invalidate(); });
    Host.on('metrics', () => {
        if (Date.now() - lastPowerRefresh >= 60000) refreshPowerState();
        if (document.documentElement.dataset.vmHasBattery !== 'false') render();
    });
}

export function refreshSuggestions() {
    renderedSignature = '';
    render();
}

export function isSuggestionsMounted() {
    return mounted;
}

export function getRenderedSuggestions() {
    return rendered.map(item => ({ ...item }));
}

export function initEnergySuggestions() {
    powerState = null;
    keepAwake = null;
    lastPowerRefresh = 0;
    mounted = false;
    wired = false;
    card = null;
    listEl = null;
    headingEl = null;
    footEl = null;
    rendered = [];
    renderedSignature = '';
    domSignature = '';
    domDirty = false;

    const boot = () => { wire(); refreshKeepAwake(); refreshPowerState(); render(); };
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
    else boot();
}

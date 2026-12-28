/**
 * Context-aware energy suggestions presenter and DOM controller.
 * Delegates pure rule evaluation to window.VoltSuggestionsRules.
 * Optimization: gates #vm-energy-suggestions DOM rebuilds on active Overview visibility
 * while keeping #vm-tips-badge and direct-DOM tests (no VoltUiReorg.state) up to date.
 */
(function () {
    'use strict';

    const DEFAULT_MAX_VISIBLE = 2;
    let powerState = null, keepAwake = null, lastPowerRefresh = 0;
    let mounted = false, wired = false;
    let card = null, listEl = null, headingEl = null, openBtn = null, footEl = null, badgeEl = null, buttonEl = null;
    let rendered = [], renderedSignature = '', domSignature = '', domDirty = false, contextCount = 0;

    const rules = () => window.VoltSuggestionsRules || null;
    const t = (key, params) => rules()?.translate ? rules().translate(key, params) : key;
    const toPercent = val => rules()?.percentValue ? rules().percentValue(val) : null;
    const el = id => document.getElementById(id);

    function readSettings() {
        const store = window.__voltSettings;
        if (!store) return null;
        try { return typeof store.get === 'function' ? store.get() : store; } catch (_) { return null; }
    }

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
        const out = toPercent(el('vm-brightness-value')?.textContent);
        if (out != null) return out;
        const range = el('vm-brightness-range');
        return range && String(range.value || '') !== '' ? toPercent(range.value) : null;
    }

    function readOverride(settings) {
        let active = false, plan = null;
        const ov = settings && settings.override;
        if (ov && typeof ov === 'object') {
            plan = typeof ov.plan === 'string' ? ov.plan : null;
            const expires = ov.expiresAtUtc ? Date.parse(ov.expiresAtUtc) : NaN;
            active = !ov.expiresAtUtc || Number.isNaN(expires) || expires > Date.now();
        }
        const chip = el('manual-override-chip');
        if (chip && !chip.classList.contains('hidden')) active = true;
        return { active, plan: plan || readPlan() };
    }

    function snapshot() {
        const settings = readSettings();
        const ov = readOverride(settings);
        const hostPct = powerState && Number.isFinite(Number(powerState.batteryPercent))
            ? toPercent(powerState.batteryPercent) : null;
        const master = el('master-toggle');
        return {
            hasBattery: document.documentElement.dataset.vmHasBattery === 'true',
            onAc: powerState && powerState.powerSourceKnown ? !!powerState.pluggedIn : null,
            batteryPercent: hostPct != null ? hostPct : toPercent(el('power-flow-percent')?.textContent),
            plan: readPlan(),
            automation: settings && typeof settings.masterAutomationEnabled === 'boolean'
                ? settings.masterAutomationEnabled : (master ? master.checked !== false : true),
            powerSourcePlan: powerState ? !!powerState.enabled
                : !(settings && settings.powerSourcePlan && settings.powerSourcePlan.enabled === false),
            override: ov.active,
            overridePlan: ov.plan,
            keepAwake: keepAwake != null ? !!keepAwake : !!(settings && settings.keepAwake && settings.keepAwake.enabled),
            gaming: !!(window.__voltGamingMode && window.__voltGamingMode.isActive?.()),
            brightness: readBrightness(),
        };
    }

    const evaluate = state => rules()?.evaluate ? rules().evaluate(state, t) : [];
    const getPreferredTipIds = state => rules()?.getPreferredTipIds
        ? rules().getPreferredTipIds(state || snapshot(), t) : [];
    const isOverviewVisible = () => !window.VoltUiReorg?.state?.view || window.VoltUiReorg.state.view === 'overview';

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
        const router = window.VoltUiReorg;
        if (router?.activateView) {
            router.activateView(view, true);
            if (subview && router.activateSubview) router.activateSubview(view, subview);
            return true;
        }
        return clickNode(document.querySelector('#nav-list a[data-view="power"]'));
    }

    function openTips() {
        if (window.__tips?.open) { window.__tips.open(); return; }
        clickNode(el('btn-energy-tips'));
    }

    async function runAction(action, trigger) {
        if (!action) return;
        if (trigger) trigger.disabled = true;
        try {
            if (action.kind === 'switch-plan') {
                if (!clickNode(document.querySelector('#plan-control [data-plan="' + action.plan + '"]'))) navigate('power-plans', 'active');
            } else if (action.kind === 'enable-auto-boost' && window.Host?.available) {
                await window.Host.call('setPowerSourcePlanSwitch', { enabled: true });
            } else if (action.kind === 'disable-keep-awake') {
                if (window.Host?.available) await window.Host.call('setKeepAwake', { enabled: false });
                keepAwake = false;
            } else if (action.kind === 'disable-gaming' && window.__voltGamingMode?.setEnabled) {
                await window.__voltGamingMode.setEnabled(false);
            } else if (action.kind === 'dim-brightness') {
                clickNode(el('vm-brightness-decrease'));
            } else if (action.kind === 'clear-override') {
                if (!clickNode(el('btn-clear-manual-override')) && window.Host?.available) await window.Host.call('clearManualOverride');
            } else if (action.kind === 'open-automations') navigate('automations', 'rules');
            else if (action.kind === 'open-tips') openTips();
        } catch (error) {
            console.error('energy suggestion action failed', error);
            if (window.Host?.fail) window.Host.fail(error);
        } finally {
            if (trigger) trigger.disabled = false;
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
        copy.appendChild(createEl('span', 'vm-suggestion__meta', t(item.tone === 'critical' ? 'priority_now'
            : item.context ? 'priority_recommended' : 'priority_general')));
        copy.appendChild(createEl('h4', 'vm-suggestion__title', item.title));
        copy.appendChild(createEl('p', 'vm-suggestion__body', item.body));
        const action = createEl('button', 'vm-suggestion__action', item.cta);
        action.type = 'button';
        action.setAttribute('data-suggestion-action', item.id);
        article.appendChild(icon);
        article.appendChild(copy);
        article.appendChild(action);
        return article;
    }

    function mount() {
        if (mounted && card) return true;
        const grid = document.querySelector('#view-overview .vm-overview-grid');
        if (!el('view-overview') || !grid) return false;
        card = createEl('section', 'vm-ui-panel vm-section-card vm-suggestions-card');
        card.id = 'vm-energy-suggestions';
        card.setAttribute('aria-labelledby', 'vm-suggestions-title');
        const header = createEl('div', 'vm-section-title-row');
        const title = createEl('h3', 'vm-section-title');
        title.id = 'vm-suggestions-title';
        const icon = createEl('span', 'material-symbols-outlined', 'tips_and_updates');
        icon.setAttribute('aria-hidden', 'true');
        headingEl = createEl('span', '', t('card_title'));
        title.appendChild(icon);
        title.appendChild(headingEl);
        openBtn = createEl('button', 'btn-ghost vm-ui-control vm-section-action', t('view_all'));
        openBtn.type = 'button';
        openBtn.id = 'vm-suggestions-open';
        openBtn.setAttribute('data-vm-suggestions-open', '');
        header.appendChild(title);
        header.appendChild(openBtn);
        listEl = createEl('div', 'vm-suggestions-list');
        listEl.id = 'vm-suggestions-list';
        footEl = createEl('p', 'vm-suggestions-foot', t('card_subtitle'));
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
        headingEl.textContent = t('card_title');
        openBtn.textContent = t('view_all');
        footEl.textContent = t('card_subtitle');
        const nodes = rendered.map(renderItem);
        if (typeof listEl.replaceChildren === 'function') listEl.replaceChildren(...nodes);
        else { listEl.textContent = ''; nodes.forEach(n => listEl.appendChild(n)); }
        card.setAttribute('data-count', String(rendered.length));
        domSignature = renderedSignature;
        domDirty = false;
    }

    function refreshLabel() {
        if (!buttonEl) return;
        const label = contextCount > 0 ? t('badge_title', { count: contextCount })
            : (window.I18n?.t ? window.I18n.t('tips_btn_title') : 'Energy tips');
        buttonEl.setAttribute('title', label);
        buttonEl.setAttribute('aria-label', label);
    }

    function updateBadge(count) {
        contextCount = count;
        if (badgeEl) {
            badgeEl.textContent = String(count);
            badgeEl.classList.toggle('hidden', count <= 0);
            badgeEl.setAttribute('aria-hidden', count > 0 ? 'false' : 'true');
        }
        refreshLabel();
    }

    function render() {
        const suggestions = evaluate(snapshot());
        const visible = suggestions.slice(0, rules()?.MAX_VISIBLE || DEFAULT_MAX_VISIBLE);
        const nextCount = suggestions.filter(item => item.context).length;
        const signature = JSON.stringify({
            lang: window.I18n?.getLang ? window.I18n.getLang() : '',
            entries: visible.map(item => [item.id, item.title, item.body, item.cta]),
            contextCount: nextCount,
        });
        if (signature === renderedSignature) {
            if (domDirty && isOverviewVisible()) flushCardDom();
            return;
        }
        renderedSignature = signature;
        rendered = visible;
        updateBadge(nextCount);
        domDirty = signature !== domSignature;
        if (domDirty && isOverviewVisible()) flushCardDom();
    }

    function onCardClick(event) {
        const target = event?.target;
        if (!target || typeof target.closest !== 'function') return;
        if (target.closest('[data-vm-suggestions-open]')) { event.preventDefault(); openTips(); return; }
        const trigger = target.closest('[data-suggestion-action]');
        if (!trigger) return;
        event.preventDefault();
        const item = rendered.find(entry => entry.id === trigger.getAttribute('data-suggestion-action'));
        if (item) void runAction(item.action, trigger);
    }

    function refreshPowerState() {
        if (!window.Host?.available) return;
        lastPowerRefresh = Date.now();
        window.Host.call('getPowerSourcePlanState').then(state => {
            if (!state) return;
            powerState = state;
            renderedSignature = '';
            render();
        }).catch(error => console.error('getPowerSourcePlanState failed for suggestions', error));
    }

    function refreshKeepAwake() {
        if (!window.Host?.available) return;
        window.Host.call('getKeepAwakeState').then(state => {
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
        buttonEl = el('btn-energy-tips');
        badgeEl = el('vm-tips-badge');
        refreshLabel();
        const invalidate = () => { renderedSignature = ''; render(); };
        document.addEventListener('voltuiready', () => { if (!mounted && mount()) domDirty = true; flushCardDom(); });
        document.addEventListener('viewchange', onViewActivated);
        document.addEventListener('voltuiviewchanged', onViewActivated);
        document.addEventListener('settingsloaded', invalidate);
        document.addEventListener('voltbatteryavailabilitychanged', () => { refreshPowerState(); invalidate(); });
        document.addEventListener('gamingmodechanged', invalidate);
        document.addEventListener('langchanged', invalidate);
        document.addEventListener('visibilitychange', () => { if (!document.hidden) refreshPowerState(); });
        if (window.Host?.on) {
            window.Host.on('powerSourcePlanChanged', state => { if (state) powerState = state; invalidate(); });
            window.Host.on('keepAwakeChanged', state => { keepAwake = !!(state && state.enabled); invalidate(); });
            window.Host.on('metrics', () => {
                if (Date.now() - lastPowerRefresh >= 60000) refreshPowerState();
                if (document.documentElement.dataset.vmHasBattery !== 'false') render();
            });
        }
    }

    function boot() { wire(); refreshKeepAwake(); refreshPowerState(); render(); }

    window.__energySuggestions = {
        evaluate, snapshot, refresh: () => { renderedSignature = ''; render(); },
        isMounted: () => mounted, getRenderedSuggestions: () => rendered.map(item => ({ ...item })),
        getPreferredTipIds, refreshLabel, openAll: openTips,
    };

    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
    else boot();
})();

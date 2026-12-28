import { translate } from '../chrome.js';

const PLAN_ORDER = ['powerSaver', 'balanced', 'performance'];

export function createPlansWidget(ctx) {
    const { doc, win, Host, mount } = ctx;
    let switchingPlan = false;
    let activePlan = null;

    function reflect(plan) {
        activePlan = plan;
        const index = PLAN_ORDER.indexOf(plan);
        const pill = doc.getElementById('plan-pill');
        const btns = doc.querySelectorAll('.plan-option');
        btns.forEach((btn, i) => {
            const on = i === index;
            btn.classList.toggle('is-active', on);
            btn.setAttribute('aria-checked', on ? 'true' : 'false');
            btn.setAttribute('tabindex', on ? '0' : '-1');
        });
        if (index < 0 && btns.length > 0) {
            btns[0].setAttribute('tabindex', '0');
        }
        if (!pill) return;
        if (index < 0) {
            pill.style.opacity = '0';
            return;
        }
        pill.style.opacity = '1';
        pill.style.transform = 'translateX(' + (index * 100) + '%)';
    }

    async function poll() {
        try {
            const plan = await Host.call('getActivePlan');
            reflect(plan && plan.planId);
        } catch { }
    }

    async function selectPlan(plan) {
        if (!plan || switchingPlan) return;
        switchingPlan = true;
        reflect(plan);
        try {
            const res = await Host.call('setManualOverride', { plan });
            if (!res || !res.success) await poll();
        } catch {
            await poll();
        } finally {
            switchingPlan = false;
        }
    }

    function renderMarkup() {
        const short = ctx.size === 'mini';
        const options = [
            { id: 'powerSaver', icon: 'eco', key: 'dash_plan_saver', short: 'Eco' },
            { id: 'balanced', icon: 'balance', key: 'dash_plan_balanced', short: 'Bal' },
            { id: 'performance', icon: 'speed', key: 'dash_plan_performance', short: 'Perf' },
        ];
        mount(
            '<div class="plan-selector" role="radiogroup" aria-label="' + translate(win, 'widget_plans', 'Power plans') + '">' +
            '<div class="plan-pill" id="plan-pill" aria-hidden="true"></div>' +
            options.map((opt) => {
                const label = short ? opt.short : translate(win, opt.key, opt.id);
                const i18nAttr = short ? '' : ' data-i18n="' + opt.key + '"';
                return '<button class="plan-option" type="button" role="radio" aria-checked="false" tabindex="-1" data-plan="' + opt.id + '">' +
                    '<span class="material-symbols-outlined">' + opt.icon + '</span>' +
                    '<span class="plan-option-label"' + i18nAttr + '>' + label + '</span>' +
                    '</button>';
            }).join('') +
            '</div>'
        );

        doc.querySelectorAll('.plan-option').forEach((btn) => {
            btn.addEventListener('click', () => {
                void selectPlan(btn.dataset.plan);
            });
        });

        const selector = doc.querySelector('.plan-selector');
        if (selector) {
            selector.addEventListener('keydown', (e) => {
                const btns = Array.from(doc.querySelectorAll('.plan-option'));
                const activeIndex = btns.findIndex((btn) => btn.getAttribute('aria-checked') === 'true');
                if (activeIndex < 0) return;

                let nextIndex = activeIndex;
                if (e.key === 'ArrowRight' || e.key === 'ArrowDown') {
                    nextIndex = (activeIndex + 1) % btns.length;
                    e.preventDefault();
                } else if (e.key === 'ArrowLeft' || e.key === 'ArrowUp') {
                    nextIndex = (activeIndex - 1 + btns.length) % btns.length;
                    e.preventDefault();
                }

                if (nextIndex !== activeIndex) {
                    const targetBtn = btns[nextIndex];
                    void selectPlan(targetBtn.dataset.plan);
                    targetBtn.focus();
                }
            });
        }
    }

    return {
        start() {
            renderMarkup();
            Host.on('activePlanChanged', (data) => reflect(data && data.plan));
            void poll();
        },
        onLocaleChange() {
            // Re-translate labels cleanly while preserving the single activePlanChanged listener.
            const group = doc.querySelector('.plan-selector');
            if (group) group.setAttribute('aria-label', translate(win, 'widget_plans', 'Power plans'));
            if (ctx.size !== 'mini' && win?.I18n?.apply) win.I18n.apply();
            if (activePlan) reflect(activePlan);
        },
    };
}

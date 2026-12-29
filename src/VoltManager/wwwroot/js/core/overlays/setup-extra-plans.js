/**
 * Detects and optionally removes power plans beyond VoltManager's three primary plans.
 * Deletion only happens after an explicit user click.
 */
import { Host } from '../bridge.js';
import { I18n } from '../../i18n/index.js';
import { byId } from '../dom.js';
import { ui } from '../ui.js';
import { getSetupReady } from './setup.js';
import { reloadPowerPlans } from '../../sections/overview/shell.js';

let extraPlansChecked = false;
let openManualFn = null;

export function isExtraPlansChecked() {
    return extraPlansChecked;
}

export function openExtraPlansCleanup() {
    return openManualFn?.();
}

export function initSetupExtraPlans() {
    extraPlansChecked = false;
    openManualFn = null;
    if (!Host.available) return;

    const overlay = byId('extra-plans-overlay');
    const modal = byId('extra-plans-modal');
    const list = byId('extra-plans-list');
    const description = byId('extra-plans-description');
    const count = byId('extra-plans-count');
    const retained = byId('extra-plans-retained');
    const selectedCount = byId('extra-plans-selected-count');
    const status = byId('extra-plans-status');
    const btnDelete = byId('btn-extra-plans-delete');
    const btnLater = byId('btn-extra-plans-later');
    const btnDismiss = byId('btn-extra-plans-dismiss');
    const welcomeOverlay = byId('welcome-overlay');
    if (!overlay || !modal || !list || !description || !count || !retained || !selectedCount ||
        !status || !btnDelete || !btnLater || !btnDismiss) return;

    let currentReport = null;
    let busy = false;
    let closing = false;
    let closeTimer = null;
    let previousFocus = null;

    const t = key => I18n.t(key);
    const format = (key, values) => I18n.format(t(key), values);

    function isHidden(element) {
        return !element || element.classList.contains('hidden');
    }

    function waitUntilHidden(element) {
        if (isHidden(element)) return Promise.resolve();
        return new Promise(resolve => {
            const observer = new MutationObserver(() => {
                if (!isHidden(element)) return;
                observer.disconnect();
                resolve();
            });
            observer.observe(element, { attributes: true, attributeFilter: ['class'] });
        });
    }

    function show() {
        clearTimeout(closeTimer);
        closing = false;
        previousFocus = document.activeElement;
        overlay.classList.remove('hidden');
        overlay.classList.add('flex');
        requestAnimationFrame(() => {
            const firstCheckbox = list.querySelector('input[type="checkbox"]');
            (firstCheckbox || btnDelete || btnLater).focus();
        });
    }

    function close() {
        clearTimeout(closeTimer);
        closing = false;
        overlay.classList.add('hidden');
        overlay.classList.remove('flex');
        busy = false;
        if (previousFocus && typeof previousFocus.focus === 'function') previousFocus.focus();
        previousFocus = null;
    }

    function setStatus(message, isError) {
        status.textContent = message || '';
        status.classList.toggle('hidden', !message);
        status.classList.toggle('is-error', !!isError);
    }

    function updateDeleteButton() {
        const selected = list.querySelectorAll('input[type="checkbox"]:checked').length;
        btnDelete.disabled = busy || closing || selected === 0;
        selectedCount.textContent = format('extra_plans_selected_count', { count: selected });
    }

    function badge(text, extraClass) {
        const el = document.createElement('span');
        el.className = 'text-label-sm rounded-full px-2 py-0.5 border ' + extraClass;
        el.textContent = text;
        return el;
    }

    function renderList(extras) {
        list.replaceChildren();
        for (const plan of extras) {
            const row = document.createElement('label');
            row.className = 'vm-extra-plan-row';

            const checkbox = document.createElement('input');
            checkbox.type = 'checkbox';
            checkbox.checked = true;
            checkbox.value = plan.guid;
            checkbox.className = 'vm-extra-plan-check';
            checkbox.addEventListener('change', updateDeleteButton);

            const body = document.createElement('span');
            body.className = 'min-w-0 flex-1';

            const heading = document.createElement('span');
            heading.className = 'flex items-center gap-xs flex-wrap';

            const name = document.createElement('span');
            name.className = 'vm-extra-plan-name';
            name.textContent = (plan.name || '').trim() || plan.guid;
            heading.appendChild(name);

            const original = (currentReport?.keep || []).find(kept => kept.planId === plan.duplicateOf);
            if (plan.isDuplicate)
                heading.appendChild(badge(format('extra_plans_duplicate', { plan: original?.name || plan.duplicateOf || '' }), 'border-secondary-container/25 text-secondary-container bg-secondary-container/10'));
            if (plan.isActive)
                heading.appendChild(badge(t('extra_plans_active'), 'border-white/15 text-on-surface-variant bg-white/5'));

            const guid = document.createElement('span');
            guid.className = 'vm-extra-plan-id';
            guid.textContent = plan.guid.length > 16
                ? plan.guid.slice(0, 8) + '…' + plan.guid.slice(-4)
                : plan.guid;
            guid.title = plan.guid;

            body.appendChild(heading);
            body.appendChild(guid);
            row.appendChild(checkbox);
            row.appendChild(body);
            list.appendChild(row);
        }
        updateDeleteButton();
    }

    function renderReport(report) {
        currentReport = report || { extras: [] };
        const extras = Array.isArray(currentReport.extras) ? currentReport.extras : [];
        count.textContent = String(extras.length);
        if (extras.length === 0) {
            description.textContent = t('extra_plans_none');
        } else {
            description.textContent = format('extra_plans_description', { count: extras.length });
        }
        const keepNames = (currentReport.keep || [])
            .map(plan => (plan.name || '').trim())
            .filter(Boolean);
        retained.textContent = keepNames.length
            ? format('extra_plans_retained', { plans: keepNames.join(', ') })
            : '';
        renderList(extras);
        btnDismiss.classList.toggle('hidden', extras.length === 0);
    }

    async function refreshAdvancedPlans() {
        try {
            // Calls plan-catalog's refresh() only when the lazy module has already loaded.
            await reloadPowerPlans();
        } catch (err) {
            console.error('advanced power plan refresh failed', err);
        }
    }

    async function deleteSelected() {
        if (busy) return;
        const guids = Array.from(list.querySelectorAll('input[type="checkbox"]:checked'), input => input.value);
        if (guids.length === 0) return;

        busy = true;
        updateDeleteButton();
        try {
            const result = await Host.call('deleteExtraPlans', { guids });
            const deletedCount = Array.isArray(result?.deleted) ? result.deleted.length : 0;
            const failedCount = Array.isArray(result?.failed) ? result.failed.length : 0;
            setStatus(format('extra_plans_result', { deleted: deletedCount, failed: failedCount }), failedCount > 0);
            await refreshAdvancedPlans();

            if (failedCount === 0) {
                closing = true;
                updateDeleteButton();
                closeTimer = setTimeout(close, 900);
            } else {
                const fresh = await Host.call('findExtraPlans');
                renderReport(fresh);
            }
        } catch (err) {
            setStatus(t('msg_err') + (err?.message || err), true);
        } finally {
            busy = false;
            updateDeleteButton();
        }
    }

    async function dismissCurrent() {
        if (busy || !currentReport) return;
        const guids = (currentReport.extras || []).map(plan => plan.guid);
        if (guids.length === 0) {
            close();
            return;
        }
        busy = true;
        updateDeleteButton();
        try {
            await Host.call('dismissExtraPlans', { guids });
            close();
        } catch (err) {
            setStatus(t('msg_err') + (err?.message || err), true);
        } finally {
            busy = false;
            updateDeleteButton();
        }
    }

    async function openManual() {
        setStatus('', false);
        try {
            const report = await Host.call('findExtraPlans');
            renderReport(report);
            show();
        } catch (err) {
            renderReport({ extras: [] });
            setStatus(t('msg_err') + (err?.message || err), true);
            show();
        }
    }

    async function autoCheck() {
        try {
            await getSetupReady();
            await waitUntilHidden(welcomeOverlay);

            const report = await Host.call('findExtraPlans');
            if (!report?.shouldPrompt) return;
            setStatus('', false);
            renderReport(report);
            show();
        } catch (err) {
            console.error('extra power plan check failed', err);
        }
    }

    btnDelete.addEventListener('click', deleteSelected);
    btnLater.addEventListener('click', close);
    btnDismiss.addEventListener('click', dismissCurrent);
    document.addEventListener('keydown', event => {
        if (isHidden(overlay)) return;
        if (event.key === 'Escape' && !busy) {
            event.preventDefault();
            close();
            return;
        }
        if (event.key !== 'Tab') return;
        const focusable = Array.from(modal.querySelectorAll(
            'button:not([disabled]):not(.hidden), input:not([disabled]), [tabindex]:not([tabindex="-1"])'
        )).filter(element => element.offsetParent !== null);
        if (focusable.length === 0) return;
        const first = focusable[0];
        const last = focusable[focusable.length - 1];
        if (event.shiftKey && document.activeElement === first) {
            event.preventDefault();
            last.focus();
        } else if (!event.shiftKey && document.activeElement === last) {
            event.preventDefault();
            first.focus();
        }
    });

    document.addEventListener('langchanged', () => {
        if (!currentReport || isHidden(overlay)) return;
        renderReport(currentReport);
    });

    openManualFn = openManual;
    document.addEventListener('settingsloaded', () => {
        autoCheck().then(() => {
            extraPlansChecked = true;
            ui.checkReveal?.();
        });
    }, { once: true });
}

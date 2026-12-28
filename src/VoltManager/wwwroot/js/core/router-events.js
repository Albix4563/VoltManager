/**
 * DOM event listener wiring (tabs, keyboard navigation, quick actions, widget filters) for the router.
 */
export function wireRouterInteractions({
    win, doc, $, api, state, reveal, feedback, actions, scrollableTabGroups, hidden,
}) {
    for (const list of doc.querySelectorAll('[data-vm-detail-list]')) {
        const group = list.dataset.vmDetailList;
        list.addEventListener('click', (event) => {
            const tab = event.target.closest?.('[data-vm-detail-tab]');
            if (tab) api.activateDetail(group, tab.dataset.vmDetailTab);
        });
        list.addEventListener('keydown', (event) => {
            const current = event.target.closest?.('[data-vm-detail-tab]');
            if (!current) return;
            const vertical = feedback.updateDetailOrientation(group);
            const back = vertical ? 'ArrowUp' : 'ArrowLeft';
            const forward = vertical ? 'ArrowDown' : 'ArrowRight';
            if (!['Home', 'End', back, forward].includes(event.key)) return;
            const tabs = Array.from(list.querySelectorAll('[data-vm-detail-tab]'));
            const index = tabs.indexOf(current);
            const next = event.key === 'Home' ? tabs[0] : event.key === 'End' ? tabs[tabs.length - 1]
                : tabs[(index + (event.key === forward ? 1 : -1) + tabs.length) % tabs.length];
            event.preventDefault();
            api.activateDetail(group, next.dataset.vmDetailTab);
            next.focus();
        });
    }

    const cancelPendingSource = (event) => {
        if (reveal.getWaitingForBattery() === 'source' && event.target.matches?.('input, select, button')) {
            reveal.clearWaitingForBattery();
            reveal.queueCheckpoint(false, true);
        }
    };
    for (const eventName of ['focusin', 'input', 'change']) {
        $('power-timeouts-mount')?.addEventListener(eventName, cancelPendingSource);
    }
    $('vm-changelog-disclosure')?.addEventListener('toggle', feedback.syncHistoryVisibility);

    for (const group of scrollableTabGroups) {
        doc.querySelector(`[data-vm-subnav="${group}"]`)?.addEventListener('focusin', (event) => {
            if (event.target.dataset?.vmSubnavTarget === state.subviews[group]) feedback.revealSelectedTab(group);
        });
    }

    $('vm-automation-rules')?.addEventListener('click', (event) => {
        const input = event.target;
        if (!input.matches?.('input.toggle-checkbox[data-rule]')) return;
        feedback.cancelFeedback();
        if (!feedback.wantsFeedback(event) || !('pseudoElement' in (win.KeyframeEffect?.prototype || {}))) return;
        const from = input.checked ? 'calc(26px - 3rem)' : 'calc(3rem - 26px)';
        feedback.playFeedback(input.nextElementSibling, [{ translate: from }, { translate: '0px' }], 110, '::after');
    });

    $('nav-list')?.addEventListener('click', (event) => {
        const link = event.target.closest?.('a[data-view]');
        if (!link) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        api.activateView(link.dataset.view, true, event);
    }, true);

    doc.addEventListener('click', (event) => {
        const sub = event.target.closest?.('[data-vm-subnav-target]');
        if (sub) { event.preventDefault(); api.activateSubview(sub.dataset.vmSubnavGroup, sub.dataset.vmSubnavTarget); return; }
        const go = event.target.closest?.('[data-vm-go]');
        if (go) { event.preventDefault(); api.activateView(go.dataset.vmGo, true, event); return; }
        const action = event.target.closest?.('[data-vm-action]');
        if (action) {
            event.preventDefault();
            feedback.cancelFeedback();
            if (feedback.wantsFeedback(event)) {
                feedback.playFeedback(action.querySelector('.material-symbols-outlined'), [
                    { transform: 'translateY(1px) scale(.93)' }, { transform: 'none' },
                ], 105);
            }
            void actions.quickAction(action.dataset.vmAction);
            return;
        }
        const filter = event.target.closest?.('[data-widget-filter]');
        if (filter) { event.preventDefault(); actions.filterWidgets(filter.dataset.widgetFilter); }
    });

    doc.addEventListener('keydown', (event) => {
        const current = event.target.closest?.('[data-vm-subnav-target]');
        if (!current) return;
        const keys = ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'];
        if (!keys.includes(event.key)) return;
        const group = current.dataset.vmSubnavGroup;
        const tabs = Array.from(doc.querySelectorAll(`[data-vm-subnav-group="${group}"]`)).filter((tab) => !hidden(tab));
        if (!tabs.length) return;
        const index = Math.max(0, tabs.indexOf(current));
        const nextIndex = event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1
            : (index + (event.key === 'ArrowRight' || event.key === 'ArrowDown' ? 1 : -1) + tabs.length) % tabs.length;
        event.preventDefault();
        const next = tabs[nextIndex];
        if (scrollableTabGroups.includes(group)) next.focus({ preventScroll: true });
        else next.focus();
        api.activateSubview(group, next.dataset.vmSubnavTarget);
    });
}

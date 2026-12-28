/**
 * Motion feedback, scrollable tab alignment, and detail-list orientation helpers for the router.
 */
import { getResourceProfile } from './state.js';

export function createRouterFeedback({
    win, doc, $, state, detailRoutes, scrollableTabGroups, getComputedStyleFn, dispatchView,
}) {
    const runningFeedback = new Set();
    const reducedMotion = win.matchMedia?.('(prefers-reduced-motion: reduce)');
    let historyVisible = false;

    function cancelFeedback() {
        for (const animation of runningFeedback) animation.cancel();
        runningFeedback.clear();
    }

    function wantsFeedback(event) {
        return event?.isTrusted === true && !doc.hidden &&
            getResourceProfile()?.uiVisible !== false && !reducedMotion?.matches;
    }

    function playFeedback(node, frames, duration, pseudoElement) {
        if (!node?.animate) return;
        let animation;
        try {
            animation = node.animate(frames, {
                duration,
                easing: 'cubic-bezier(.25,.9,.3,1)',
                pseudoElement,
            });
        } catch {
            return;
        }
        runningFeedback.add(animation);
        animation.onfinish = animation.oncancel = () => runningFeedback.delete(animation);
    }

    function animateRoute(target, indicator, previousTop) {
        const distance = previousTop - parseFloat(indicator?.style.top);
        if (Number.isFinite(distance) && distance !== 0) {
            const long = Math.abs(distance) > 104;
            const y = long ? 12 * Math.sign(distance) : distance;
            playFeedback(indicator, [
                { transform: 'translateY(' + y + 'px)' },
                { transform: 'translateY(0)' },
            ], long ? 145 : 165);
        }
        if (state.view === 'widgets' || (state.view === 'settings' && state.subviews.settings === 'updates')) return;
        playFeedback(target.querySelector('.vm-view-heading > .vm-ui-group'), [
            { transform: 'translateY(5px)', opacity: 0.92 },
            { transform: 'translateY(0)', opacity: 1 },
        ], 150);
    }

    function revealSelectedTab(group) {
        if (!scrollableTabGroups.includes(group) || state.view !== group) return;
        const tab = $('vm-tab-' + group + '-' + state.subviews[group]);
        const rail = tab?.parentElement;
        const width = rail?.clientWidth;
        if (!width || rail.scrollWidth <= width) return;
        const left = rail.getBoundingClientRect().left + rail.clientLeft + 3;
        const right = left + width - 6;
        const rect = tab.getBoundingClientRect();
        const dx = rect.left < left || rect.width > right - left
            ? rect.left - left : Math.max(0, rect.right - right);
        if (Math.abs(dx) >= 0.5) rail.scrollBy?.({ left: dx, behavior: 'instant' });
    }

    function updateDetailOrientation(group) {
        if (!Object.hasOwn(detailRoutes, group)) return;
        const list = doc.querySelector(`[data-vm-detail-list="${group}"]`);
        if (!list) return;
        const vertical = getComputedStyleFn(list).flexDirection === 'column';
        list.setAttribute('aria-orientation', vertical ? 'vertical' : 'horizontal');
        return vertical;
    }

    function syncHistoryVisibility() {
        const visible = state.view === 'settings' && state.subviews.settings === 'updates' &&
            state.details.updates === 'history' && !!$('vm-changelog-disclosure')?.open;
        const entering = visible && !historyVisible;
        historyVisible = visible;
        if (entering) dispatchView('changelog');
    }

    reducedMotion?.addEventListener?.('change', (event) => { if (event.matches) cancelFeedback(); });

    return {
        cancelFeedback,
        wantsFeedback,
        playFeedback,
        animateRoute,
        revealSelectedTab,
        updateDetailOrientation,
        syncHistoryVisibility,
    };
}

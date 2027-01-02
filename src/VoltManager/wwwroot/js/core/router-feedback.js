/**
 * Motion feedback, scrollable tab alignment, and detail-list orientation helpers for the router.
 */
import { getResourceProfile } from './state.js';

const SLIDE_MS = 220;
// Stays within the compact page gutter, so a sliding view never adds a horizontal scrollbar.
const SLIDE_PX = 12;
const INDICATOR_INSET_PX = 16; // 8px on each side, as in layout.css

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
        if (pseudoElement && !('pseudoElement' in (win.KeyframeEffect?.prototype || {}))) return;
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

    const showing = (view, tab) => state.view === view && state.subviews[view] === tab;

    function canSlide() {
        const { anim, perf } = doc.documentElement.dataset;
        return anim !== 'low' && perf !== 'lite';
    }

    // The new content arrives from the side of the tab that was chosen. `a` is the previous tab's
    // rect, read before the switch: an inactive nav item drops its label and shrinks.
    function slideIn(node, a, to, axis = 'X') {
        // Live process rows and the long changelog stay still.
        if (!canSlide() || showing('monitoring', 'processes') || showing('settings', 'updates')) return;
        const b = to?.getBoundingClientRect();
        const back = a && b && (b.left - a.left || b.top - a.top) < 0;
        playFeedback(node, [
            { transform: `translate${axis}(${back ? -SLIDE_PX : SLIDE_PX}px)`, opacity: 0 },
            { transform: 'none', opacity: 1 },
        ], SLIDE_MS);
    }

    function slideIndicator(a, to, pseudoElement) {
        if (!a || !to || !canSlide()) return;
        const b = to.getBoundingClientRect();
        const width = b.width - INDICATOR_INSET_PX;
        if (a.top !== b.top || width <= 0) return; // wrapped tabs: no straight path
        const scale = Math.max(0, a.width - INDICATOR_INSET_PX) / width;
        playFeedback(to, [
            { transformOrigin: 'left', transform: `translateX(${a.left - b.left}px) scaleX(${scale})` },
            { transformOrigin: 'left', transform: 'none' },
        ], SLIDE_MS, pseudoElement);
    }

    function animateRoute(target, from, to) {
        slideIndicator(from, to, '::after');
        if (showing('settings', 'updates')) return;
        if (canSlide() && !showing('monitoring', 'processes')) {
            slideIn(target, from, to);
            return;
        }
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
        slideIn,
        slideIndicator,
        revealSelectedTab,
        updateDetailOrientation,
        syncHistoryVisibility,
    };
}

/**
 * Motion feedback, scrollable tab alignment, and detail-list orientation helpers for the router.
 */
import { getResourceProfile } from './state.js';

const SLIDE_MS = 220;
// Stays within the compact page gutter, so a sliding view never adds a horizontal scrollbar.
const SLIDE_PX = 12;
const NAV_PARTS = '#side-nav :is(.nav-item, .side-nav__status, .vm-status-item)';
const NAV_LABEL = '.nav-item__label, #monitoring-label';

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
        const { anim, motion } = doc.documentElement.dataset;
        return anim !== 'low' && motion !== 'still';
    }

    function indicatorBox(tab, pseudoElement) {
        if (!tab) return null;
        const box = tab.getBoundingClientRect();
        const line = getComputedStyleFn(tab, pseudoElement);
        return { left: box.left + parseFloat(line.left), top: box.top, width: parseFloat(line.width) };
    }

    // The new content arrives from the side of the tab that was chosen.
    function slideIn(node, from, to, axis = 'X') {
        // Live process rows and the long changelog stay still.
        if (!canSlide() || showing('monitoring', 'processes') || showing('settings', 'updates')) return;
        const b = to?.getBoundingClientRect();
        const back = from && b && (b.left - from.left || b.top - from.top) < 0;
        playFeedback(node, [
            { transform: `translate${axis}(${back ? -SLIDE_PX : SLIDE_PX}px)`, opacity: 0 },
            { transform: 'none', opacity: 1 },
        ], SLIDE_MS);
    }

    function slideIndicator(tab, pseudoElement, from, to = indicatorBox(tab, pseudoElement)) {
        // Wrapped tabs have no straight path.
        if (!canSlide() || !from || !to || from.top !== to.top || !(from.width > 0 && to.width > 0)) return;
        playFeedback(tab, [
            { transformOrigin: 'left', transform: `translateX(${from.left - to.left}px) scaleX(${from.width / to.width})` },
            { transformOrigin: 'left', transform: 'none' },
        ], SLIDE_MS, pseudoElement);
    }

    const currentLink = () => doc.querySelector('#nav-list [aria-current="page"]');
    const openLabel = (node) => {
        const label = node.querySelector(NAV_LABEL);
        return label?.offsetWidth > 1 ? label : null;
    };

    // Top bar geometry before a change. Read it, change the DOM, then call moveNav.
    function snapshotNav(event) {
        if (!wantsFeedback(event) || !canSlide()) return null;
        return {
            line: indicatorBox(currentLink(), '::after'),
            parts: new Map(Array.from(doc.querySelectorAll(NAV_PARTS), (node) => {
                const label = openLabel(node);
                return [node, { left: node.getBoundingClientRect().left, label, rect: label?.getBoundingClientRect() }];
            })),
        };
    }

    // Labels open and close with the layout settled at once: the parts only travel to
    // their new place with transforms, so no frame of the animation needs a layout.
    function moveNav(before) {
        if (!before) return;
        const link = currentLink();
        const line = indicatorBox(link, '::after');
        const moves = Array.from(before.parts, ([node, old]) => {
            const dx = old.left - node.getBoundingClientRect().left;
            const label = openLabel(node);
            const closed = old.label && !label ? old.label : null;
            const rect = closed?.getBoundingClientRect();
            return { node, dx, opened: old.label ? null : label, closed, rect, oldRect: old.rect };
        });
        for (const { node, dx, opened, closed, rect, oldRect } of moves) {
            if (node === link && line) line.left += dx; // the underline travels with its item
            const status = closed?.id === 'monitoring-label';
            if (Math.abs(dx) >= 1 || status) {
                const overflow = status ? { overflow: 'visible' } : {};
                playFeedback(node, [{ ...overflow, transform: `translateX(${dx}px)` }, { ...overflow, transform: 'none' }], SLIDE_MS);
            }
            if (closed) {
                // Centered flex items shift their static position when their width is restored.
                const x = oldRect.left - rect.left - dx + (status ? 0 : (oldRect.width - rect.width) / 2);
                const y = oldRect.top - rect.top + (oldRect.height - rect.height) / 2;
                const fixed = { width: `${oldRect.width}px`, height: `${oldRect.height}px`, clip: 'auto', transform: `translate(${x}px, ${y}px)` };
                playFeedback(closed, [
                    { ...fixed, clipPath: 'inset(0)', opacity: 1 },
                    { ...fixed, clipPath: 'inset(0 100% 0 0)', opacity: 0 },
                ], SLIDE_MS);
            }
            if (opened) {
                playFeedback(opened, [
                    { clipPath: 'inset(0 100% 0 0)', opacity: 0 }, { clipPath: 'inset(0)', opacity: 1 },
                ], SLIDE_MS);
            }
        }
        slideIndicator(link, '::after', before.line, line);
    }

    function animateRoute(target, before) {
        const still = showing('settings', 'updates');
        if (!still && canSlide() && !showing('monitoring', 'processes')) {
            slideIn(target, before?.line, currentLink());
            moveNav(before);
            return;
        }
        moveNav(before);
        if (still) return;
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
        indicatorBox,
        snapshotNav,
        moveNav,
        revealSelectedTab,
        updateDetailOrientation,
        syncHistoryVisibility,
    };
}

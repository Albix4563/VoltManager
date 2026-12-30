/**
 * Keyboard and focus ownership for the dashboard's sibling overlays.
 * The top dialog follows their painted order, not the order requests arrive.
 */
const scopes = new WeakMap();
const tabStops = 'a[href], button, input, select, textarea, summary, [contenteditable="true"], [tabindex]';

function createScope(doc) {
    const entries = new Map();
    const locked = new Set();
    let active = null;
    let pageOpener = null;
    const Observer = doc.defaultView?.MutationObserver;
    const observer = Observer ? new Observer(lockBackground) : null;

    function usable(node) {
        return !!node?.isConnected && node !== doc.body && node !== doc.documentElement && !node.disabled && !node.matches(':disabled') &&
            !node.closest('[inert], [hidden], [aria-hidden="true"]') &&
            (node.getClientRects?.().length ?? 1) > 0 &&
            doc.defaultView?.getComputedStyle(node).visibility !== 'hidden';
    }

    function focusFirst(candidates, preventScroll = true) {
        for (const candidate of candidates) {
            if (!usable(candidate)) continue;
            candidate.focus({ preventScroll });
            if (doc.activeElement === candidate) return;
        }
    }

    function focusable(entry) {
        return [...entry.panel.querySelectorAll(tabStops)].filter(node => node.tabIndex >= 0 && usable(node));
    }

    function focusInside(entry, preferred) {
        focusFirst([preferred, entry.lastFocus, entry.initialFocus(), ...focusable(entry), entry.panel]);
    }

    function topEntry() {
        let top = null;
        let highest = -Infinity;
        for (const child of doc.body.children) {
            const entry = entries.get(child);
            if (!entry) continue;
            const layer = Number(doc.defaultView?.getComputedStyle(child).zIndex) || 0;
            if (layer >= highest) {
                highest = layer;
                top = entry;
            }
        }
        // The dashboard mounts all overlay frames directly in body.
        return top ?? entries.values().next().value ?? null;
    }

    function present(restoreTarget, opener) {
        const previous = active;
        active = topEntry();
        for (const node of locked) {
            if (!active || active.overlay === node) {
                node.inert = false;
                locked.delete(node);
            }
        }
        if (previous !== active) {
            if (active) focusInside(active);
            else {
                focusFirst([restoreTarget?.(), opener, pageOpener,
                    doc.querySelector('#nav-list [aria-current="page"]'),
                    doc.querySelector('#nav-list a[data-view]')]);
                pageOpener = null;
            }
        }
        if (active) lockBackground();
        else observer?.disconnect();
    }

    function lockBackground() {
        if (!active) return;
        for (const node of locked) {
            if (node.parentElement === doc.body) continue;
            node.inert = false;
            locked.delete(node);
        }
        for (const child of doc.body.children) {
            if (child === active.overlay || child.inert || child.matches('script, style, link, template')) continue;
            child.inert = true;
            locked.add(child);
        }
    }

    doc.addEventListener('focusin', event => {
        if (!active) return;
        if (active.panel.contains(event.target) && usable(event.target)) active.lastFocus = event.target;
        else focusInside(active);
    });

    doc.addEventListener('keydown', event => {
        if (!active || event.isComposing) return;
        if (event.key === 'Escape') {
            event.preventDefault();
            event.stopImmediatePropagation();
            if (!event.repeat) active.onEscape?.();
            return;
        }
        if (event.key !== 'Tab') return;
        const items = focusable(active);
        const index = items.indexOf(doc.activeElement);
        if (index >= 0 && (event.shiftKey ? index > 0 : index < items.length - 1)) return;
        event.preventDefault();
        focusFirst([event.shiftKey ? items.at(-1) : items[0], active.panel], false);
    }, true);

    return {
        open(entry) {
            if (entries.has(entry.overlay)) return;
            entry.opener = doc.activeElement;
            entry.lastFocus = null;
            if (!active) {
                pageOpener = entry.opener;
                observer?.observe(doc.body, { childList: true });
            }
            entries.set(entry.overlay, entry);
            entry.overlay.classList.remove('hidden');
            entry.overlay.classList.add('flex');
            present();
        },
        close(entry, restoreTarget) {
            if (entries.get(entry.overlay) !== entry) return;
            entries.delete(entry.overlay);
            entry.overlay.classList.add('hidden');
            entry.overlay.classList.remove('flex');
            present(restoreTarget, entry.opener);
            entry.opener = entry.lastFocus = null;
        },
        focus(entry, target) {
            if (active === entry) focusInside(entry, target);
        },
        isTop(entry) { return active === entry; },
    };
}

export function createModalFocus(overlay, { initialFocus = () => null, onEscape } = {}) {
    const doc = overlay.ownerDocument ?? document;
    if (!scopes.has(doc)) scopes.set(doc, createScope(doc));
    const scope = scopes.get(doc);
    const entry = { overlay, panel: overlay.querySelector('[role="dialog"]') ?? overlay, initialFocus, onEscape };
    return {
        open: () => scope.open(entry),
        close: restoreTarget => scope.close(entry, restoreTarget),
        focus: target => scope.focus(entry, target),
        focusPanel: () => scope.focus(entry, entry.panel),
        isTop: () => scope.isTop(entry),
    };
}

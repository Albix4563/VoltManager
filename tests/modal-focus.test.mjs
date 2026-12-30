import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createDocumentHarness, event, FakeNode } from './helpers/dom-harness.mjs';
import { createModalFocus } from '../src/VoltManager/wwwroot/js/core/overlays/modal-focus.js';

function fixture() {
    const doc = createDocumentHarness();
    doc.defaultView = { getComputedStyle: node => ({ zIndex: node.layer, visibility: 'visible' }) };
    function node(parent, init = {}) {
        const el = parent.appendChild(new FakeNode(init));
        el.ownerDocument = doc;
        el.inert = false;
        el.hidden = false;
        el.contains = child => {
            while (child) {
                if (child === el) return true;
                child = child.parentElement;
            }
            return false;
        };
        el.closest = () => {
            for (let ancestor = el; ancestor; ancestor = ancestor.parentElement) {
                if (ancestor.inert || ancestor.hidden || ancestor.classList.contains('hidden')) return ancestor;
            }
            return null;
        };
        el.focus = () => {
            if (el.closest() || el.disabled) return;
            doc.activeElement = el;
            doc.dispatchEvent(event('focusin', { target: el }));
        };
        return el;
    }
    const nav = node(doc.body);
    const opener = node(nav, { tagName: 'BUTTON' });
    const fallback = node(nav, { tagName: 'A' });
    doc.registerSelector('#nav-list [aria-current="page"]', fallback);
    opener.focus();
    function modal(layer, onEscape) {
        const overlay = node(doc.body, { classes: ['hidden'] });
        overlay.layer = layer;
        const panel = node(overlay);
        panel.tabIndex = -1;
        const first = node(panel, { tagName: 'BUTTON' });
        const last = node(panel, { tagName: 'BUTTON' });
        panel.querySelectorAll = () => [first, last];
        overlay.registerQuery('[role="dialog"]', panel);
        const focus = createModalFocus(overlay, { initialFocus: () => first, onEscape: () => onEscape?.(focus) });
        return { overlay, panel, first, last, focus };
    }
    function key(key, extra = {}) {
        const press = event('keydown', { key, ...extra });
        doc.dispatchEvent(press);
        return press.defaultPrevented;
    }
    return { doc, nav, opener, fallback, modal, key, node };
}

test('backdrop is inert, Tab wraps among eligible controls and focus returns to the opener', () => {
    const h = fixture();
    const preLocked = h.node(h.doc.body);
    preLocked.inert = true;
    const modal = h.modal(100, focus => focus.close());
    modal.focus.open();
    assert.equal(h.nav.inert, true);
    assert.equal(h.doc.activeElement, modal.first);
    assert.equal(h.key('Tab', { shiftKey: true }), true);
    assert.equal(h.doc.activeElement, modal.last);
    assert.equal(h.key('Tab'), true);
    assert.equal(h.doc.activeElement, modal.first);
    modal.first.disabled = true;
    modal.last.disabled = true;
    assert.equal(h.key('Tab'), true);
    assert.equal(h.doc.activeElement, modal.panel);
    assert.equal(h.key('Escape'), true);
    assert.equal(h.doc.activeElement, h.opener);
    assert.equal(h.nav.inert, false);
    assert.equal(preLocked.inert, true);
});

test('one Escape acts on the visually top dialog, holding it does not dismiss the next', () => {
    const h = fixture();
    const low = h.modal(110, focus => focus.close());
    const top = h.modal(115, focus => focus.close());
    top.focus.open();
    low.focus.open(); // A later request can be visually underneath.
    assert.equal(low.overlay.inert, true);
    assert.equal(h.doc.activeElement, top.first);
    h.key('Escape');
    assert.equal(h.doc.activeElement, low.first);
    assert.equal(low.overlay.inert, false);
    assert.equal(h.key('Escape', { repeat: true }), true);
    assert.equal(h.doc.activeElement, low.first);
    h.opener.disabled = true;
    h.key('Escape');
    assert.equal(h.doc.activeElement, h.fallback);
});

test('a late close under another dialog does not steal focus or lose the page opener', () => {
    const h = fixture();
    const low = h.modal(110);
    const top = h.modal(120);
    low.focus.open();
    low.last.focus();
    top.focus.open();
    low.focus.close();
    assert.equal(h.doc.activeElement, top.first);
    top.focus.close();
    assert.equal(h.doc.activeElement, h.opener);
});

test('a returning lower dialog regains its last control, with a preferred recovery target on final close', () => {
    const h = fixture();
    const low = h.modal(110);
    const top = h.modal(120);
    low.focus.open();
    low.last.focus();
    top.focus.open();
    top.focus.close();
    assert.equal(h.doc.activeElement, low.last);
    low.focus.close(() => h.fallback);
    assert.equal(h.doc.activeElement, h.fallback);
});

test('automatic open without an opener returns to current navigation rather than body', () => {
    const h = fixture();
    h.doc.body.isConnected = true;
    h.doc.body.focus = () => { h.doc.activeElement = h.doc.body; };
    h.doc.activeElement = h.doc.body;
    const modal = h.modal(100);
    modal.focus.open();
    h.doc.activeElement = h.doc.body; // Native focus falls back here when the active dialog is hidden.
    modal.focus.close();
    assert.equal(h.doc.activeElement, h.fallback);
});

test('body children added after open are inert only while an overlay owns focus', () => {
    const h = fixture();
    let callback;
    let observing = false;
    h.doc.defaultView.MutationObserver = class {
        constructor(handler) { callback = handler; }
        observe(target, options) {
            assert.equal(target, h.doc.body);
            assert.deepEqual(options, { childList: true });
            observing = true;
        }
        disconnect() { observing = false; }
    };
    const modal = h.modal(100);
    modal.focus.open();
    const toast = h.node(h.doc.body, { id: 'synthetic-toast' });
    if (observing) callback();
    assert.equal(toast.inert, true);
    modal.focus.close();
    const later = h.node(h.doc.body, { id: 'synthetic-later' });
    assert.equal(observing, false);
    assert.equal(toast.inert, false);
    assert.equal(later.inert, false);
});

test('update, welcome and override dialogs have modal semantics in the real page', () => {
    const html = readFileSync(new URL('../src/VoltManager/wwwroot/index.html', import.meta.url), 'utf8');
    for (const id of ['update-modal-overlay', 'welcome-overlay', 'manual-override-overlay']) {
        const start = html.indexOf(`id="${id}"`);
        assert.notEqual(start, -1);
        assert.match(html.slice(start, start + 350), /role="dialog"[^>]+aria-modal="true"/);
    }
});

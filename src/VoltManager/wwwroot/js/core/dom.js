/**
 * Shared DOM utility helpers for dashboard modules.
 */
import { publish } from './host-globals.js';

export function byId(id) {
    return typeof document !== 'undefined' ? document.getElementById(id) : null;
}

export function esc(value) {
    return String(value == null ? '' : value)
        .replaceAll('&', '&amp;')
        .replaceAll('<', '&lt;')
        .replaceAll('>', '&gt;')
        .replaceAll('"', '&quot;')
        .replaceAll("'", '&#39;');
}

export function escAttr(value) {
    return esc(value);
}

export function setText(element, value) {
    const text = value == null ? '' : String(value);
    if (element && element.textContent !== text) element.textContent = text;
}

export function setToggle(element, on) {
    if (!element) return;
    const value = on ? 'true' : 'false';
    element.dataset.on = value;
    if (element.getAttribute?.('role') === 'switch') {
        element.setAttribute('aria-checked', value);
    }
}

export function show(element, visible) {
    if (element && element.classList.contains('hidden') === !!visible) {
        element.classList.toggle('hidden', !visible);
    }
}

export function initDom() {
    return publish('VoltDom', { byId, esc, escAttr, setText, setToggle, show });
}

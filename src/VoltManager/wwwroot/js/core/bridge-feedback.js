/** Present local transport observations, never host-supplied prose or a command to retry. */
import { Host } from './bridge.js';
import { I18n } from '../i18n/index.js';

const warningKeys = new Map([
    ['unresponsive', 'bridge_unresponsive'],
    ['degraded', 'bridge_degraded'],
    ['disconnected', 'bridge_disconnected'],
]);

export function initBridgeStatus() {
    const status = document.getElementById('vm-bridge-status');
    if (!status || !Host.available) return;
    let hadWarning = false;
    function render() {
        // The snapshot is authoritative even when a native push uses this event name.
        const warningKey = warningKeys.get(Host.health);
        const warning = Boolean(warningKey);
        hadWarning ||= warning;
        status.classList.toggle('vm-feedback-bar', warning);
        status.classList.toggle('sr-only', !warning);
        const copy = hadWarning ? I18n.t(warningKey || 'bridge_recovered') : '';
        if (status.textContent !== copy) status.textContent = copy;
    }
    document.addEventListener('bridge:healthChanged', render);
    document.addEventListener('langchanged', render);
    render();
}

// Explicitly opt a single button into progress. Never infer a control from focus
// or disable anything: other owners (e.g. unavailable settings) keep their locks.
export function pendingButtonAction(button, run, { disableAccessibly = false } = {}) {
    return async () => {
        const disabled = button.getAttribute('aria-disabled');
        const busy = button.getAttribute('aria-busy');
        if (button.disabled || disabled === 'true' || busy === 'true') return;
        const label = button.querySelector('[data-vm-progress]');
        button.setAttribute('aria-busy', 'true');
        if (disableAccessibly) button.setAttribute('aria-disabled', 'true');
        if (label) label.hidden = false;
        try { await run(); }
        finally {
            if (label) label.hidden = true;
            restoreAttribute(button, 'aria-busy', busy);
            if (disableAccessibly) restoreAttribute(button, 'aria-disabled', disabled);
        }
    };
}

function restoreAttribute(element, attribute, previous) {
    if (previous === null) element.removeAttribute(attribute);
    else element.setAttribute(attribute, previous);
}

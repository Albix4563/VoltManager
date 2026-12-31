/** Present local transport observations, never host-supplied prose or a command to retry. */
import { Host } from './bridge.js';
import { I18n } from '../i18n/index.js';

export function initBridgeStatus() {
    const status = document.getElementById('vm-bridge-status');
    if (!status || !Host.available) return;
    let hadWarning = false;
    function render() {
        // The snapshot is authoritative even when a native push uses this event name.
        const state = Host.health;
        const warning = state !== 'healthy';
        hadWarning ||= warning;
        status.classList.toggle('vm-feedback-bar', warning);
        status.classList.toggle('sr-only', !warning);
        const copy = warning ? I18n.t(state === 'unresponsive' ? 'rpc_timeout' : 'bridge_' + state) : hadWarning ? I18n.t('bridge_recovered') : '';
        if (status.textContent !== copy) status.textContent = copy;
    }
    Host.on('bridge:healthChanged', render);
    document.addEventListener('langchanged', render);
    render();
}

// Explicitly opt a single button into progress. Never infer a control from focus
// or disable anything: other owners (e.g. unavailable settings) keep their locks.
export function pendingButtonAction(button, run) {
    return async () => {
        if (button.disabled || button.getAttribute('aria-busy') === 'true') return;
        const previous = button.getAttribute('aria-busy');
        const label = button.querySelector('[data-vm-progress]');
        button.setAttribute('aria-busy', 'true');
        if (label) label.hidden = false;
        try { await run(); }
        finally {
            if (label) label.hidden = true;
            if (previous === null) button.removeAttribute('aria-busy');
            else button.setAttribute('aria-busy', previous);
        }
    };
}

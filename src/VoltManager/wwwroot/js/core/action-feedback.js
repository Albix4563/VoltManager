import { Host } from './bridge.js';
import { byId } from './dom.js';
import { I18n } from '../i18n/index.js';

let currentKey = null;

function renderActionFeedback() {
    const panel = byId('vm-action-feedback');
    const message = byId('vm-action-feedback-message');
    if (!panel || !message) return;
    panel.hidden = !currentKey;
    message.textContent = currentKey ? I18n.t(currentKey) : '';
}

export function reportActionFailure(error, key = 'action_failed') {
    currentKey = key;
    renderActionFeedback();
    Host?.fail?.(error);
}

export function initActionFeedback() {
    currentKey = null;
    byId('vm-action-feedback-close')?.addEventListener('click', () => {
        currentKey = null;
        renderActionFeedback();
    });
    document.addEventListener('langchanged', renderActionFeedback);
}

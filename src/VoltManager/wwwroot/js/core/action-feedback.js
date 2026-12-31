import { Host } from './bridge.js';
import { byId } from './dom.js';
import { I18n } from '../i18n/index.js';

let currentNotice = null;

function renderActionFeedback() {
    const panel = byId('vm-action-feedback');
    const message = byId('vm-action-feedback-message');
    if (!panel || !message) return;
    panel.hidden = !currentNotice;
    message.textContent = currentNotice ? I18n.t(currentNotice.key) : '';
}

export function reportActionFailure(error, key = 'action_failed') {
    const notice = { key };
    currentNotice = notice;
    renderActionFeedback();
    Host?.fail?.(error);
    // A caller can only dismiss this exact notice, not another with the same copy.
    return () => { if (currentNotice === notice) clearActionFeedback(); };
}

function clearActionFeedback() {
    currentNotice = null;
    renderActionFeedback();
}

export function initActionFeedback() {
    currentNotice = null;
    byId('vm-action-feedback-close')?.addEventListener('click', clearActionFeedback);
    document.addEventListener('langchanged', renderActionFeedback);
}

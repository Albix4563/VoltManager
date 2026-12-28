/**
 * Shared Settings helpers and modal confirmation primitive.
 * Exposes window.VoltSettingsCore (updates-section and appearance-settings
 * attach syncAutoUpdateToggles and prepareReveal when loaded).
 */
(function () {
    function lang() {
        return window.I18n && I18n.getLang ? I18n.getLang() : 'it';
    }

    function lt(key) {
        return window.I18n && I18n.feature ? I18n.feature('settings', key, lang()) : key;
    }

    function tr(key, fallback) {
        if (!window.I18n || !I18n.t) return fallback;
        const value = I18n.t(key);
        return value === key ? fallback : value;
    }

    function esc(s) {
        const div = document.createElement('div');
        div.textContent = s == null ? '' : String(s);
        return div.innerHTML
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function setStatus(text, isError) {
        const statusEl = document.getElementById('update-status');
        if (!statusEl) return;
        statusEl.textContent = text || '';
        statusEl.classList.remove('hidden', 'ok', 'err');
        statusEl.classList.add(isError ? 'err' : 'ok');
    }

    function setToggle(el, on) {
        if (!el) return;
        el.dataset.on = on ? 'true' : 'false';
        if (el.getAttribute?.('role') === 'switch') el.setAttribute('aria-checked', el.dataset.on);
    }

    function normalizeUpdateInfo(info) {
        const normalized = Object.assign({}, info || {});
        normalized.currentVersion = normalized.currentVersion || normalized.version || '';
        normalized.latestVersion = normalized.latestVersion || normalized.newVersion || normalized.targetVersion || '';
        return normalized;
    }

    function formatVersion(ver) {
        const value = ver == null ? '' : String(ver).trim();
        if (!value || value === '?') return 'N/D';
        return value.toLowerCase().startsWith('v') ? value : 'v' + value;
    }

    function normalizeVersion(ver) {
        return ver == null ? '' : String(ver).trim().replace(/^[vV]/, '');
    }

    function showRiskConfirm(copy) {
        return new Promise((resolve) => {
            const overlay = document.getElementById('channel-warn-overlay');
            const titleEl = document.getElementById('channel-warn-title');
            const bodyEl = document.getElementById('channel-warn-body');
            const btnConfirm = document.getElementById('channel-warn-confirm');
            const btnCancel = document.getElementById('channel-warn-cancel');
            if (!overlay || !btnConfirm || !btnCancel) {
                resolve(window.confirm(copy.body));
                return;
            }

            if (titleEl) titleEl.textContent = copy.title;
            if (bodyEl) bodyEl.textContent = copy.body;
            btnConfirm.textContent = copy.confirm;
            btnCancel.textContent = copy.cancel;

            const close = (accepted) => {
                overlay.classList.add('hidden');
                overlay.classList.remove('flex');
                btnConfirm.removeEventListener('click', onConfirm);
                btnCancel.removeEventListener('click', onCancel);
                overlay.removeEventListener('click', onOverlay);
                document.removeEventListener('keydown', onKey);
                resolve(accepted);
            };
            const onConfirm = () => close(true);
            const onCancel = () => close(false);
            const onOverlay = (e) => { if (e.target === overlay) close(false); };
            const onKey = (e) => { if (e.key === 'Escape') close(false); };

            btnConfirm.addEventListener('click', onConfirm);
            btnCancel.addEventListener('click', onCancel);
            overlay.addEventListener('click', onOverlay);
            document.addEventListener('keydown', onKey);
            overlay.classList.remove('hidden');
            overlay.classList.add('flex');
            btnConfirm.focus();
        });
    }

    window.VoltSettingsCore = Object.assign(window.VoltSettingsCore || {}, {
        lang,
        lt,
        tr,
        esc,
        setStatus,
        setToggle,
        normalizeUpdateInfo,
        formatVersion,
        normalizeVersion,
        showRiskConfirm,
    });
})();

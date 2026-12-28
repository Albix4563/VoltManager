/* Energy Tips lazy entry point. */
(function () {
    'use strict';
    const FEATURE_PATH = 'js/core/overlays/tips.feature.js';
    let loading = null;

    function ensureTips() {
        if (window.__tipsFeatureLoaded) return Promise.resolve(window.__tips);
        if (loading) return loading;
        const href = new URL(window.VM_ASSET_URL(FEATURE_PATH), document.baseURI).href;
        loading = import(href)
            .then(() => {
                window.__tipsFeatureLoaded = true;
                return window.__tips;
            })
            .catch((err) => {
                loading = null;
                throw err;
            });
        return loading;
    }

    const button = document.getElementById('btn-energy-tips');
    async function openOnFirstClick(event) {
        event.preventDefault();
        button?.removeEventListener('click', openOnFirstClick);
        try {
            const api = await ensureTips();
            if (api && api.open) api.open();
        } catch (error) {
            button?.addEventListener('click', openOnFirstClick);
            console.error('Energy Tips lazy load failed', error);
        }
    }
    button?.addEventListener('click', openOnFirstClick);
})();

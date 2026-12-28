/* Guided Tour lazy entry point. */
(function () {
    'use strict';
    const FEATURE_PATH = 'js/core/overlays/tour.feature.js';
    let loading = null;
    let loaded = false;

    function ensureTour() {
        if (loaded) return Promise.resolve(window.__tour);
        if (loading) return loading;
        const href = new URL(window.VM_ASSET_URL(FEATURE_PATH), document.baseURI).href;
        loading = import(href)
            .then(() => {
                loaded = true;
                return window.__tour;
            })
            .catch((err) => {
                loading = null;
                throw err;
            });
        return loading;
    }

    function settings() {
        const api = window.__voltSettings;
        return api && api.get ? api.get() : api;
    }

    async function replayEvent(name) {
        try {
            await ensureTour();
            document.dispatchEvent(new CustomEvent(name, { detail: { lazyReplay: true } }));
        } catch (error) {
            console.error('Guided Tour lazy load failed', error);
        }
    }

    function onWelcomeCompleted(event) {
        if (event.detail && event.detail.lazyReplay) return;
        document.removeEventListener('welcomecompleted', onWelcomeCompleted);
        replayEvent('welcomecompleted');
    }

    function onSettingsLoaded(event) {
        if (event.detail && event.detail.lazyReplay) return;
        const state = settings();
        if (!state || state.welcomeCompleted !== true || state.tourCompleted === true) return;
        document.removeEventListener('settingsloaded', onSettingsLoaded);
        replayEvent('settingsloaded');
    }

    document.addEventListener('welcomecompleted', onWelcomeCompleted);
    document.addEventListener('settingsloaded', onSettingsLoaded);

    const replayButton = document.getElementById('btn-show-tour');
    async function onReplayClick(event) {
        event.preventDefault();
        replayButton?.removeEventListener('click', onReplayClick);
        try {
            const api = await ensureTour();
            if (api && api.open) api.open();
        } catch (error) {
            replayButton?.addEventListener('click', onReplayClick);
            console.error('Guided Tour lazy load failed', error);
        }
    }
    replayButton?.addEventListener('click', onReplayClick);
})();

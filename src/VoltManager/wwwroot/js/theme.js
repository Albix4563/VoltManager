// Blocking head script: every native app/widget navigation includes the persisted mode.
(function () {
    const root = document.documentElement;
    const valid = mode => mode === 'light' || mode === 'dark';
    let revision = 0;
    function apply(mode) {
        const next = mode === 'light' ? 'light' : 'dark';
        root.dataset.appearanceMode = next;
        const select = document.getElementById?.('appearance-mode');
        if (select) select.value = next;
        return next;
    }
    function sync(mode) {
        apply(mode);
        if (window.location?.href && window.history) {
            const url = new URL(window.location.href);
            if (url.searchParams.get('appearanceMode') !== mode) {
                url.searchParams.set('appearanceMode', mode);
                window.history.replaceState(window.history.state, '', url);
            }
        }
    }
    function receive(state) {
        if (!valid(state?.appearanceMode)) return;
        revision++;
        sync(state.appearanceMode);
    }
    window.VoltTheme = {
        apply,
        get revision() { return revision; },
        // A slow initial getSettings response cannot overrule a newer pushed mode.
        snapshot(state) { if (!revision && valid(state?.appearanceMode)) sync(state.appearanceMode); },
        receive,
    };
    apply(new URLSearchParams(window.location?.search || '').get('appearanceMode'));
    // bridge.js dispatches host events as document events, even before settings load.
    document.addEventListener?.('themeChanged', event => receive(event.detail));
})();

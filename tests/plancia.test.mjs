import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
const asset = p => readFileSync(new URL('../src/VoltManager/wwwroot/'+p, import.meta.url), 'utf8');
test('the first paint is fixed by the native navigation mode, not legacy colors or fonts', () => {
    for (const [mode, expected] of [['light','light'],['dark','dark'],['red','dark'],['','dark']]) {
        const document = { documentElement: { dataset: {}, style: {} } };
        const window = { location: {search:'?appearanceMode='+mode}, __voltThemeState:{themeColor:'red'} };
        runInNewContext(asset('js/theme.js'), { document, window, URLSearchParams });
        assert.equal(document.documentElement.dataset.appearanceMode, expected);
        assert.equal(window.VoltTheme.apply('light'), 'light');
        assert.equal(window.VoltTheme.apply('dark'), 'dark');
    }
});
test('both documents share the blocking theme and minimum effects; display settings have a single two-mode selector', () => {
    for (const path of ['index.html','widgets.html']) {
        const html = asset(path);
        assert.match(html.split('</head>')[0], /js\/theme\.js/);
        assert.match(html, /data-anim="low"/);
        assert.doesNotMatch(html, /js\/(?:animation-level|font)\.js/);
    }
    const html = asset('index.html');
    assert.match(html, /id="appearance-mode"/);
    assert.doesNotMatch(html, /id="(?:font-select|font-specimen-preview|theme-custom-input|animation-level-select)"|data-welcome-theme=|data-widget-tint=/);
    const layout = asset('js/ui-reorganization.layout.js');
    assert.match(layout, /class="plancia-hero"/);
    for (const id of ['ov-status-plan','ov-plan-reason','ov-metric-cpu','ov-metric-gpu','ov-metric-ram','ov-metric-disk']) assert.ok(layout.includes(id), id);
});

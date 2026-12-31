import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const read = file => readFileSync(new URL('../src/VoltManager/' + file, import.meta.url), 'utf8');

test('daily save failures reach the tray dispatcher even during startup', () => {
    const host = read('Host/CompositionRoot.cs');
    const hookup = /ScheduledPowerActions\.DailyScheduleSaveFailed\s*\+=\s*\(\)\s*=>\s*Dispatcher\.BeginInvoke\(\(Action\)(\w+)\.Request\)/.exec(host);
    assert.ok(hookup, 'the scheduler must deliver its failure to the UI dispatcher');
    const start = host.indexOf('_applicationLifecycle.Start()');
    const window = host.indexOf('_mainWindow = new MainWindow');
    assert.ok(hookup.index < start && start < window);
    assert.ok(host.indexOf(hookup[1] + '.Attach(_mainWindow.NotifyDailyScheduleSaveFailed)', window) > window,
        'the deferred sink must attach to the ready tray window');
});

test('each supported language has a dedicated daily-save warning, not a missed-relative-timer message', () => {
    const messages = ['', '.it', '.es', '.zh-Hans'].map(suffix => {
        const resx = read('Localization/NativeStrings' + suffix + '.resx');
        const match = /<data name="Tray_DailyScheduleSaveFailed"[^>]*><value>([^<]+)<\/value>/.exec(resx);
        assert.ok(match, 'missing daily warning: ' + (suffix || '.en'));
        return match[1];
    });
    assert.equal(new Set(messages).size, messages.length);
    assert.match(read('Shell/MainWindow.TrayMenu.cs'), /"Tray_DailyScheduleSaveFailed"\)[^;]+realtime:\s*false/);
});

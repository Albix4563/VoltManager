import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const source = readFileSync(new URL('./VoltManager.WindowsHarness/TrayReadiness.js', import.meta.url), 'utf8');

function liveProbe() {
    const doc = Object.assign(new EventTarget(), { hidden: false });
    const handlers = {}, location = new URL('https://app.local/index.html');
    const page = { document: doc, location, Host: { on(name, fn) { handlers[name] = fn; } } };
    vm.runInNewContext(source, { window: page, ...page, Number, Date });
    return { doc, handlers, probe: page.__voltTrayEvidence };
}
const sample = t => ({timestampUtc: new Date(t).toISOString(), cpu: 11, ramPct: 20});

test('resident witness rejects another document token, stale samples and hidden work', () => {
    const { doc, handlers, probe } = liveProbe();
    assert.equal(probe.armResident('original'), true);
    const open = Date.now();
    handlers.automationStateChanged({masterEnabled: false});
    handlers.metrics(sample(open - 1000));
    assert.equal(probe.residentReady('original', open), false);
    handlers.metrics(sample(open));
    assert.equal(probe.residentReady('other', open), false);
    assert.equal(probe.residentReady('original', open), true);
    doc.hidden = true;
    doc.dispatchEvent(new Event('visibilitychange'));
    handlers.metrics(sample(open + 2000)); // sampled well after the hidden boundary, not a queued tail
    doc.hidden = false;
    assert.equal(probe.residentReady('original', open), false);
});

test('a suspended dashboard cannot drain hidden updates on resume and call them fresh', () => {
    const { handlers, probe } = liveProbe();
    const open = Date.now(), quietFrom = open - 12000, lastNativeBeforeOpen = open - 1000;
    for (const leaked of [false, true]) {
        assert.equal(probe.armResident('same'), true);
        handlers.automationStateChanged({masterEnabled: false});
        if (leaked) handlers.metrics(sample(open - 5000)); // delivered AFTER resume, sampled in the quiet interval
        handlers.metrics(sample(lastNativeBeforeOpen)); // the current native snapshot is legitimate on reveal
        handlers.metrics(sample(open));
        assert.equal(probe.residentReady('same', open, quietFrom, lastNativeBeforeOpen), !leaked);
    }
});

test('the skipped power timer notice can wait when Windows is already showing another balloon', () => {
    const tray = readFileSync(new URL('../src/VoltManager/Shell/MainWindow.TrayMenu.cs', import.meta.url), 'utf8');
    // NIF_REALTIME discards a balloon if Windows cannot show it immediately.
    assert.match(tray, /TrayIcon\.ShowNotification\("VoltManager",\s*_app\.Loc\.T\("Tray_RelativeScheduleDiscarded"\)[^;]*\brealtime:\s*false\b/);
});

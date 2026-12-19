"""Keep Awake boot and expiry race, on the real main page with an inert WebView2 boundary."""
import argparse
import re
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from dashboard import HERE, open_context, route, wait

# The normal fixture covers the whole native boundary. Delay getSettings by value so
# that its old 0-minute preference arrives after the route receives a live host event.
HOLD_BOOT = """
const basePowerFixture = window.createQaPowerFixture;
window.createQaPowerFixture = deps => {
    const initialReplies = [], committedNotifications = [], mutedCommands = new Set();
    let loading = true, delayEcho = false;
    const fixture = basePowerFixture({ ...deps,
        post(name, data) {
            if (delayEcho && name === 'keepAwakeChanged') committedNotifications.push(() => deps.post(name, data));
            else deps.post(name, data);
        },
        send(msg) {
            if (delayEcho && mutedCommands.has(msg.id)) committedNotifications.push(() => deps.send(msg));
            else deps.send(msg);
        }
    });
    return { ...fixture,
        handle(id, method, payload) {
            if (delayEcho && method === 'setKeepAwakeSafety') mutedCommands.add(id);
            if (!loading || method !== 'getSettings') return fixture.handle(id, method, payload);
            const result = { settings: structuredClone(deps.settings), startWithWindows: false };
            initialReplies.push(() => deps.send({ id, ok: true, result }));
            return true;
        },
        finishBoot() { loading = false; initialReplies.splice(0).forEach(send => send()); },
        holdCommittedSafetyEcho() { delayEcho = true; },
        releaseCommittedSafetyEcho() { delayEcho = false; committedNotifications.splice(0).forEach(send => send()); }

    };
};
"""


def run(browser, root, battery, screenshot=None):
    init = (HERE / 'power-host.js').read_text() + '\n' + HOLD_BOOT
    ctx, p, errors = open_context(browser, root, battery, 1100 if battery else 1000, 720 if battery else 620,
                                  lang='it', init=init)
    try:
        p.goto('https://app.local/index.html'); wait(p, 'window.VoltUiReorg?.ready && !window.__voltSettings')
        route(p, 'power-plans'); p.evaluate("qa.power.next('getKeepAwakeState','old-read')")
        route(p, 'power-plans', 'keep-awake'); wait(p, "qa.power.pending('getKeepAwakeState')")
        sheet = p.locator('#vm-keep-awake'); status = sheet.get_by_role('status')
        expect(status).to_have_text(re.compile(r'Verifica'))
        switch = sheet.get_by_role('switch', name='Impedisci la sospensione automatica')
        minutes = sheet.get_by_role('spinbutton', name='Durata massima')
        expect(switch).to_be_disabled()
        p.evaluate("qa.power.update('awake',{enabled:false, applied:true, automationRequested:true, maxMinutes:45, lastAutoDisableReason:'timeout', lastChangedUtc:'2026-03-10T12:05:00Z'})")
        expect(switch).not_to_be_checked(); expect(status).to_contain_text('profilo app'); expect(minutes).to_have_value('45')
        p.evaluate("qa.power.release('getKeepAwakeState'); qa.power.finishBoot()")
        wait(p, '!!window.__voltSettings'); expect(status).to_contain_text('profilo app')
        assert p.evaluate('__voltSettings.get().keepAwake') == dict(enabled=False, autoDisableOnBattery=True,
            maxMinutes=45, lastChangedUtc='2026-03-10T12:05:00Z')
        assert sheet.get_by_role('switch').count() == (2 if battery else 1)
        assert minutes.evaluate('e => e.min === "0" && e.max === "1440" && e.step === "1" && e.labels.length === 1')
        if screenshot: p.screenshot(path=str(screenshot))

        # Open via label, close via keyboard. Each physical action issues exactly one native command.
        sheet.locator('#keep-awake-toggle-title').click(); expect(switch).to_be_checked()
        switch.focus(); p.keyboard.press('Space'); expect(switch).not_to_be_checked()
        assert p.evaluate("qa.calls.filter(c=>c[0]==='setKeepAwake').map(c=>c[1].enabled)") == [True, False]
        if battery:
            guard = sheet.get_by_role('switch', name='Interrompi quando passi a batteria')
            guard.focus(); p.keyboard.press('Enter'); expect(guard).not_to_be_checked()
            assert p.evaluate("qa.power.state('awake').maxMinutes") == 45

        # 12:05 + 45 min in this UTC browser is 12:50, **not** now + the stale remaining sample.
        p.evaluate("qa.power.update('awake',{enabled:true, applied:true, automationRequested:false, maxMinutes:45, remainingSeconds:1200,lastChangedUtc:'2026-03-10T12:05:00Z', lastAutoDisableReason:'battery'})")
        expect(status).to_contain_text('12:50'); expect(status).not_to_contain_text('batteria')
        for data in [dict(remainingSeconds=None), dict(maxMinutes=0, remainingSeconds=1200),
                     dict(maxMinutes=45, remainingSeconds=1200, lastChangedUtc=None)]:
            p.evaluate("v=>qa.power.update('awake',v)",data); expect(status).not_to_contain_text('Scadenza')
        # A successful duration change can have persisted *before* WebView receives its reply.
        # Changing a real, unrelated preference in that window must not undo the committed 93.
        p.evaluate("qa.power.update('awake',{enabled:false, applied:false, maxMinutes:45}); qa.power.holdCommittedSafetyEcho()")
        minutes.fill('93'); minutes.press('Tab'); wait(p, "qa.power.state('awake').maxMinutes === 93")
        route(p, 'automations'); route(p, 'automations', 'rules')
        closed = p.locator('#vm-rules-sampling:not([open]) > summary')
        if closed.count(): closed.click()
        sample = p.locator('#cpu-sample-interval'); sample.fill('9'); sample.press('Tab')
        wait(p, "qa.power.state('settings').cpuAutomation.sampleIntervalSeconds===9")
        assert p.evaluate("qa.power.state('awake').maxMinutes") == 93, 'generic write undid an accepted change'
        p.evaluate('qa.power.releaseCommittedSafetyEcho()'); route(p, 'power-plans'); route(p, 'power-plans', 'keep-awake')
        expect(minutes).to_have_value('93'); assert p.evaluate('__voltSettings.get().keepAwake.maxMinutes') == 93
        assert p.evaluate("qa.calls.filter(c=>c[0]==='saveSettings').length") == 1, 'a dedicated setter must not duplicate saves'
        assert not p.evaluate('qa.csp'), p.evaluate('qa.csp')
        assert not errors, errors
    finally:
        ctx.close()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root', type=Path, default=HERE.parents[1] / 'src/VoltManager/wwwroot')
    parser.add_argument('--chromium', help='Optional path to a Chromium executable')
    parser.add_argument('--shots', type=Path, help='Optional destination for two inspection screenshots')
    args = parser.parse_args()
    if args.shots: args.shots.mkdir(parents=True, exist_ok=True)
    with sync_playwright() as pw, pw.chromium.launch(executable_path=args.chromium) as browser:
        for battery in (True, False):
            profile = 'laptop' if battery else 'desktop'
            run(browser,args.root.resolve(),battery,args.shots / f'keep-awake-{profile}.png' if args.shots else None)
            print('PASS:', browser.version, profile, 'boot, snapshots, expiry, keyboard/label, accepted native write + concurrent CPU save')

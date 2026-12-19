"""Actual pointer/keyboard input on Volt's shipped main-window assets; no Windows operations."""
import argparse
import json
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from dashboard import open_context, wait, identical_metric_events


# Seek only the brief feedback just started by the app. Reading rendered transforms
# here catches a moving container, wrong sign, or a marker painted at its old top.
PROBE = """() => {
    const live = [...document.getAnimations()].filter(a => a.constructor === Animation);
    return live.map(a => {
        const e = a.effect.target, pseudo = a.effect.pseudoElement || null;
        const id = e.id || e.className, t = a.effect.getTiming().duration;
        a.pause();
        const sample = time => {
            a.currentTime = time;
            const s = getComputedStyle(e, pseudo), m = new DOMMatrix(s.transform);
            const r = e.getBoundingClientRect();
            return {y: m.m42, scale: m.a, alpha: +s.opacity, top: r.top, x: s.translate};
        };
        return {id, pseudo, view: e.closest('[data-vm-view]')?.dataset.vmView || null,
                tag: e.tagName, t, start: sample(0), mid: sample(t/2), end: sample(t-0.01)};
    });
}"""
ACTIVE = "() => document.getAnimations().filter(a => a.constructor === Animation).length"
FINISH = "() => document.getAnimations().filter(a => a.constructor === Animation).forEach(a => a.finish())"
ROUTES = ('overview', 'monitoring', 'power-plans', 'automations', 'system-tools', 'widgets', 'settings')


def nav(page, name, keyboard=False):
    link = page.locator(f'#nav-list .nav-item[data-view="{name}"]')
    if keyboard:
        link.focus()
        page.keyboard.press('Enter')
    else:
        link.click()
    expect(link).to_be_focused()
    view = page.locator(f'.vm-reorg-view[data-vm-view="{name}"]')
    assert view.get_attribute('aria-hidden') == 'false' and view.is_visible()
    assert page.evaluate('VoltUiReorg.state.view') == name and page.url.endswith('#' + name)
    return link


def rendered_route(page, name, short=False, heading=True, keyboard=False):
    old_top = page.locator('#nav-indicator').evaluate('e => parseFloat(e.style.top)')
    link = nav(page, name, keyboard)
    animation = page.evaluate(PROBE)
    bars = [v for v in animation if v['id'] == 'nav-indicator']
    heads = [v for v in animation if v['view'] == name and v['id'] == 'vm-ui-group']
    assert len(bars) == 1, (name, 'user route needs one animated marker', animation)
    assert len(heads) == int(heading) and len(animation) == 1 + int(heading), (name, animation)
    bar = bars[0]
    link_top, logical_top, height, real_height = link.evaluate("""e => {
        const i = document.querySelector('#nav-indicator'), r = e.getBoundingClientRect();
        return [r.top,parseFloat(i.style.top),parseFloat(i.style.height),r.height];
    }""")
    distance = old_top - logical_top
    travel = bar['start']['y']
    assert abs(height - real_height) < .02 and abs(bar['end']['top'] - link_top) < .05
    assert 0 < abs(bar['mid']['y']) < abs(travel) and travel * distance > 0
    if short:
        assert abs(travel - distance) < .1 and 150 <= bar['t'] <= 180, (distance, bar)
    if abs(distance) > 104:
        assert 0 < abs(travel) <= 12.01 and 130 <= bar['t'] <= 155, (distance, bar)
    if heading:
        h = heads[0]
        assert h['tag'] == 'DIV' and 135 <= h['t'] <= 160
        assert .90 <= h['start']['alpha'] < h['mid']['alpha'] < 1 and 0 < h['mid']['y'] < h['start']['y'] <= 5.01, h
    page.evaluate(FINISH)
    return {'route': name, 'distancePx':distance, 'travelPx':travel, 'markerMs':bar['t'],
            'markerMidPx':bar['mid']['y'], 'headingMs':heads[0]['t'] if heads else None}


def local_controls(page):
    toggle = page.locator('#btn-sidebar-toggle')
    toggle.click()
    assert toggle.get_attribute('aria-expanded') == 'false'
    assert page.locator('#side-nav').evaluate('n=>n.getBoundingClientRect().width') == 64
    glyphs = page.evaluate(PROBE)
    assert len(glyphs) == 2 and all('side-nav__toggle-glyph' in v['id'] and
        0 < v['mid']['alpha'] < 1 and 95 <= v['t'] <= 125 for v in glyphs), glyphs
    # Another real activation replaces the old animations, never queues another collapse.
    page.keyboard.press('Space')
    assert toggle.get_attribute('aria-expanded') == 'true' and len(page.evaluate(PROBE)) == 2
    page.evaluate(FINISH)
    page.evaluate("document.getElementById('btn-sidebar-toggle').click()")
    assert page.evaluate(ACTIVE) == 0
    page.evaluate("document.getElementById('btn-sidebar-toggle').click()")

    button = page.locator('[data-vm-action="keep-awake"]')
    icon = button.locator('.material-symbols-outlined')
    button.hover()
    resting = button.evaluate("e=>getComputedStyle(e).backgroundColor")
    page.mouse.down()
    assert button.evaluate("e=>e.matches(':active')") and button.evaluate("e=>getComputedStyle(e).backgroundColor") != resting
    assert icon.evaluate("e=>new DOMMatrix(getComputedStyle(e).transform).m42") > 0
    page.mouse.up()
    release = page.evaluate(PROBE)
    assert len(release) == 1 and 'material-symbols-outlined' in release[0]['id'] and release[0]['mid']['y'] > 0, release
    page.evaluate(FINISH)
    button.focus()
    page.keyboard.down('Space')
    assert button.evaluate("e=>e.matches(':active')")
    page.keyboard.up('Space')
    assert len(page.evaluate(PROBE)) == 1
    page.evaluate(FINISH)
    # A host-selected active chip (or a scripted click) cannot suggest a physical press.
    button.evaluate("e=>{ e.classList.toggle('active'); e.click(); }")
    assert page.evaluate(ACTIVE) == 0 and icon.evaluate("e=>getComputedStyle(e).transform") == 'none'


def rule_feedback(page):
    page.evaluate("VoltUiReorg.activateView('automations',true)")
    control = page.locator('#rule-saver-toggle')
    track = page.locator('label[for=rule-saver-toggle]')
    track_box = track.bounding_box()
    for keyboard in (False, True):
        was_on = control.is_checked()
        if keyboard:
            control.focus()
            page.keyboard.press('Space')
        else:
            control.click()
        assert control.is_checked() != was_on
        cue = page.evaluate(PROBE)
        assert len(cue) == 1 and cue[0]['pseudo'] == '::after' and cue[0]['tag'] == 'LABEL', cue
        assert cue[0]['view'] == 'automations' and 100 <= cue[0]['t'] <= 120
        # The track is fixed; its thumb alone returns to the new checked geometry.
        x = lambda key: float(cue[0][key]['x'].removesuffix('px'))
        assert 0 < abs(x('mid')) < abs(x('start')) and (x('start') > 0) == was_on, cue
        assert track.bounding_box() == track_box and track.evaluate("e=>getComputedStyle(e).transform") == 'none'
        page.evaluate(FINISH)
    for el in (control, track):
        el.evaluate('e=>e.click()')
        assert page.evaluate(ACTIVE) == 0
    page.evaluate("VoltUiReorg.activateView('overview',true)")


def actual_frames(page):
    page.evaluate("""() => {
        window.actualFrames = new Promise(done => {
            document.addEventListener('voltuiviewchanged', () => {
                const marker = document.getElementById('nav-indicator');
                const heading = document.querySelector('[data-vm-view=overview] .vm-view-heading > .vm-ui-group');
                const samples = [];
                function sample(stamp) {
                    const y = new DOMMatrix(getComputedStyle(marker).transform).m42;
                    const opacity = +getComputedStyle(heading).opacity;
                    samples.push({stamp,y,opacity});
                    if (samples.length < 24 && marker.getAnimations().length) requestAnimationFrame(sample);
                    else done(samples);
                }
                requestAnimationFrame(sample);
            }, {once:true});
        });
    }""")
    nav(page,'overview')
    seq = page.evaluate('actualFrames')
    assert any(0 < abs(f['y']) < 54 and .92 < f['opacity'] < 1 for f in seq), seq
    assert seq[-1]['y'] == 0 and seq[-1]['opacity'] == 1, seq
    return {'samples':len(seq), 'elapsedMs':round(seq[-1]['stamp'] - seq[0]['stamp'],1)}


def hardware_levels(page):
    results = {}
    for value, ram, cores in [('low',4,2),('medium',8,4),('high',32,8)]:
        page.evaluate("""([level,ramTotalGb,logicalCores]) => {
            document.dispatchEvent(new CustomEvent('systeminfoloaded', {detail:{ramTotalGb,logicalCores,hasBattery:false}}));
            document.dispatchEvent(new CustomEvent('animationlevelchange', {detail:{level}}));
            VoltUiReorg.activateView('overview',true);
        }""", [value,ram,cores])
        assert page.locator('html').get_attribute('data-anim') == value
        results[value] = rendered_route(page,'monitoring',short=True,keyboard=True)['markerMs']
    page.evaluate("VoltUiReorg.activateView('overview',true)")
    return results


def unavailable_motion(page):
    # This optional enhancement must not veto an actual route or host operation
    # when an embedded engine exposes animate() but rejects an effect.
    page.evaluate("""() => {
        Element.prototype.animate = () => { throw new DOMException('Effect unavailable','NotSupportedError'); };
        window.routeObserved = null;
        document.addEventListener('voltuiviewchanged', e => { window.routeObserved = e.detail.view; }, {once:true});
    }""")
    nav(page,'monitoring')
    assert page.evaluate('routeObserved') == 'monitoring', 'failed decoration must not interrupt lifecycle'
    nav(page,'overview')
    before = page.evaluate("qa.calls.filter(c=>c[0]==='setKeepAwake').length")
    page.locator('[data-vm-action="keep-awake"]').click()
    wait(page, "n=>qa.calls.filter(c=>c[0]==='setKeepAwake').length===n+1",arg=before)


def gates(page):
    # A driver click generates a trusted browser event. Scripted clicks, API routes,
    # same-target navigation, and fresh boot are deliberately different cases.
    page.evaluate("VoltUiReorg.activateView('monitoring', true)")
    assert page.evaluate(ACTIVE) == 0
    page.evaluate("document.querySelector('#nav-list a[data-view=overview]').click()")
    assert page.evaluate(ACTIVE) == 0
    nav(page, 'overview')
    assert page.evaluate(ACTIVE) == 0
    nav(page, 'monitoring'); assert len(page.evaluate(PROBE)) == 2
    nav(page, 'monitoring'); assert page.evaluate(ACTIVE) == 0
    nav(page, 'power-plans'); assert len(page.evaluate(PROBE)) == 2
    nav(page, 'monitoring')
    live = page.evaluate(PROBE)
    assert len(live) == 2 and {a['view'] for a in live} == {'monitoring',None}, live
    for gate, reopen in [('qa.profile(false)', 'qa.profile(true)'), ('qa.visibility(true)', 'qa.visibility(false)')]:
        nav(page, 'overview'); assert len(page.evaluate(PROBE)) == 2
        page.evaluate(gate)
        assert page.evaluate(ACTIVE) == 0
        nav(page, 'monitoring')
        assert page.evaluate(ACTIVE) == 0
        page.evaluate(reopen)
        assert page.evaluate(ACTIVE) == 0
    nav(page, 'overview')
    assert len(page.evaluate(PROBE)) == 2
    page.emulate_media(reduced_motion='reduce')
    wait(page, 'document.getAnimations().filter(a=>a.constructor===Animation).length===0')
    nav(page, 'monitoring', True)
    assert page.evaluate(ACTIVE) == 0
    page.emulate_media(reduced_motion='no-preference')
    wait(page, "!matchMedia('(prefers-reduced-motion: reduce)').matches")
    assert page.evaluate(ACTIVE) == 0
    nav(page, 'overview')
    assert len(page.evaluate(PROBE)) == 2
    page.set_viewport_size({'width':830, 'height':700})
    wait(page, 'document.getAnimations().filter(a=>a.constructor===Animation).length===0')
    assert not page.locator('#btn-sidebar-toggle').is_visible()
    return rendered_route(page, 'monitoring', short=True, keyboard=True)


def run(browser, wwwroot):
    # Give the native stub exactly the editable rule records promised by the host;
    # all DOM updates, input events and application saves stay real.
    rule_seed = """window.createQaPowerFixture = ({settings}) => {
        settings.rules = ['saver','balanced','performance'].map((id,i) =>
            ({id, enabled:true, thresholdPct:i===2?50:10, durationMinutes:1}));
    };"""
    ctx, page, errors = open_context(browser, wwwroot, False, 1100, 760, init=rule_seed)
    # Slow only the animation timeline for deterministic sampling even on busy CI;
    # all durations reported above are real declared ms, not driver wall time.
    cdp = ctx.new_cdp_session(page)
    cdp.send('Animation.enable')
    cdp.send('Animation.setPlaybackRate', {'playbackRate':.2})
    try:
        page.goto('https://app.local/index.html')
        wait(page, 'window.__voltUiReorganizationLoaded && !!window.__voltSettings')
        page.evaluate('document.fonts.ready')
        assert page.evaluate(ACTIVE) == 0
        samples = []
        for i,name in enumerate((*ROUTES[1:],ROUTES[0])):
            samples.append(rendered_route(page, name, short=i == 0, heading=name != 'widgets', keyboard=i % 2 == 1))
        page.evaluate("VoltUiReorg.activateSubview('settings', 'updates')")
        samples.append(rendered_route(page,'settings',heading=False))
        rendered_route(page,'overview')
        local_controls(page)
        rule_feedback(page)
        levels = hardware_levels(page)
        compact = gates(page)
        # No probe-driven animation, frame, or timer is running during this comparison.
        cdp.send('Animation.setPlaybackRate', {'playbackRate':1})
        actual = actual_frames(page)
        watchdog, idle = identical_metric_events(page)
        assert idle['frames'] == 0 and idle['statusScans'] == 0 and page.evaluate(ACTIVE) == 0, idle
        unavailable_motion(page)
        assert not errors, errors
    finally:
        ctx.close()

    # With the optional shell loader unavailable, native bridge + legacy routes still work statically.
    ctx, page, errors = open_context(browser, wwwroot, False, 1100, 760)
    try:
        page.route('**/js/bootstrap-loader.js*', lambda r:r.fulfill(body='/* legacy test */',content_type='application/javascript'))
        page.goto('https://app.local/index.html')
        for name in ('power','system','settings','home'):
            link = page.locator(f'#nav-list a[data-view="{name}"]')
            link.focus(); page.keyboard.press('Enter')
            expect(page.locator('#view-' + name)).to_be_visible()
            assert page.evaluate(ACTIVE) == 0
        assert not errors, errors
    finally:
        ctx.close()
    return dict(browser=browser.version, routes=samples, compact=compact, normalSpeed=actual, hardwareMs=levels, watchdog=watchdog, idle=idle)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root', type=Path, default=Path(__file__).resolve().parents[2] / 'src/VoltManager/wwwroot')
    parser.add_argument('--chromium', help='Path to Chromium; defaults to Playwright installation')
    args = parser.parse_args()
    with sync_playwright() as pw, pw.chromium.launch(executable_path=args.chromium) as browser:
        print(json.dumps(run(browser,args.root.resolve()),indent=2))

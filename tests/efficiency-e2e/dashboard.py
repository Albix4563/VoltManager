"""Chromium functional/lifecycle replay of real wwwroot assets. Needs Python Playwright, not a live native host."""
import argparse
import hashlib
import json
import mimetypes
import time
from datetime import datetime, timezone
from pathlib import Path
from urllib.parse import urlsplit
from playwright.sync_api import expect, sync_playwright

HERE = Path(__file__).resolve().parent
ROUTES = {'overview': [], 'monitoring': ['hardware', 'processes', 'battery'],
          'power-plans': ['active', 'source', 'keep-awake', 'advanced'],
          'automations': ['rules', 'profiles', 'gaming', 'scheduled'],
          'system-tools': ['storage', 'startup', 'memory'], 'widgets': ['widget', 'appearance', 'launcher'],
          'settings': ['general', 'appearance', 'maintenance', 'updates']}
WIDGETS = ['clock', 'calendar', 'usage', 'power', 'plans', 'launcher', 'apps', 'actions', 'brightness', 'processes', 'memory']


def wait(page, expression, arg=None, timeout=4000):
    # Poll from the driver, not via a string eval in the page: the real app disallows unsafe-eval.
    deadline = time.monotonic() + timeout / 1000
    while time.monotonic() < deadline:
        if page.evaluate(expression, arg) if arg is not None else page.evaluate(expression):
            return
        page.wait_for_timeout(40)
    raise AssertionError('Condition not reached: ' + expression)


def open_context(browser, root, battery, width, height, *, lang='en', init='', timezone_id='UTC'):
    context = browser.new_context(viewport={'width': width, 'height': height}, locale='en-US', timezone_id=timezone_id)
    options = {'battery': battery, 'lang': lang, 'animation': 'high'}
    context.add_init_script(init + '\n(' + (HERE / 'host.js').read_text() + ')(' + json.dumps(options) + ')')
    errors = []

    def serve(route):
        url = urlsplit(route.request.url)
        path = (root / url.path.lstrip('/')).resolve()
        if url.scheme != 'https' or url.hostname != 'app.local' or root not in path.parents or not path.is_file():
            errors.append('unexpected request: ' + route.request.url)
            return route.abort()
        route.fulfill(body=path.read_bytes(), headers={'Permissions-Policy': 'unload=(self)'}, content_type=mimetypes.guess_type(str(path))[0] or 'application/octet-stream')

    context.route('**/*', serve)
    page = context.new_page()
    page.set_default_timeout(4000)
    page.on('pageerror', lambda e: errors.append(str(e)))
    page.on('console', lambda m: errors.append(m.text) if m.type == 'error' else None)
    return context, page, errors


def route(page, name, tab=None):
    if tab is None:
        page.locator(f'#nav-list a[data-view="{name}"]').click()
        expect(page.locator(f'.vm-reorg-view[data-vm-view="{name}"]')).to_be_visible()
    else:
        button = page.locator(f'#vm-tab-{name}-{tab}')
        button.focus()
        page.keyboard.press('Enter')
        expect(button).to_have_attribute('aria-selected', 'true')
        expect(page.locator(f'#vm-panel-{name}-{tab}')).to_be_visible()


def delta(before, after):
    return {key: after[key] - before[key] for key in ('readings','frames','ticks','scans','statusScans','statusTimerTicks')}


def identical_metric_events(page):
    page.evaluate('qa.metric(23)')
    expect(page.locator('#ov-metric-cpu')).to_have_text('23%')
    # The independent five-second status watchdog queues a real RAF even without any metrics.
    # Observe it unsuppressed, then start a separate measurement after its projected frame.
    prior = page.evaluate('qa.counts().statusTimerTicks')
    wait(page, 'n => qa.counts().statusTimerTicks > n', arg=prior, timeout=9000)
    page.evaluate('() => new Promise(ok => requestAnimationFrame(() => requestAnimationFrame(ok)))')
    settled = page.evaluate('qa.counts()')
    control = {'statusTimerTicks': settled['statusTimerTicks'] - prior,
               'statusScansAfterTick': settled['statusScans'] - settled['statusScansAtTick']}
    assert control['statusTimerTicks'] == 1, ('missed watchdog boundary', control)
    before, after = page.evaluate("""async () => {
        const start = qa.counts();
        for (let i = 0; i < 5; i++) {
            qa.metric(23);
            await new Promise(ok => setTimeout(ok, 50));
        }
        return [start, qa.counts()];
    }""")
    sample = delta(before, after)
    assert before['statusTimerTicks'] == settled['statusTimerTicks'] and sample['statusTimerTicks'] == 0, ('watchdog crossed metric measurement', control, sample)
    return control, sample


def hover(page, locator):
    locator.scroll_into_view_if_needed()
    page.mouse.move(2, 2)
    page.wait_for_timeout(350)
    def inspect():
        return locator.evaluate("""e=>{ const r=e.getBoundingClientRect();
         return {rect:[r.x,r.y,r.width,r.height], hovered:e.matches(':hover'),
         paint:[null,'::before','::after'].map(p=>{const s=getComputedStyle(e,p);
           return [s.backgroundColor,s.borderColor,s.color,s.opacity,s.boxShadow,s.backgroundImage]})}; }""")
    before = inspect()
    x, y, w, h = before['rect']
    page.mouse.move(x+w/2, y+h/2)
    page.wait_for_timeout(350)
    after = inspect()
    assert not before['hovered'] and after['hovered']
    page.mouse.move(2, 2)
    return {'paintChanged':before['paint'] != after['paint'],
            'maxBoxDeltaPx':round(max(abs(a-b) for a,b in zip(before['rect'],after['rect'])), 3)}


def hardware_readout_hover(page, panel, observe_only):
    """Moving from a card edge onto a readout must not resize or displace its contents."""
    snapshot = """async e => {
        await Promise.allSettled(e.getAnimations({subtree:true})
            .filter(a => a instanceof CSSTransition).map(a => a.finished));
        const parts = {card:e, icon:e.querySelector('.material-symbols-outlined')};
        const svg = e.querySelector('#cpu-ring, #gpu-ring')?.ownerSVGElement;
        if (svg) parts.ring = svg;
        return Object.fromEntries(Object.entries(parts).map(([key, el]) => {
            const r = el.getBoundingClientRect();
            // The ring is the SVG itself; its percentage overlay receives the pointer at its center.
            const hitTarget = key === 'ring' ? el.parentElement : el;
            return [key, {box:[r.x,r.y,r.width,r.height], hovered:hitTarget.matches(':hover')}];
        }));
    }"""
    results, drift = {}, []
    for motion in ('no-preference', 'reduce'):
        page.emulate_media(reduced_motion=motion)
        assert page.evaluate("matchMedia('(prefers-reduced-motion: reduce)').matches") == (motion == 'reduce')
        results[motion] = {}
        for metric in ('cpu', 'gpu', 'ram', 'disk'):
            card = panel.locator(f'.glass-card:has(#{metric}-pct)')
            page.mouse.move(2, 2)
            card.scroll_into_view_if_needed()
            page.evaluate('document.fonts.ready')
            rest = card.evaluate(snapshot)
            parts = ('icon', 'ring') if metric in ('cpu', 'gpu') else ('icon',)
            assert not rest['card']['hovered']
            x, y, _, h = rest['card']['box']
            targets = [('cardEdge', x + 5, y + h/2)]
            summary = results[motion][metric] = {}
            for part in parts:
                x, y, w, h = rest[part]['box']
                assert w > 0 and h > 0, (metric, part, rest)
                targets.append((part, x + w/2, y + h/2))
                summary[part] = {'restSizePx':[w,h], 'maxBoxDeltaPx':0}
            for target, x, y in targets:
                page.mouse.move(x, y)
                state = card.evaluate(snapshot)
                assert state['card']['hovered'] and all(state[p]['hovered'] == (p == target) for p in parts), (metric, target, state)
                for part in parts:
                    old, new = rest[part]['box'], state[part]['box']
                    delta = max(abs(a - b) for a, b in zip(old, new))
                    summary[part]['maxBoxDeltaPx'] = max(summary[part]['maxBoxDeltaPx'], delta)
                    if delta:
                        drift.append((motion, metric, target, part, old, new))
    page.mouse.move(2, 2)
    page.emulate_media(reduced_motion='no-preference')
    assert observe_only or not drift, drift
    return results


def dashboard(browser, root, battery, observe_only):
    context, page, errors = open_context(browser, root, battery, 1366 if battery else 1000, 768 if battery else 620)
    result = {'views': [], 'panels': [], 'controls': {}}
    try:
        page.goto('https://app.local/index.html')
        wait(page, 'window.VoltUiReorg?.ready && !!window.__voltSettings')
        expect(page.locator('html')).to_have_attribute('data-vm-has-battery', str(battery).lower())
        assert page.locator('#nav-list a[data-view]:visible').evaluate_all('(els)=>els.map(x=>x.dataset.view)') == list(ROUTES)
        result['sidebarHover'] = hover(page, page.locator('#nav-list a[data-view=monitoring]'))
        assert result['sidebarHover']['paintChanged'], result['sidebarHover']
        if not observe_only:
            assert result['sidebarHover']['maxBoxDeltaPx'] < 0.6, result['sidebarHover']
        page.locator('#nav-list a[data-view=overview]').focus()
        page.keyboard.press('Tab')
        focus = page.locator('#nav-list a[data-view=monitoring]')
        expect(focus).to_be_focused()
        assert focus.evaluate("""e=>{const s=getComputedStyle(e); return e.matches(':focus-visible') &&
          ((s.outlineStyle!=='none' && parseFloat(s.outlineWidth)>0) || s.boxShadow!=='none')}""")
        for name, tabs in ROUTES.items():
            route(page, name)
            result['views'].append(name)
            visible_tabs = [t for t in tabs if battery or t != 'battery']
            actual = page.locator(f'[data-vm-subnav-group="{name}"]:visible').evaluate_all('(els)=>els.map(x=>x.dataset.vmSubnavTarget)')
            assert visible_tabs == actual, (name, visible_tabs, actual)
            for tab in visible_tabs:
                route(page, name, tab)
                panel = page.locator(f'#vm-panel-{name}-{tab}')
                result['panels'].append(f'{name}/{tab}')
                result['controls'][f'{name}/{tab}'] = panel.locator('button:visible,input:visible,select:visible,summary:visible').count()
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth'), (name, tab, 'horizontal overflow')
                if tab == 'hardware':
                    result['hardwareHover'] = hover(page, panel.locator('.fx-metric').first)
                    if not observe_only:
                        assert result['hardwareHover']['maxBoxDeltaPx'] < 0.6, result['hardwareHover']
                    result['hardwareReadoutHover'] = hardware_readout_hover(page, panel, observe_only)
                elif tab == 'storage':
                    expect(page.locator('#storage-analyze')).to_be_enabled()
                    page.locator('#storage-analyze').click()
                    expect(page.locator('#storage-entries')).to_contain_text('Test folder')
                elif name == 'widgets' and tab == 'appearance':
                    preview = page.locator('#widget-appearance-preview')
                    for material in ('acrylic', 'transparent', 'solid'):
                        choice = page.locator(f'[data-widget-material="{material}"]')
                        choice.click()
                        expect(preview).to_have_attribute('data-material', material)
                        expect(choice).to_have_attribute('aria-checked', 'true')
                        # The 516 turns off all backdrop filters briefly while its main region scrolls.
                        # Compare the selected resting material, not the instant Playwright scrolled the button into view.
                        wait(page, "document.documentElement.dataset.scrolling !== 'true'")
                        result.setdefault('previewStyles', {})[material] = preview.evaluate('e=>[getComputedStyle(e).backdropFilter,getComputedStyle(e).backgroundImage]')
                elif tab == 'widget':
                    expect(page.locator('[data-widget-toggle]')).to_have_count(len(WIDGETS))
                elif tab == 'updates':
                    select = page.locator('#update-channel-select')
                    old = select.input_value()
                    select.select_option('preview')
                    expect(page.locator('#channel-warn-confirm')).to_be_visible()
                    page.keyboard.press('Escape')
                    expect(page.locator('#channel-warn-overlay')).to_be_hidden()
                    expect(select).to_have_value(old)

        # Rapid pointer input must land at the last destination; the outgoing panel cannot regain ownership.
        for name in ('monitoring', 'settings', 'power-plans', 'system-tools', 'overview'):
            page.locator(f'#nav-list a[data-view="{name}"]').dispatch_event('click')
        expect(page.locator('.vm-reorg-view:visible')).to_have_count(1)
        expect(page.locator('#view-overview')).to_be_visible()
        control, sample = identical_metric_events(page)
        result['independentStatusWatchdog'] = control
        result['identicalMetricEvents'] = sample
        if not observe_only:
            assert sample['statusScans'] == 0 and sample['frames'] == 0, ('identical metric scans/frames', sample)
        route(page, 'system-tools')
        route(page, 'system-tools', 'memory')
        ram_value = page.locator('#ram-val-inuse')
        expect(ram_value).to_be_visible()
        expect(ram_value).to_have_text('12.0 GB', use_inner_text=True)
        result['initialText'] = ram_value.inner_text()
        expect(page.locator('#ram-total-val')).to_have_text('32.0 GB')
        # No document.hidden or actual OS freeze yet: a host-only hidden event must stop work itself.
        page.evaluate('qa.profile(false); qa.setUsed(17)')
        before = page.evaluate('qa.counts()')
        page.wait_for_timeout(5150)
        result['hostHidden5s'] = delta(before, page.evaluate('qa.counts()'))
        result['hiddenText'] = ram_value.inner_text()
        # Browser suspend/resume and native profile notifications in different orders.
        page.evaluate('qa.visibility(true)')
        page.evaluate('qa.setUsed(19); qa.profile(true)')
        page.evaluate('qa.visibility(false)')
        expect(ram_value).to_be_visible()
        expect(ram_value).to_have_text('19.0 GB', use_inner_text=True, timeout=6500 if observe_only else 1800)
        result['restoredText'] = ram_value.inner_text()
        if not observe_only:
            assert result['hostHidden5s']['readings'] == 0 and result['hiddenText'] == '12.0 GB', result
            # The next active polling response is held, then delivered *after* leaving and returning.
            # It must not be able to replace a fresh post-restore value.
            page.evaluate('qa.setUsed(21);qa.hold(true)')
            seen = page.evaluate('qa.counts().readings')
            wait(page, 'n=>qa.counts().readings>n', arg=seen, timeout=7000)
            route(page, 'overview')
            page.evaluate('qa.setUsed(8);qa.hold(false)')
            route(page, 'system-tools')
            expect(ram_value).to_have_text('8.0 GB', timeout=1800)
            page.evaluate('qa.release()')
            page.wait_for_timeout(100)
            expect(ram_value).to_have_text('8.0 GB', timeout=300)
        assert not page.evaluate('qa.csp'), page.evaluate('qa.csp')
        assert not errors, errors
    finally:
        context.close()
    return result


# Includes geometry and effective styles of the real shell/controls, not just filenames or element count.
WIDGET_SIGNATURE = """()=>Array.from(document.querySelectorAll('.desktop-widget,.widget-header,.widget-body,.widget-title,button,input,select,[role=radio]')).map(e=>{
 const g=e.getBoundingClientRect(), c=getComputedStyle(e);
 return [e.tagName,e.id,e.dataset.plan||'',e.getAttribute('aria-label'),g.x,g.y,g.width,g.height,c.color,c.backgroundColor,
 c.backgroundImage,c.backdropFilter,c.fontFamily,c.fontSize,c.borderRadius,c.borderColor,c.boxShadow,c.opacity,
 c.transitionProperty,c.transitionDuration,c.animationName,c.animationDuration,c.transform];
})"""


def widget_matrix(browser, root, frame_dir=None):
    context, page, errors = open_context(browser, root, True, 380, 250)
    page.clock.set_fixed_time(datetime(2026, 12, 16, 13, 30, tzinfo=timezone.utc))
    signatures = {}
    if frame_dir:
        frame_dir.mkdir(parents=True, exist_ok=True)
    try:
        for kind in WIDGETS:
            for size, base, material in (('mini',(250,120),'transparent'),('medium',(340,230),'acrylic'),('large',(410,340),'solid')):
                for orientation in (['horizontal','vertical'] if kind in ('launcher','apps') else ['horizontal']):
                    w, h = base if orientation == 'horizontal' else base[::-1]
                    page.set_viewport_size({'width': w, 'height': h})
                    page.goto(f'https://app.local/widgets.html?w={kind}&s={size}&o={orientation}')
                    wait(page, "document.querySelector('.desktop-widget') && qa.calls.some(x=>x[0]==='getSettings')")
                    card = page.locator('.desktop-widget')
                    expect(card).to_have_attribute('data-widget-type', kind)
                    page.evaluate("m=>qa.post('widgetAppearanceChanged',{material:m,tint:'ember',gradient:'diagonal',intensity:70})", material)
                    expect(card).to_have_attribute('data-material', material)
                    page.evaluate("qa.metric(36); document.fonts.ready")
                    key = f'{kind}/{size}/{orientation}'
                    # A resting widget, not the mouse location inherited from the preceding window.
                    page.mouse.move(0, 0)
                    if kind == 'usage':
                        expect(page.locator('#usage-cpu')).to_have_text('36%')
                        expect(page.locator('#usage-ram')).to_have_text('42%')
                        wait(page, """[...document.querySelectorAll('.widget-bar span')].every(e=>
                            Math.abs(e.getBoundingClientRect().width - e.parentElement.clientWidth * parseFloat(e.style.width)/100)<0.6)""")
                    wait(page, "document.getAnimations().every(a => a.playState !== 'running')")
                    # Require multiple equal paints across frames; a transient cannot become the reference image.
                    previous = None
                    stable = 0
                    for _ in range(12):
                        png = page.screenshot(animations='disabled', caret='hide')
                        stable = stable + 1 if png == previous else 0
                        if stable == 2:
                            break
                        previous = png
                        page.wait_for_timeout(70)
                    assert stable == 2, (key, 'pixels did not settle')
                    if frame_dir:
                        (frame_dir / (key.replace('/', '-') + '.png')).write_bytes(png)
                    signatures[key] = {
                        'computed': hashlib.sha256(json.dumps(page.evaluate(WIDGET_SIGNATURE),ensure_ascii=False).encode()).hexdigest(),
                        'pixels': hashlib.sha256(png).hexdigest()
                    }
                    if size == 'medium':
                        pin = page.locator('#widget-pin')
                        pin.focus()
                        page.keyboard.press('Enter')
                        expect(pin).to_have_attribute('data-on','true')
                        page.locator('#widget-drag .widget-title').dispatch_event('pointerdown')
                        if kind in ('launcher','apps'):
                            page.locator('#widget-resize').dispatch_event('pointerdown')
                        if kind == 'usage':
                            expect(page.locator('#usage-cpu')).to_have_text('36%')
                        elif kind == 'memory':
                            expect(page.locator('#memory-detail')).to_contain_text('12 GB')
                        elif kind == 'processes':
                            expect(page.locator('#proc-list')).to_contain_text('Fixture process')
                        elif kind == 'plans':
                            page.locator('.plan-option').last.click()
                            page.locator('[data-hours="1"]').click()
                            wait(page, "qa.calls.some(x=>x[0]==='setManualOverride')")
                        methods = page.evaluate('qa.calls.map(x=>x[0])')
                        assert 'setWidgetTopmost' in methods and 'beginWidgetDrag' in methods, key
                        assert kind not in ('launcher','apps') or 'beginWidgetResize' in methods, key
                    assert not page.evaluate('qa.csp'), (key,page.evaluate('qa.csp'))
        assert not errors, errors
    finally:
        context.close()
    return signatures


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root', type=Path, default=HERE.parents[1] / 'src/VoltManager/wwwroot')
    parser.add_argument('--chromium', help='Optional path to a Chromium executable instead of Playwright default')
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--widget-frames', type=Path, help='Optionally preserve each resting PNG to diagnose a parity failure')
    parser.add_argument('--reference', type=Path, help='JSON recorded from the exact baseline with --observe')
    parser.add_argument('--observe', action='store_true', help='Record baseline, including its known extra work; functional checks still run')
    args = parser.parse_args()
    with sync_playwright() as pw:
        browser = pw.chromium.launch(executable_path=args.chromium)
        try:
            result = {'browser':browser.version, 'scope':'Chromium, simulated native host; not Windows resource measurements',
                      'dashboard':{},'widgets':{}}
            for label, battery in [('laptop',True),('desktop',False)]:
                result['dashboard'][label] = dashboard(browser, args.root.resolve(), battery, args.observe)
                print(label, len(result['dashboard'][label]['panels']), 'subviews', flush=True)
        finally:
            browser.close()
        # Incremental tile rasterization can change antialiasing between identical resting widget loads.
        # Give just the PNG oracle full repaints on both sides; keep dashboard/production defaults.
        result['widgetChromiumArgs'] = ['--disable-partial-raster']
        with pw.chromium.launch(executable_path=args.chromium, args=result['widgetChromiumArgs']) as widget_browser:
            result['widgets'] = widget_matrix(widget_browser, args.root.resolve(), args.widget_frames)
    args.output.write_text(json.dumps(result, indent=2)+'\n')
    if args.reference:
        ref = json.loads(args.reference.read_text())
        assert result['browser'] == ref['browser'], 'Use the same Chromium for both sides'
        assert result['widgetChromiumArgs'] == ref.get('widgetChromiumArgs'), 'Re-record the 516 with the same widget raster settings'
        for profile in result['dashboard']:
            for key in ('views','panels','controls','previewStyles'):
                a, b = result['dashboard'][profile][key], ref['dashboard'][profile][key]
                assert a == b, (profile,key,a,b)
        assert result['widgets'] == ref['widgets'], [k for k,v in result['widgets'].items() if ref['widgets'].get(k) != v]
    print('Widget signatures', len(result['widgets']), '; evidence', args.output, flush=True)


if __name__ == '__main__':
    main()

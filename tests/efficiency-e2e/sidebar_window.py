"""Dashboard sidebar at the WPF floor and on smaller work areas. Requires Playwright and Pillow; CHROMIUM_BIN is optional."""
from contextlib import contextmanager
from io import BytesIO
import os
from pathlib import Path
import unittest

from PIL import Image
from playwright.sync_api import expect, sync_playwright
from dashboard import open_context, wait

ROOT = Path(os.environ.get('VOLT_WWWROOT', Path(__file__).resolve().parents[2] / 'src/VoltManager/wwwroot')).resolve()


class SidebarWindow(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pw = sync_playwright().start()
        # Playwright's headless default hides the native thumb, invalidating a paint comparison.
        cls.browser = cls.pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_BIN'),
                                             ignore_default_args=['--hide-scrollbars'])

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.pw.stop()

    @contextmanager
    def page(self, width, height, lang='it'):
        ctx, p, errors = open_context(self.browser, ROOT, False, width, height, lang=lang)
        try:
            p.goto('https://app.local/index.html')
            wait(p, 'window.__voltUiReorganizationLoaded && window.__voltSettings')
            p.evaluate('document.fonts.ready')
            expect(p.locator('html')).to_have_attribute('lang', lang)
            yield p
            self.assertEqual(errors, [])
        finally:
            ctx.close()

    def assert_reachable(self, locator):
        # Visible bounding rectangle and hit target, not Playwright's auto-scrolling click.
        self.assertTrue(locator.evaluate("""e => {const r=e.getBoundingClientRect(), nav=e.closest('nav'), n=nav.getBoundingClientRect();
            return r.width>0 && r.height>0 && r.left>=n.left && r.right<=n.left+nav.clientWidth+1 && r.top>=n.top-1 &&
                r.bottom<=n.bottom+1 && e.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2));}"""), str(locator))

    def assert_no_spill(self, p):
        self.assertEqual(p.evaluate("""() => ['html','body','#main-content'].map(s=>{
            const e=document.querySelector(s);return e.scrollWidth-e.clientWidth;})"""), [0,0,0])
        self.assertEqual(p.locator('.side-nav').evaluate('e=>[e.scrollLeft,getComputedStyle(e).overflowX]'), [0,'hidden'])

    def test_expanded_footer_fits_without_scrolling_at_projected_floor(self):
        # Representative client viewport, not a claim about title-bar size on every Windows monitor.
        for lang in ('it','en','es','zh'):
            with self.subTest(lang=lang), self.page(1184, 782, lang) as p:
                expect(p.locator('#btn-sidebar-toggle')).to_have_attribute('aria-expanded', 'true')
                self.assertEqual(p.locator('.side-nav').evaluate('e=>[e.scrollTop,e.scrollHeight-e.clientHeight]'), [0,0])
                for item in p.locator('#nav-list .nav-item, #btn-monitoring-toggle, #sidebar-version, .side-nav .mt-sm img').all():
                    self.assert_reachable(item)
                self.assert_no_spill(p)

    def test_capped_wheel_keyboard_and_system_contrast(self):
        for width, collapsed, contrast in ((1084,False,'none'), (1084,True,'none'), (800,False,'none'), (1084,False,'active')):
            with self.subTest(width=width, collapsed=collapsed, contrast=contrast), self.page(width, 500) as p:
                p.emulate_media(reduced_motion='reduce', forced_colors=contrast)
                toggle=p.locator('#btn-sidebar-toggle')
                if collapsed:
                    toggle.click()
                    expect(toggle).to_have_attribute('aria-expanded', 'false')
                if width < 900:
                    expect(toggle).to_be_hidden()  # The responsive compact rail is distinct from manual collapse.
                nav=p.locator('.side-nav')
                self.assertEqual(nav.evaluate('e=>getComputedStyle(e).scrollbarWidth'), 'thin' if contrast=='active' else 'auto')
                self.assertGreater(nav.evaluate('e=>e.scrollHeight-e.clientHeight'), 0)
                p.mouse.move(30, 180)
                # The manually collapsed toggle has a decorative edge under the gutter; neither the
                # viewport nor the rail may move sideways, and the actual expand glyph must remain hittable.
                nav.evaluate("e=>e.addEventListener('wheel', ev=>window.testWheelX=ev.deltaX, {once:true,passive:true})")
                p.mouse.wheel(250, 0)
                wait(p, 'window.testWheelX > 0')
                self.assert_no_spill(p)
                p.mouse.wheel(0, 1300)
                wait(p, '() => {let e=document.querySelector(".side-nav"); return e.scrollHeight-e.clientHeight-e.scrollTop<=1}')
                self.assert_reachable(p.locator('#btn-monitoring-toggle'))
                if width > 900 and not collapsed:
                    self.assert_reachable(p.locator('.side-nav .mt-sm img'))
                self.assertEqual(p.locator('#main-content').evaluate('e=>e.scrollTop'), 0)
                nav.evaluate('e=>e.scrollTop=0')
                links = p.locator('#nav-list a.nav-item')
                links.first.focus()
                for _ in range(links.count()-1):
                    p.keyboard.press('Tab')
                last = p.locator('#nav-list a[data-view=settings]')
                expect(last).to_be_focused()
                self.assert_reachable(last)
                p.keyboard.press('Enter')
                expect(p.locator('.vm-reorg-view[data-vm-view=settings]')).to_be_visible()
                self.assert_no_spill(p)
                if collapsed:
                    toggle.focus()
                    self.assertTrue(toggle.evaluate("""e=>{const glyph=e.querySelector('.side-nav__toggle-glyph--expand'),
                        g=glyph.getBoundingClientRect(), n=e.closest('nav'); return getComputedStyle(glyph).opacity==='1' &&
                        g.left>=0 && g.right<=n.clientWidth && e.contains(document.elementFromPoint(g.x+g.width/2,g.y+g.height/2));}"""))
                    p.keyboard.press('Enter')
                    expect(toggle).to_have_attribute('aria-expanded', 'true')

    def test_compact_touch_pan_and_pinch_still_work(self):
        with self.page(800, 500) as p:
            session=p.context.new_cdp_session(p)
            session.send('Emulation.setDeviceMetricsOverride', {'width':800,'height':500,'deviceScaleFactor':1,'mobile':True})
            session.send('Emulation.setTouchEmulationEnabled', {'enabled':True,'maxTouchPoints':2})
            def gesture(kind, points):
                session.send('Input.dispatchTouchEvent', {'type':kind, 'touchPoints':[
                    {'x':x,'y':y,'id':i} for i,(x,y) in enumerate(points)]})
                p.evaluate('() => new Promise(requestAnimationFrame)')
            gesture('touchStart', [(30,385)])
            for y in range(365,104,-20):
                gesture('touchMove', [(30,y)])
            gesture('touchEnd', [])
            wait(p, "document.querySelector('.side-nav').scrollTop > 0")
            self.assert_reachable(p.locator('#btn-monitoring-toggle'))
            before=p.evaluate('visualViewport.scale')
            gesture('touchStart', [(30,225),(30,275)])
            for d in range(10,110,10):
                gesture('touchMove', [(30,225-d),(30,275+d)])
            gesture('touchEnd', [])
            wait(p, 'initial=>visualViewport.scale>initial+0.1', before)

    def test_scrolling_moves_a_blue_thumb_on_both_gutters(self):
        with self.page(1084, 532) as p:
            # At *the same screen coordinates*, subtract the track after the thumb moves away.
            # Computed WebKit pseudo-styles alone still report a gradient behind Chromium's gray native thumb.
            rails = [p.locator(s) for s in ('.side-nav', '#main-content')]
            points = [rail.evaluate('''e => {
                const r=e.getBoundingClientRect(), left=r.left+e.clientLeft+e.clientWidth,
                      right=r.right-parseFloat(getComputedStyle(e).borderRightWidth);
                return [.08,.92].map(f=>[Math.floor((left+right)/2),Math.floor(r.y+f*r.height)]);
            }''') for rail in rails]
            p.mouse.move(600, 20)
            def screenshot(end):
                for rail in rails:
                    moved = rail.evaluate('(e,end) => {e.scrollTop=end?e.scrollHeight:0; return e.scrollTop;}', end)
                    if end:
                        self.assertGreater(moved, 0)
                    else:
                        self.assertEqual(moved, 0)
                p.evaluate('() => new Promise(ok=>requestAnimationFrame(()=>requestAnimationFrame(ok)))')
                return Image.open(BytesIO(p.screenshot())).convert('RGB')
            top, bottom = screenshot(False), screenshot(True)
            for i, (thumb, track) in enumerate(((top, bottom), (bottom, top))):
                samples = [tuple(a-b for a,b in zip(thumb.getpixel(tuple(pt[i])), track.getpixel(tuple(pt[i]))))
                           for pt in points]
                for r,g,b in samples:
                    self.assertTrue(b > g+8 and g > r+4 and r >= 0, f'expected two moving blue thumbs: {samples}')
                self.assertLessEqual(max(abs(v-w) for v,w in zip(*samples)), 20, samples)


if __name__ == '__main__':
    unittest.main()

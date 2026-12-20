"""Exercise the Windows tray harness's exact page probes in Chromium; never touches device state."""
from contextlib import contextmanager
import json
import os
from pathlib import Path
import shutil
import unittest

from playwright.sync_api import sync_playwright
from dashboard import open_context, wait

REPO = Path(__file__).resolve().parents[2]
PROBE = REPO / 'tests/VoltManager.WindowsHarness/TrayReadiness.js'
ROOT = Path(os.environ.get('VOLT_WWWROOT', REPO / 'src/VoltManager/wwwroot')).resolve()
DASHBOARD = 'https://app.local/index.html'
WIDGET = 'https://app.local/widgets.html?w=usage&size=medium'
FIXTURE = '''
window.createQaPowerFixture=({send})=>{
  let first = true, release;
  return {release(){release();}, handle(id,method){
    const reply = result => queueMicrotask(()=>send({id,ok:true,result}));
    if(method==='checkDefaultPlans') {
      const report={allPresent:!missing,missing:missing?['Performance']:[]};
      if(first && held) release=()=>reply(report); else reply(report);
      first=false; return true;
    }
    if(method==='findExtraPlans') {reply({shouldPrompt:extra,extras:[]});return true;}
    if(method==='getKeepAwakeState') {reply({enabled:false,applied:false});return true;}
    return false;
  }};
};'''


class TrayHarness(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pw = sync_playwright().start()
        cls.browser = cls.pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_BIN') or shutil.which('chromium'))

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.pw.stop()

    @contextmanager
    def page(self, url=DASHBOARD, *, missing=False, held=False, extra=False):
        init = f'const [missing,held,extra]={json.dumps([missing,held,extra])};\n' + FIXTURE
        width,height = (300,180) if url == WIDGET else (1280,800)
        ctx,p,errors=open_context(self.browser,ROOT,False,width,height,init=init)
        try:
            p.goto(url)
            if '/index.html' in url:
                wait(p, 'window.__voltUiReorganizationLoaded && !!window.__voltSettings')
            else:
                wait(p, "!!document.querySelector('[data-widget-type=usage] #usage-cpu')")
            p.evaluate(PROBE.read_text())
            yield p,ctx.new_cdp_session(p)
            self.assertEqual(errors,[])
            self.assertEqual(p.evaluate("qa.calls.filter(([m])=>['associateDefaultPlans','restoreDefaultPlans','deleteExtraPlans','dismissExtraPlans','setKeepAwake','schedulePowerAction'].includes(m))"),[])
        finally:
            ctx.close()

    @staticmethod
    def click(client, point):
        for kind in ('mousePressed','mouseReleased'):
            client.send('Input.dispatchMouseEvent', {'type':kind, **point, 'button':'left','clickCount':1})

    def test_setup_and_extra_plan_blockers_never_yield_usable_or_dispatch_input(self):
        for flags,overlay in (({'missing':True},'setup-overlay'),({'extra':True},'extra-plans-overlay')):
            with self.subTest(flags=flags),self.page(**flags) as (p,_):
                wait(p,f"!document.getElementById('{overlay}').classList.contains('hidden')")
                self.assertNotEqual(p.evaluate('__voltTrayEvidence.prepare()'),'ready')
                self.assertFalse(p.evaluate("__voltTrayEvidence.routeReady('overview')"))
                self.assertIsNone(p.evaluate("__voltTrayEvidence.arm('monitoring')"))
                self.assertTrue(p.locator('#view-overview').is_visible())

    def test_a_second_positive_read_does_not_race_the_apps_own_pending_setup(self):
        with self.page(held=True) as (p,_):
            p.evaluate("void __voltTrayEvidence.prepare().then(result=>window.finishedSetup=result)")
            wait(p,"qa.calls.filter(([m])=>m==='checkDefaultPlans').length>=2")
            self.assertIsNone(p.evaluate('window.finishedSetup'))
            self.assertIsNone(p.evaluate("__voltTrayEvidence.arm('monitoring')"))
            p.evaluate('qa.power.release()')
            wait(p,"window.finishedSetup==='ready'")
            self.assertTrue(p.evaluate("__voltTrayEvidence.routeReady('overview')"))

    def test_real_safe_input_commits_the_selected_route_and_never_repairs_a_wrong_restore(self):
        for start in ('overview','automations/scheduled'):
            with self.subTest(start=start), self.page(DASHBOARD+'?resume='+start) as (p,client):
                self.assertEqual(p.evaluate('__voltTrayEvidence.prepare()'),'ready')
                self.assertTrue(p.evaluate('r=>__voltTrayEvidence.routeReady(r)',start))
                self.assertFalse(p.evaluate("__voltTrayEvidence.routeReady('monitoring')"))
                self.assertIsNone(p.evaluate("__voltTrayEvidence.arm('power-plans')"))
                if start.endswith('/scheduled'):
                    p.evaluate("document.getElementById('btn-schedule-action').disabled=true")
                    self.assertFalse(p.evaluate('r=>__voltTrayEvidence.routeReady(r)',start))
                    p.evaluate("document.getElementById('btn-schedule-action').disabled=false")
                for target in (start,'monitoring','overview'):
                    point=p.evaluate('r=>__voltTrayEvidence.arm(r)',target)
                    self.assertIsNotNone(point)
                    self.click(client,point)
                    self.assertTrue(p.evaluate('__voltTrayEvidence.finish()'))
                    self.assertTrue(p.evaluate('r=>__voltTrayEvidence.committed(r)',target))
                    self.assertTrue(p.locator(f'#view-{target.split("/")[0]}').is_visible())
                    if target.endswith('/scheduled'):
                        self.assertTrue(p.locator('#vm-panel-automations-scheduled').is_visible())

    def test_late_overlay_and_script_click_cannot_be_mistaken_for_the_safe_input(self):
        with self.page() as (p,client):
            self.assertEqual(p.evaluate('__voltTrayEvidence.prepare()'),'ready')
            point=p.evaluate("__voltTrayEvidence.arm('monitoring')")
            self.assertIsNotNone(point)
            p.evaluate('''() => { const blocker=document.createElement('button');blocker.id='qa-cover';
              blocker.style.cssText='position:fixed;inset:0;z-index:9999';
              blocker.onclick=()=>window.unsafeClick=true;document.body.append(blocker); }''')
            self.click(client,point)
            self.assertFalse(p.evaluate('__voltTrayEvidence.finish()'))
            self.assertIsNone(p.evaluate('window.unsafeClick'))
            self.assertFalse(p.evaluate("__voltTrayEvidence.routeReady('overview')"))
            self.assertIsNone(p.evaluate("__voltTrayEvidence.arm('monitoring')"))
            p.evaluate("document.getElementById('qa-cover').remove(); __voltTrayEvidence.arm('monitoring'); document.querySelector('#nav-list [data-view=monitoring]').click()")
            self.assertFalse(p.evaluate('__voltTrayEvidence.finish()'))
            self.assertTrue(p.locator('#view-overview').is_visible())

    def test_first_visible_hit_is_exact_and_readonly_before_diagnostic_rpc_or_input(self):
        with self.page(DASHBOARD+'?resume=monitoring/hardware') as (p,_):
            wait(p,"document.querySelector('#vm-tab-monitoring-hardware')?.getAttribute('aria-selected')==='true'")
            snapshot = p.evaluate('''() => {
                const calls = qa.calls.length;
                return [__voltTrayEvidence.firstHit('monitoring/hardware'),
                    __voltTrayEvidence.firstHit('overview'), qa.calls.length-calls];
            }''')
            self.assertEqual(snapshot,[True,False,0])
            p.locator('#vm-tab-monitoring-processes').click()
            self.assertFalse(p.evaluate("__voltTrayEvidence.firstHit('monitoring/hardware')"))
            self.assertTrue(p.locator('#vm-tab-monitoring-processes').get_attribute('aria-selected')=='true')

    def test_real_enter_works_only_on_the_armed_safe_link(self):
        with self.page() as (p,client):
            self.assertEqual(p.evaluate('__voltTrayEvidence.prepare()'),'ready')
            self.assertFalse(p.evaluate("__voltTrayEvidence.armKeyboard('power-plans')"))
            self.assertTrue(p.evaluate("__voltTrayEvidence.armKeyboard('monitoring/hardware')"))
            def enter():
                for kind in ('rawKeyDown','keyUp'):
                    client.send('Input.dispatchKeyEvent',dict(type=kind,key='Enter',code='Enter',
                        windowsVirtualKeyCode=13,nativeVirtualKeyCode=13))
            enter()
            self.assertTrue(p.evaluate('__voltTrayEvidence.finish()'))
            self.assertTrue(p.evaluate("__voltTrayEvidence.routeReady('monitoring/hardware')"))
            # An unrelated control that takes focus must not receive the key's default click.
            self.assertTrue(p.evaluate("__voltTrayEvidence.armKeyboard('overview')"))
            p.evaluate("""() => { const b=document.createElement('button');document.body.append(b);
                b.onclick=()=>window.unsafeKey=true; b.focus(); }""")
            enter()
            self.assertFalse(p.evaluate('__voltTrayEvidence.finish()'))
            self.assertIsNone(p.evaluate('window.unsafeKey'))
            self.assertTrue(p.evaluate("__voltTrayEvidence.routeReady('monitoring/hardware')"))

    def test_identical_metrics_must_repaint_both_widget_labels_in_the_same_document(self):
        for frozen in (None,'cpu','ram'):
            with self.subTest(frozen=frozen), self.page(WIDGET) as (p,_):
                p.evaluate("window.__voltTrayDocument='owned'; qa.metric(23)")
                self.assertEqual(p.locator('#usage-cpu').text_content(),'23%')
                self.assertEqual(p.locator('#usage-ram').text_content(),'42%')
                if frozen:
                    # No matching bar means the real renderUsage cannot update this label.
                    p.locator(f'#usage-{frozen}-bar').evaluate('e=>e.remove()')
                p.evaluate("void __voltTrayEvidence.widgetFrame('owned').then(v=>window.frameEvidence=v)")
                p.evaluate('qa.metric(23)')
                wait(p,"typeof window.frameEvidence==='boolean'")
                self.assertEqual(p.evaluate('window.frameEvidence'),frozen is None)
                self.assertFalse(p.evaluate("__voltTrayEvidence.widgetFrame('another-document')"))


if __name__ == '__main__':
    unittest.main()

"""Fresh Chromium documents exercising the production dashboard router; native IPC is simulated."""
from contextlib import contextmanager
import os
from pathlib import Path
import shutil
import unittest
from urllib.parse import quote

from playwright.sync_api import expect, sync_playwright
from dashboard import open_context, route, wait

ROOT = Path(os.environ.get('VOLT_WWWROOT', Path(__file__).resolve().parents[2] / 'src/VoltManager/wwwroot')).resolve()
SHELL = 'https://app.local/index.html?v=1.0.524'
HOLD_INFO = """window.createQaPowerFixture=({send})=>{
    const ids=[]; let held=true;
    return {handle(id,method){if(method!=='getSystemInfo'||!held)return false; ids.push(id);return true;},
      release(hasBattery){held=false;for(const id of ids.splice(0))send({id,ok:true,result:{hasBattery,cpuName:'Fixture CPU'}});}};
};"""


class TrayRoutes(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pw = sync_playwright().start()
        cls.browser = cls.pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_BIN') or shutil.which('chromium'))

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.pw.stop()

    @contextmanager
    def page(self, *, url=SHELL, width=1280, lang='en', battery=False, init=''):
        ctx,p,errors = open_context(self.browser,ROOT,battery,width,740,lang=lang,init=init)
        try:
            p.goto(url,wait_until='domcontentloaded')
            wait(p,'!!window.__voltUiReorganizationLoaded')
            yield p
            self.assertEqual(errors, [])
            self.assertEqual(p.evaluate('qa.csp'), [])
        finally:
            ctx.close()

    def test_checkpoints_coalesce_programmatic_changes_and_reopen_only_the_committed_detail(self):
        for width in (820, 1366):
            for lang in ('it','en','es','zh'):
                with self.subTest(width=width,lang=lang), self.page(width=width,lang=lang) as p:
                    expect(p.locator('#view-overview')).to_be_visible()
                    expect(p.locator('html')).to_have_attribute('lang', lang)
                    self.assertEqual(p.evaluate('qa.checkpoints'), ['mounted:overview'])
                    p.evaluate("""() => {
                      VoltUiReorg.activateView('settings',true);
                      VoltUiReorg.activateSubview('settings','maintenance');
                      VoltUiReorg.activateSettingsDetail('maintenance','diagnostics');
                    }""")
                    expect(p.locator('#vm-detail-panel-maintenance-diagnostics')).to_be_visible()
                    expected='settings/maintenance/diagnostics'
                    self.assertEqual(p.evaluate('qa.checkpoints'), ['mounted:overview',expected])
                    p.evaluate("VoltUiReorg.activateSettingsDetail('maintenance','diagnostics')")
                    self.assertEqual(p.evaluate('qa.checkpoints.length'), 2)
                    # Pass precisely the data emitted at the native boundary to a fresh Chromium document.
                    token=p.evaluate('qa.checkpoints.at(-1)')
                with self.page(url=SHELL+'&resume='+quote(token,safe=''),width=width,lang=lang) as p:
                    expect(p.locator('#vm-detail-panel-maintenance-diagnostics')).to_be_visible()
                    expect(p.locator('#vm-detail-tab-maintenance-diagnostics')).to_have_attribute('aria-selected','true')
                    self.assertEqual(p.evaluate('location.hash'), '#settings')
                    self.assertEqual(p.evaluate('location.search'), '?v=1.0.524')
                    self.assertEqual(p.evaluate('qa.checkpoints'), ['mounted:'+expected])
                    self.assertEqual(p.evaluate("qa.calls.filter(([m])=>['exportDiagnostics','importSettings','setAutoUpdateChecks'].includes(m))"), [])
                    p.locator('#vm-detail-tab-maintenance-auto').click()
                    expect(p.locator('#vm-detail-panel-maintenance-auto')).to_be_visible()
                    self.assertEqual(p.evaluate('qa.checkpoints.at(-1)'), 'settings/maintenance/auto')

    def test_scheduler_activates_from_a_mounted_page_or_a_new_document_without_scheduling_anything(self):
        for url in (SHELL+'&resume=automations%2Fscheduled',SHELL+'&resume=settings%2Fupdates%2Finfo'):
            with self.page(url=url) as p:
                if 'settings' in url:
                    expect(p.locator('#vm-detail-panel-updates-info')).to_be_visible()
                    p.evaluate("qa.post('dashboardOpenScheduler',{})")
                expect(p.locator('#vm-panel-automations-scheduled')).to_be_visible()
                expect(p.locator('#vm-tab-automations-scheduled')).to_have_attribute('aria-selected','true')
                self.assertEqual(p.evaluate("qa.checkpoints.at(-1).replace(/^mounted:/,'')"), 'automations/scheduled')
                p.evaluate("qa.post('dashboardOpenScheduler',{})") # Already on target: still acknowledge the intent.
                self.assertEqual(p.evaluate('qa.checkpoints.at(-1)'), 'automations/scheduled')
                self.assertEqual(p.evaluate("qa.calls.filter(([m])=>/^(schedule|cancelScheduled)/.test(m))"), [])

    def test_unavailable_battery_falls_back_and_late_hardware_cannot_steal_another_view(self):
        for available,leave in ((True,False),(False,False),(True,True)):
            with self.subTest(available=available,leave=leave), self.page(
                    url=SHELL+'&resume=monitoring%2Fbattery',init=HOLD_INFO,battery=available) as p:
                expect(p.locator('#vm-panel-monitoring-hardware')).to_be_visible()
                expect(p.locator('#vm-tab-monitoring-battery')).to_be_hidden()
                if leave:
                    route(p,'settings')
                p.evaluate('value=>qa.power.release(value)',available)
                expect(p.locator('html')).to_have_attribute('data-vm-has-battery',str(available).lower())
                selector = '.vm-reorg-view[data-vm-view="settings"]' if leave else '#vm-panel-monitoring-'+('battery' if available else 'hardware')
                expect(p.locator(selector)).to_be_visible()

    def test_invalid_or_ambiguous_hints_never_become_a_route_and_explicit_legacy_link_wins(self):
        for suffix,selector in (
              ('&resume=settings%2Fupdates%2Fwrong','#view-overview'),
              ('&resume=power-plans%2Fadvanced%2Fcpu','#view-overview'),
              ('&resume=power-plans%2Fadvanced%2Fbattery','#view-overview'),
              ('&resume=power-plans%2Fsource%2Fscreen','#view-overview'),
              ('&resume=automations%2Fgaming%2Fdetection','#view-overview'),
              ('&resume=settings%2Fgeneral%2Fwindow','#view-overview'),
              ('&resume=settings%2Fgeneral%2Finterface%2Fextra','#view-overview'),
              ('&resume=not-a-route','#view-overview'),
              ('&resume=system','#view-overview'),
              ('&resume=settings%2Fgeneral&resume=automations%2Fscheduled','#view-overview'),
              ('&resume=system-tools%2Fstorage#settings/info','#vm-detail-panel-updates-info'),
              ('#settings/changelog','#vm-detail-panel-updates-history')):
            with self.subTest(suffix=suffix), self.page(url=SHELL+suffix) as p:
                expect(p.locator(selector)).to_be_visible()
                self.assertNotIn('resume=',p.evaluate('location.search'))

    def test_same_profile_without_a_native_checkpoint_is_a_genuinely_cold_overview(self):
        with self.page() as p:
            route(p,'settings')
            route(p,'settings','maintenance')
            p.locator('#vm-detail-tab-maintenance-diagnostics').click()
            p.goto(SHELL)
            wait(p,'!!window.__voltUiReorganizationLoaded')
            expect(p.locator('#view-overview')).to_be_visible()
            self.assertEqual(p.evaluate('qa.checkpoints'),['mounted:overview'])


if __name__ == '__main__':
    unittest.main()

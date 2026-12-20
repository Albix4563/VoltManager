"""Tray prepare/ready contract using the real dashboard and a synthetic WebView2 host. No Windows actions."""
from contextlib import contextmanager
import json
import os
from pathlib import Path
import shutil
import unittest
from urllib.parse import quote

from playwright.sync_api import sync_playwright
from dashboard import open_context, wait

ROOT = Path(os.environ.get('VOLT_WWWROOT', Path(__file__).resolve().parents[2] / 'src/VoltManager/wwwroot')).resolve()
HOST = '''
window.createQaPowerFixture = ({settings,send}) => {
  const held = new Set(opts.hold), pending = new Map(), answers = {
    getSettings: {settings, resolvedLanguage: 'en'},
    checkDefaultPlans: {allPresent:!opts.missing, missing:opts.missing?['Performance']:[]},
    getSystemInfo: {hasBattery:!!opts.battery, cpuName:'Test CPU'},
    getScheduledPowerAction:{enabled:false}, findExtraPlans:{shouldPrompt:!!opts.extra,extras:[]},
    getStorageDrives:[], getLaunchers:[{id:'one',source:'custom',name:'First app',path:'C:/1'}],
    getKeepAwakeState:opts.invalidAwake ? {} : {enabled:false,applied:false,maxMinutes:60,autoDisableOnBattery:false},
    refreshLaunchers:[{id:'refreshed',source:'custom',name:'Refreshed app',path:'C:/3'}],
    listPowerPlans:[{guid:'one',name:'Test',isActive:true}], getPlanParameters:{error:'fixture'},getPlanTimeouts:{error:'fixture'},
  };
  if(opts.welcome) settings.welcomeCompleted=false;
  if(opts.tour) settings.tourCompleted=false;
  const deliver=(id,method)=>queueMicrotask(()=>send(opts.failSetup && method==='checkDefaultPlans'
    ? {id,ok:false,error:'synthetic check failed'} : {id,ok:true,result:answers[method]}));
  return {handle(id,method){
    if (!Object.hasOwn(answers,method)) return false;
    if (held.has(method)) {if (!pending.has(method)) pending.set(method,[]);pending.get(method).push(id);}
    else deliver(id,method); return true;
  }, release(method){held.delete(method); (pending.get(method)||[]).splice(0).forEach(id=>deliver(id,method))},
  setList(name){answers.getLaunchers=[{id:'two',source:'custom',name,path:'C:/2'}]}};
};
if (opts.noPaint) {
  window.restorePaint=window.requestAnimationFrame.bind(window);
  window.requestAnimationFrame=()=>1;
  Object.defineProperty(document,'hidden',{configurable:true,get:()=>true});
}
'''


class TrayReveal(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pw = sync_playwright().start()
        cls.browser = cls.pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_BIN') or shutil.which('chromium'))

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.pw.stop()

    @contextmanager
    def page(self, route='overview', hold=(), **flags):
        opts = {'hold':hold, **flags}
        ctx,p,errors = open_context(self.browser,ROOT,False,1280,800,init='const opts='+json.dumps(opts)+';\n'+HOST)
        try:
            p.goto('https://app.local/index.html?v=test&resume='+quote(route),wait_until='domcontentloaded')
            wait(p,"!!qa.checkpoints.find(s=>s.startsWith('mounted:'))")
            yield p
            self.assertEqual(p.evaluate('qa.csp'),[])
            if flags.get('failSetup'):
                errors=[x for x in errors if 'synthetic check failed' not in x]
            self.assertEqual(errors,[])
        finally:
            ctx.close()

    @staticmethod
    def ask(p, token, route):
        p.evaluate("([token,route])=>qa.post('dashboardPrepareReveal',{token,route})",[token,route])

    @staticmethod
    def replies(p):
        return p.evaluate("qa.checkpoints.filter(s=>s.startsWith('ready:'))")

    def ready(self,p,token,route):
        want='ready:'+token+':'+route
        wait(p,'s=>qa.checkpoints.includes(s)',want)
        self.assertEqual(self.replies(p),[want])

    def test_mounted_not_usable_until_settings_and_first_real_setup_check_no_paint(self):
        with self.page(hold=['getSettings','checkDefaultPlans'],noPaint=True) as p:
            self.ask(p,'1','overview')
            self.assertEqual(self.replies(p),[])
            p.evaluate("qa.power.release('getSettings')")
            wait(p,'!!window.__voltSettings')
            self.assertEqual(self.replies(p),[])
            p.evaluate("qa.power.release('checkDefaultPlans')")
            self.ready(p,'1','overview')
            self.assertEqual(p.evaluate("qa.calls.filter(([m])=>m==='checkDefaultPlans').length"),1)

    def test_unrelated_deferred_module_does_not_block_overview_or_offer_unwired_search(self):
        # Hold the third of five serial imports, after the router but before Search.
        ctx,p,errors=open_context(self.browser,ROOT,False,1280,800)
        held=[]
        ctx.route('**/js/storage.js?*',lambda route: held.append(route))
        try:
            p.goto('https://app.local/index.html?v=test',wait_until='domcontentloaded')
            wait(p,"!!qa.checkpoints.find(s=>s.startsWith('mounted:')) && !!window.__voltSettings")
            self.ask(p,'1','overview')
            self.ready(p,'1','overview')
            self.assertTrue(p.locator('#vm-global-search-button').is_disabled())
            self.assertEqual(len(held),1)
            held.pop().fallback()
            wait(p,'!!window.__voltUiReorganizationLoaded')
            p.locator('#vm-global-search-button').click()
            self.assertTrue(p.locator('#vm-global-search-input').is_visible())
            p.keyboard.press('Escape')
            self.assertFalse(p.locator('#vm-global-search-input').is_visible())
            self.assertEqual(errors,[])
        finally:
            for request in held: request.fallback()
            ctx.close()

    def test_replays_invalid_challenges_and_unselected_routes_cannot_release(self):
        with self.page(noPaint=True) as p:
            for token,route in [(3,'overview'),('00','overview'),('9'*20,'overview'),
                                ('3','settings/changelog'),('3','overview/'),('3','settings/updates/history')]:
                self.ask(p,token,route)
            self.ask(p,'2','overview')  # older than the valid, unmatched history request
            self.assertEqual(self.replies(p),[])
            self.ask(p,'4','overview')
            self.ready(p,'4','overview')
            self.ask(p,'4','overview')
            self.assertEqual(self.replies(p),['ready:4:overview'])

    def test_user_route_before_or_after_first_challenge_supersedes_delayed_scheduler(self):
        for before in (False, True):
            with self.subTest(before=before), self.page('automations/scheduled', hold=['getScheduledPowerAction']) as p:
                wait(p, "qa.calls.some(([m])=>m==='getScheduledPowerAction')")
                if not before:
                    self.ask(p, '1', 'automations/scheduled')
                p.locator('#nav-list [data-view="settings"]').click()
                self.assertTrue(p.locator('#vm-panel-settings-general').is_visible())
                if before:
                    self.ask(p, '1', 'automations/scheduled')
                self.assertEqual(p.evaluate('qa.checkpoints.slice(-2)'), ['settings/general', 'select:1:settings/general'])
                p.evaluate("qa.power.release('getScheduledPowerAction')")
                self.assertEqual(self.replies(p), [])
                self.ask(p, '2', 'settings/general')
                self.ready(p, '2', 'settings/general')

    def test_selected_destination_still_must_finish_its_own_controls(self):
        with self.page('automations/scheduled', hold=['getScheduledPowerAction', 'getStorageDrives']) as p:
            self.ask(p, '1', 'automations/scheduled')
            p.locator('#nav-list [data-view="system-tools"]').click()
            self.assertEqual(p.evaluate('qa.checkpoints.at(-1)'), 'select:1:system-tools/storage')
            self.ask(p, '2', 'system-tools/storage')
            p.evaluate("qa.power.release('getScheduledPowerAction')")
            self.assertEqual(self.replies(p), [])
            p.evaluate("qa.power.release('getStorageDrives')")
            self.ready(p, '2', 'system-tools/storage')

    def test_newer_tray_scheduler_fences_an_in_flight_choice_but_not_a_later_click(self):
        with self.page('automations/scheduled', hold=['getScheduledPowerAction']) as p:
            self.ask(p, '1', 'automations/scheduled')
            p.locator('#nav-list [data-view="settings"]').click()
            self.assertIn('select:1:settings/general', p.evaluate('qa.checkpoints'))

            # Even when native still believes Scheduler is selected, this newer explicit
            # request must navigate there and revoke the earlier choice in the same event.
            p.evaluate("""qa.post('dashboardPrepareReveal', {token:'2', route:'automations/scheduled', openScheduler:true})""")
            self.assertTrue(p.locator('#vm-panel-automations-scheduled').is_visible())
            self.assertNotIn('select:2:settings/general', p.evaluate('qa.checkpoints'))
            self.ask(p, '1', 'settings/general')  # Delayed challenge cannot replace token 2.
            p.locator('#nav-list [data-view="settings"]').click()
            self.assertEqual(p.evaluate('qa.checkpoints.at(-1)'), 'select:2:settings/general')
            self.ask(p, '3', 'settings/general')
            p.evaluate("qa.power.release('getScheduledPowerAction')")
            self.ready(p, '3', 'settings/general')

    def test_click_after_javascript_ack_still_can_supersede_native_dispatcher_commit(self):
        with self.page() as p:
            self.ask(p, '1', 'overview')
            self.ready(p, '1', 'overview')
            p.locator('#nav-list [data-view="settings"]').click()
            self.assertEqual(p.evaluate('qa.checkpoints.at(-1)'), 'select:1:settings/general')
            self.ask(p, '2', 'settings/general')
            wait(p, "qa.checkpoints.includes('ready:2:settings/general')")
            self.assertEqual(self.replies(p), ['ready:1:overview', 'ready:2:settings/general'])

    def test_actionable_legitimate_overlays_with_no_hidden_paint(self):
        for flags,surface in (({'missing':True},'setup'),({'failSetup':True},'setup'),({'welcome':True},'welcome'),({'extra':True},'extra-plans')):
            with self.subTest(surface=surface,flags=flags),self.page(noPaint=True,**flags) as p:
                self.ask(p,'1','overview')
                self.ready(p,'1',surface)
                self.assertFalse(p.locator('#'+surface+'-overlay').evaluate("e => e.classList.contains('hidden')"))
                self.assertFalse(p.locator({'setup':'#btn-setup-retry' if flags.get('failSetup') else '#btn-setup-install',
                                            'welcome':'#welcome-btn-next','extra-plans':'#btn-extra-plans-later'}[surface]).is_disabled())
                self.assertEqual(p.evaluate("qa.calls.filter(([m])=>['associateDefaultPlans','restoreDefaultPlans','dismissExtraPlans','deleteExtraPlans'].includes(m))"),[])

    def test_late_scheduler_challenge_waits_for_current_controls_not_old_route(self):
        with self.page('system-tools/storage',hold=['getStorageDrives','getScheduledPowerAction'],noPaint=True) as p:
            self.ask(p,'1','system-tools/storage')
            wait(p,"qa.calls.some(([m])=>m==='getStorageDrives')")
            self.assertEqual(self.replies(p),[])
            p.evaluate("qa.post('dashboardOpenScheduler',{})")
            self.ask(p,'2','automations/scheduled')
            p.evaluate("qa.power.release('getStorageDrives')")
            self.assertEqual(self.replies(p),[])
            p.evaluate("qa.power.release('getScheduledPowerAction')")
            self.ready(p,'2','automations/scheduled')
            self.assertFalse(p.locator('#btn-schedule-action').is_disabled())

    def test_battery_requires_explicit_capability_and_exact_fallback(self):
        for wanted,fallback in (('monitoring/battery','monitoring/hardware'),('power-plans/source/battery','power-plans/source')):
            for battery in (False,True):
                with self.subTest(wanted=wanted,battery=battery),self.page(wanted,hold=['getSystemInfo'],battery=battery,noPaint=True) as p:
                    self.ask(p,'1',wanted)
                    self.assertEqual(self.replies(p),[])
                    p.evaluate("qa.power.release('getSystemInfo')")
                    self.ready(p,'1',wanted if battery else fallback)
                    checkpoints=p.evaluate('qa.checkpoints')
                    self.assertFalse(any(item.startswith('select:') for item in checkpoints))
                    actual=wanted if battery else fallback
                    self.assertIn(actual,[s.removeprefix('mounted:') for s in checkpoints[:checkpoints.index('ready:1:'+actual)]])

    def test_editing_the_visible_battery_fallback_is_an_explicit_choice_not_a_capability_reply(self):
        with self.page('power-plans/source/battery', hold=['getSystemInfo'], battery=True) as p:
            self.ask(p, '1', 'power-plans/source/battery')
            editor = p.locator('#power-timeout-retry')
            editor.wait_for(state='visible')
            editor.focus()
            self.assertEqual(p.evaluate('qa.checkpoints.at(-1)'), 'select:1:power-plans/source')
            p.evaluate("qa.power.release('getSystemInfo')")
            self.ask(p, '2', 'power-plans/source')
            self.ready(p, '2', 'power-plans/source')
            self.assertTrue(editor.evaluate('e=>document.activeElement===e'))

    def test_restored_dashboard_widget_catalog_operable_without_a_frame(self):
        with self.page('widgets/widget',noPaint=True) as p:
            self.ask(p,'1','widgets/widget')
            self.ready(p,'1','widgets/widget')
            self.assertEqual(p.locator('#widgets-card [data-widget-row]').count(),11)

    def test_launcher_events_language_and_completion_do_not_read_or_paint_off_route(self):
        with self.page(hold=['getLaunchers']) as p:
            wait(p,'!!window.__voltUiReorganizationLoaded && !!window.__voltSettings')
            count=lambda: p.evaluate("qa.calls.filter(([m])=>m==='getLaunchers').length")
            self.assertEqual(count(),0)
            p.evaluate("qa.post('launchersChanged',{});document.dispatchEvent(new Event('langchanged'))")
            self.assertEqual(count(),0)
            go="VoltUiReorg.navigateTo('widgets','launcher')"
            p.evaluate(go)
            self.assertEqual(count(),1)
            p.evaluate("VoltUiReorg.navigateTo('overview');qa.power.release('getLaunchers')")
            self.assertEqual(p.locator('#launcher-custom-list .launcher-manage-row').count(),0)
            p.evaluate(go)
            wait(p,"document.querySelector('#launcher-custom-list')?.textContent.includes('First app')")
            self.assertEqual(count(),1)
            p.evaluate("VoltUiReorg.navigateTo('overview');qa.power.setList('New name');qa.post('launchersChanged',{})")
            self.assertEqual(count(),1)
            p.evaluate(go)
            wait(p,"document.querySelector('#launcher-custom-list')?.textContent.includes('New name')")
            self.assertEqual(count(),2)

    def test_automatic_tour_waits_for_visibility_without_blocking_a_hidden_restore(self):
        with self.page('monitoring/hardware',hold=['findExtraPlans'],tour=True,noPaint=True) as p:
            self.ask(p,'1','monitoring/hardware')
            wait(p,"!!window.__tour")
            # Exercise the existing scheduled first-launch tour, not a manual replay.
            p.wait_for_timeout(550)
            self.assertFalse(p.evaluate('__tour.isOpen()'))
            p.evaluate("qa.power.release('findExtraPlans')")
            self.ready(p,'1','monitoring/hardware')
            p.evaluate("window.requestAnimationFrame=window.restorePaint;qa.visibility(false)")
            wait(p,"__tour.isOpen() && document.querySelector('.vm-tour-pop')?.dataset.show==='true'")
            self.assertTrue(p.locator('#view-monitoring').is_visible())

    def test_pending_tour_starts_once_after_extra_plans_later_on_reveal(self):
        with self.page('monitoring/hardware',hold=['findExtraPlans'],tour=True,noPaint=True,extra=True) as p:
            self.ask(p,'1','monitoring/hardware')
            wait(p,"!!window.__tour && qa.calls.some(([m])=>m==='findExtraPlans')")
            p.wait_for_timeout(550)  # let the first-launch tour become eligible while hidden
            self.assertFalse(p.evaluate('__tour.isOpen()'))
            p.evaluate("qa.power.release('findExtraPlans')")
            self.ready(p,'1','extra-plans')
            p.evaluate("window.requestAnimationFrame=window.restorePaint;qa.visibility(false)")
            self.assertTrue(p.locator('#extra-plans-overlay').is_visible())
            self.assertFalse(p.evaluate('__tour.isOpen()'))
            p.locator('#btn-extra-plans-later').click()
            self.assertTrue(p.evaluate("""() => new Promise(resolve => requestAnimationFrame(() => resolve(
                __tour.isOpen() && document.querySelector('.vm-tour-pop')?.dataset.show === 'true'
            )))"""), 'The deferred tour should be visible on the next frame after Later')
            self.assertEqual(p.locator('.vm-tour-pop__title-text').inner_text(),p.evaluate("I18n.t('tour_intro_title')"))
            self.assertEqual(p.locator('#vm-tour-root').count(),1)
            p.locator('.vm-tour-skip').click()
            p.evaluate("qa.profile(false);qa.visibility(true);qa.profile(true);qa.visibility(false)")
            self.assertTrue(p.evaluate('__voltSettings.get().tourCompleted'))
            self.assertFalse(p.evaluate('__tour.isOpen()'))
            self.assertEqual(p.evaluate("qa.calls.filter(([m])=>['associateDefaultPlans','restoreDefaultPlans','dismissExtraPlans','deleteExtraPlans'].includes(m))"),[])

    def test_keep_awake_waits_for_real_read_and_exposes_a_stable_honest_outcome(self):
        for invalid in (False,True):
            with self.subTest(invalid=invalid),self.page('power-plans/keep-awake',hold=['getKeepAwakeState'],invalidAwake=invalid,noPaint=True) as p:
                self.ask(p,'1','power-plans/keep-awake')
                wait(p,"!!window.__voltSettings && qa.calls.some(([m])=>m==='getKeepAwakeState')")
                self.assertEqual(self.replies(p),[])
                p.evaluate("qa.power.release('getKeepAwakeState')")
                self.ready(p,'1','power-plans/keep-awake')
                self.assertEqual(p.locator('#toggle-keep-awake-toggle').get_attribute('aria-disabled'),str(invalid).lower())
                if invalid:
                    self.assertIn('unavailable',p.locator('#keep-awake-badge-label').text_content())


    def test_lazy_selected_power_editor_waits_for_controls_or_its_real_retry(self):
        for selected,method,retry in (('power-plans/advanced/devices','getPlanParameters','#adv-retry'),
                                       ('power-plans/source','getPlanTimeouts','#power-timeout-retry')):
            with self.subTest(selected=selected),self.page(selected,hold=[method],noPaint=True) as p:
                self.ask(p,'1',selected)
                wait(p,'method=>qa.calls.some(([m])=>m===method)',method)
                self.assertEqual(self.replies(p),[])
                p.evaluate('method=>qa.power.release(method)',method)
                self.ready(p,'1',selected)
                self.assertTrue(p.locator(retry).is_visible())
                self.assertFalse(p.locator(retry).is_disabled())

    def test_restored_launcher_reads_exactly_once_and_has_wired_controls(self):
        with self.page('widgets/launcher',noPaint=True) as p:
            self.ask(p,'1','widgets/launcher')
            self.ready(p,'1','widgets/launcher')
            self.assertEqual(p.evaluate("qa.calls.filter(([m])=>m==='getLaunchers').length"),1)
            self.assertEqual(p.locator('#launcher-custom-list .launcher-manage-row').count(),1)
            p.locator('#btn-launcher-refresh').dispatch_event('click') # fake native host; no OS scan
            wait(p,"document.querySelector('#launcher-custom-list').textContent.includes('Refreshed app')")
            self.assertEqual(p.evaluate("qa.calls.filter(([m])=>m==='refreshLaunchers').length"),1)


if __name__ == '__main__':
    unittest.main()

"""Real Settings document and injected suspension JS, with Windows/GitHub RPCs simulated."""
from contextlib import contextmanager
import os
from pathlib import Path
import re
import shutil
import unittest

from playwright.sync_api import expect, sync_playwright
from dashboard import open_context, route, wait

ROOT = Path(os.environ.get('VOLT_WWWROOT', Path(__file__).resolve().parents[2] / 'src/VoltManager/wwwroot')).resolve()
# Use precisely the asset the WPF host injects, including its cache revision.
SUSPENSION_URL = re.search(r"s.src='(js/update-suspension\.js\?v=[^']+)'",
                           (ROOT.parent / 'MainWindow.xaml.cs').read_text()).group(1)
WIRE = """window.createQaPowerFixture = ({settings,send}) => {
  let hold = window.holdSettings, historyLength=1, historyStatus='ok', pending=[], next=new Map();
  settings.autoUpdates = {enabled:true,silentInstallEnabled:false,updateChannel:'stable',intervalMinutes:15};
  const auto = settings.autoUpdates;
  const defaults = {
    getSettings:()=>({settings:structuredClone(settings), startWithWindows:false,resolvedLanguage:settings.language}),
    setAutoUpdateChecks:p=>{auto.enabled=p.enabled; if(p.enabled) auto.snoozedUntilUtc=null;return {success:true,autoUpdates:{...auto}};},
    setSilentAutoUpdates:p=>({success:true,autoUpdates:{...auto,silentInstallEnabled:(auto.silentInstallEnabled=p.enabled)}}),
    snoozeUpdate:p=>({success:true,snoozedUntilUtc:(auto.snoozedUntilUtc=new Date(Date.now()+p.minutes*60000).toISOString())}),
    setUpdateChannel:p=>({success:true,autoUpdates:{...auto,updateChannel:(auto.updateChannel=p.channel)}}),
    getReleaseHistory:()=>({status:historyStatus,currentVersion:'1.0.521',commits:[],
      message:historyStatus==='norelease'?'No published releases':null,
      releases:historyStatus==='ok'?Array.from({length:historyLength},(_,i)=>
        ({version:'1.2.'+(3+i),name:'QA release',notes:'Fixture notes'})):[]}),
    checkForUpdates:()=>({status:'ok',message:'Manual check complete',updateAvailable:false}),
    exportSettings:()=>({success:true,path:'fixture.json'}), importSettings:()=>({success:false,cancelled:true}),
    exportDiagnostics:()=>({success:true,path:'fixture-report.txt'}), openLogFolder:()=>({success:false,error:'Fixture failure'})
  };
  return { release(){hold=false;pending.splice(0).forEach(f=>f());},
    reject(m){next.set(m,'Fixture rejection');},
    nativeSilent(value){auto.silentInstallEnabled=value;},
    longHistory(){historyLength=24;},
    historyStatus(value){historyStatus=value;},
    handle(id,m,p){
      if(!Object.hasOwn(defaults,m)) return false;
      const go=()=>{const error=next.get(m);next.delete(m);send({id,ok:!error,error,result:error?null:defaults[m](p)});};
      if(hold && m==='getSettings')pending.push(go); else queueMicrotask(go);
      return true;
    }
  };
};"""


class SettingsDetails(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pw = sync_playwright().start()
        cls.browser = cls.pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_BIN') or shutil.which('chromium'))

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.pw.stop()

    @contextmanager
    def page(self, *, hash='', delay=False, early=False, battery=False, width=1280):
        ctx, p, errors = open_context(self.browser, ROOT, battery, width, 780, lang='en',
                                      init=f'window.holdSettings={str(delay).lower()};\n'+WIRE)
        blocked = []
        if early:
            # Hold the lazy layout itself, so the real injected script mounts in the original document.
            p.route('**/js/ui-reorganization.layout.js*', lambda req: blocked.append(req))
        try:
            p.goto('https://app.local/index.html'+hash, wait_until='domcontentloaded')
            if early:
                wait(p, '!!window.__voltSettings')
                p.add_script_tag(url='https://app.local/'+SUSPENSION_URL)
                expect(p.locator('#pref-update-suspension')).to_have_count(1)
                p.evaluate("window.originalAuto = document.getElementById('toggle-auto-updates')")
                self.assertEqual(len(blocked), 1)
                blocked.pop().fallback()
            wait(p, '!!window.VoltUiReorg?.ready && !!window.VoltGlobalSearch')
            if not early:
                p.add_script_tag(url='https://app.local/'+SUSPENSION_URL)
            if not delay:
                wait(p, '!!window.__voltSettings')
            yield p
            self.assertEqual(errors, [])
            self.assertEqual(p.evaluate('qa.csp'), [])
        finally:
            ctx.close()

    def calls(self,p,method):
        return p.evaluate('m=>qa.calls.filter(([name])=>name===m).map(([,payload])=>payload)',method)

    def choose(self,p,group,key):
        p.locator(f'#vm-detail-tab-{group}-{key}').click()
        self.selected(p,group,key)

    def selected(self,p,group,key):
        expect(p.locator(f'#vm-detail-tab-{group}-{key}')).to_have_attribute('aria-selected','true')
        expect(p.locator(f'#vm-detail-panel-{group}-{key}')).to_be_visible()
        root=p.locator(f'[data-vm-detail-group="{group}"]')
        expect(root.locator('[data-vm-detail-panel]:visible')).to_have_count(1)
        expect(root.locator('[role="tab"][tabindex="0"]')).to_have_count(1)

    def test_hashes_tab_memory_manual_disclosure_and_no_functional_calls(self):
        for hash,key in [('#changelog','history'),('#settings/changelog','history'),('#settings/info','info')]:
            with self.subTest(hash=hash), self.page(hash=hash) as p:
                self.selected(p,'updates',key)
                activations=lambda m:len(self.calls(p,m))
                self.assertEqual(activations('getReleaseHistory'),int(key=='history'))
                self.choose(p,'updates','current')
                self.choose(p,'updates','history')
                expect(p.locator('#changelog-list')).to_contain_text('Fixture notes')
                self.assertEqual(activations('getReleaseHistory'),1)
                p.locator('#vm-changelog-disclosure summary').click()
                route(p,'settings','maintenance')
                self.selected(p,'maintenance','backup')
                self.choose(p,'maintenance','diagnostics')
                route(p,'overview')
                route(p,'settings')
                self.selected(p,'maintenance','diagnostics')
                route(p,'settings','updates')
                self.selected(p,'updates','history')
                self.assertFalse(p.locator('#vm-changelog-disclosure').evaluate('e=>e.open'))
                p.evaluate("location.hash='settings/info'")
                self.selected(p,'updates','info')
                p.evaluate("location.hash='settings/changelog'")
                self.selected(p,'updates','history')
                self.assertTrue(p.locator('#vm-changelog-disclosure').evaluate('e=>e.open'))
                p.evaluate("history.back()")
                self.selected(p,'updates','info')
                p.evaluate("history.forward()")
                self.selected(p,'updates','history')
                self.assertEqual(activations('getReleaseHistory'),1)
                route(p,'overview')
                p.evaluate("VoltUiReorg.activateSubview('settings','info')")
                self.selected(p,'updates','info')
                p.evaluate("qa.post('appUpdated',{version:'1.2.3'})")
                p.locator('#updated-toast-changelog').click()
                self.selected(p,'updates','history')
                self.assertEqual(activations('getReleaseHistory'),1)
                p.locator('#btn-refresh-changelog').click()
                self.assertEqual(activations('getReleaseHistory'),2)
                for m in ['checkForUpdates','downloadUpdate','exportSettings','importSettings','setAutoUpdateChecks','openLogFolder']:
                    self.assertEqual(self.calls(p,m), [], m)

    def test_history_retries_after_a_failed_visit_but_never_refetches_on_ordinary_reread(self):
        for status,notice in [('offline','Check your connection'),('ratelimited','request limit'),
                              ('error','Could not load'),('rejected','Fixture rejection')]:
            with self.subTest(status=status), self.page() as p:
                route(p,'settings'); route(p,'settings','updates')
                if status=='rejected':
                    p.evaluate("qa.power.reject('getReleaseHistory')")
                else:
                    p.evaluate('status=>qa.power.historyStatus(status)',status)
                self.choose(p,'updates','history')
                expect(p.locator('#changelog-status')).to_contain_text(notice)
                p.evaluate("qa.power.historyStatus('ok');document.dispatchEvent(new CustomEvent('settingsloaded'))")
                route(p,'overview')
                self.assertEqual(len(self.calls(p,'getReleaseHistory')),1)
                route(p,'settings')
                self.selected(p,'updates','history')
                self.assertEqual(len(self.calls(p,'getReleaseHistory')),2)
                expect(p.locator('#changelog-list')).to_contain_text('Fixture notes')
                self.choose(p,'updates','info')
                self.choose(p,'updates','history')
                self.assertEqual(len(self.calls(p,'getReleaseHistory')),2)

    def test_no_release_result_is_cached_but_a_failed_manual_refresh_can_retry(self):
        with self.page() as p:
            p.evaluate("qa.power.historyStatus('norelease')")
            route(p,'settings'); route(p,'settings','updates')
            self.choose(p,'updates','history')
            expect(p.locator('#changelog-status')).to_have_text('No published releases')
            self.choose(p,'updates','info')
            self.choose(p,'updates','history')
            self.assertEqual(len(self.calls(p,'getReleaseHistory')),1)
            p.evaluate("qa.power.historyStatus('ok');qa.power.reject('getReleaseHistory')")
            p.locator('#btn-refresh-changelog').click()
            expect(p.locator('#changelog-status')).to_contain_text('Fixture rejection')
            self.assertEqual(len(self.calls(p,'getReleaseHistory')),2)
            self.choose(p,'updates','info')
            self.choose(p,'updates','history')
            self.assertEqual(len(self.calls(p,'getReleaseHistory')),3)
            expect(p.locator('#changelog-list')).to_contain_text('Fixture notes')

    def test_search_does_not_visit_remembered_history_on_the_way_to_diagnostics(self):
        with self.page() as p:
            route(p,'settings'); route(p,'settings','updates')
            p.evaluate("qa.power.reject('getReleaseHistory')")
            self.choose(p,'updates','history')
            expect(p.locator('#changelog-status')).to_contain_text('Fixture rejection')
            route(p,'overview')
            entries=p.evaluate('history.length')
            p.keyboard.press('Control+k'); p.locator('#vm-global-search-input').fill('Diagnostics')
            p.locator('#vm-search-option-settings-diagnostics').click()
            self.selected(p,'maintenance','diagnostics')
            expect(p.locator('#btn-export-diagnostics')).to_be_focused()
            self.assertEqual(self.calls(p,'exportDiagnostics'),[])
            self.assertEqual(len(self.calls(p,'getReleaseHistory')),1)
            self.assertEqual(p.evaluate('history.length'),entries)
            # Returning explicitly to Updates restores History and is the next legitimate read.
            route(p,'settings','updates')
            self.selected(p,'updates','history')
            expect(p.locator('#changelog-list')).to_contain_text('Fixture notes')
            self.assertEqual(len(self.calls(p,'getReleaseHistory')),2)

    def test_search_keeps_focus_in_automatic_detail_while_its_switch_is_disabled(self):
        with self.page(delay=True) as p:
            def search_automatic():
                p.keyboard.press('Control+k'); p.locator('#vm-global-search-input').fill('Automatic updates')
                p.locator('#vm-search-option-settings-automatic').click()
            search_automatic()
            self.selected(p,'maintenance','auto')
            toggle=p.locator('#toggle-auto-updates')
            expect(toggle).to_be_disabled()
            tab=p.locator('#vm-detail-tab-maintenance-auto')
            expect(tab).to_be_focused()
            p.evaluate('qa.power.release()')
            expect(toggle).to_be_enabled()
            expect(tab).to_be_focused()
            search_automatic()
            expect(toggle).to_be_focused()
            self.assertEqual(self.calls(p,'setAutoUpdateChecks'),[])
            self.assertEqual(self.calls(p,'getReleaseHistory'),[])

    def test_delayed_settings_do_not_move_or_activate_unhydrated_switches(self):
        for early in [False, True]:
            with self.subTest(injection_before_router=early), self.page(delay=not early,early=early) as p:
                route(p,'settings')
                route(p,'settings','maintenance')
                self.choose(p,'maintenance','auto')
                panel=p.locator('#vm-detail-panel-maintenance-auto')
                toggle=panel.locator('#toggle-auto-updates')
                silent=panel.locator('#toggle-silent-auto-updates')
                if not early:
                    expect(toggle).to_be_disabled()
                    expect(silent).to_be_disabled()
                    panel.locator('#pref-auto-updates-title').click()
                    self.assertEqual(self.calls(p,'setAutoUpdateChecks'), [])
                    p.evaluate('qa.power.release()')
                else:
                    self.assertTrue(p.evaluate("window.originalAuto===document.getElementById('toggle-auto-updates')"))
                expect(panel.locator('#pref-update-suspension')).to_have_count(1)
                for id in ['pref-auto-updates','pref-silent-auto-updates','pref-update-suspension']:
                    expect(p.locator('#'+id)).to_have_count(1)
                expect(toggle).to_be_enabled()
                expect(toggle).to_have_attribute('aria-checked','true')
                expect(silent).to_have_attribute('aria-checked','false')
                expect(panel.locator('#pref-auto-updates-sub')).to_contain_text('15')
                toggle.press('Space')
                expect(toggle).to_have_attribute('aria-checked','false')
                expect(silent).to_be_disabled()
                self.assertEqual(self.calls(p,'setAutoUpdateChecks'),[{'enabled':False}])
                panel.locator('#pref-silent-auto-updates').evaluate('n=>n.click()')
                self.assertEqual(self.calls(p,'setSilentAutoUpdates'),[])
                toggle.press('Enter')
                expect(silent).to_be_enabled()
                silent.press('Enter')
                self.assertEqual(self.calls(p,'setSilentAutoUpdates'),[{'enabled':True}])
                panel.locator('#update-suspend-days').select_option('5')
                panel.locator('#btn-suspend-updates').click()
                resume=panel.locator('#btn-resume-updates')
                expect(resume).to_be_visible()
                self.assertEqual(self.calls(p,'snoozeUpdate'),[{'minutes':7200}])
                # This setting changed on the host while the suspension dialog was open.
                # A CSS-only resume would leave the native switch's value and assistive state stale.
                p.evaluate('qa.power.nativeSilent(false)')
                expect(silent).to_have_attribute('aria-checked','true')
                resume.click()
                expect(resume).not_to_be_visible()
                expect(toggle).to_have_attribute('aria-checked','true')
                expect(silent).to_be_enabled()
                expect(silent).to_have_attribute('aria-checked','false')
                expect(silent).to_have_attribute('data-on','false')
                self.assertEqual(self.calls(p,'setAutoUpdateChecks'),[{'enabled':False},{'enabled':True},{'enabled':True}])
                expect(panel.locator('#update-suspension-status')).not_to_be_empty()
                p.evaluate("document.dispatchEvent(new CustomEvent('settingsloaded'))")
                expect(p.locator('#pref-update-suspension')).to_have_count(1)
                self.assertEqual(self.calls(p,'getReleaseHistory'),[])

    def test_search_reveals_focused_summary_even_for_a_long_real_history(self):
        with self.page(width=1000) as p:
            p.emulate_media(reduced_motion='reduce')
            p.evaluate('qa.power.longHistory()')
            route(p,'settings'); route(p,'settings','updates')
            self.choose(p,'updates','history')
            expect(p.locator('#changelog-list h4')).to_have_count(24)
            self.choose(p,'updates','current')
            p.keyboard.press('Control+k'); p.locator('#vm-global-search-input').fill('Changelog')
            p.locator('#vm-search-option-settings-changelog').click()
            summary=p.locator('#vm-changelog-summary')
            expect(summary).to_be_focused()
            self.assertTrue(summary.evaluate("""s=>{
                const r=s.getBoundingClientRect(), main=document.getElementById('main-content').getBoundingClientRect();
                return r.top >= main.top && r.bottom <= main.bottom;
            }"""))

    def test_channel_warning_has_one_request_even_if_a_second_change_fires_before_dismissal(self):
        with self.page() as p:
            route(p,'settings'); route(p,'settings','updates')
            channel=p.locator('#update-channel-select')
            channel.select_option('dev')
            expect(p.locator('#channel-warn-overlay')).to_be_visible()
            # A second native change must not leave two live confirm handlers.
            channel.evaluate("s=>{s.value='preview';s.dispatchEvent(new Event('change',{bubbles:true}))}")
            p.locator('#channel-warn-confirm').click()
            expect(channel).to_have_value('dev')
            self.assertEqual(self.calls(p,'setUpdateChannel'), [{'channel':'dev'}])
            expect(channel).to_be_focused()

    def test_real_palette_focus_and_channel_warning_contract(self):
        with self.page() as p:
            for term,id,target,group,key in [
                ('Information','settings-info','vm-info-heading','updates','info'),
                ('Changelog','settings-changelog','vm-changelog-summary','updates','history'),
                ('Diagnostics','settings-diagnostics','btn-export-diagnostics','maintenance','diagnostics'),
                ('Settings backup','settings-backup','btn-export-settings','maintenance','backup')]:
                p.keyboard.press('Control+k')
                p.locator('#vm-global-search-input').fill(term)
                p.locator('#vm-search-option-'+id).click()
                self.selected(p,group,key)
                expect(p.locator('#'+target)).to_be_focused()
            route(p,'settings','updates'); self.choose(p,'updates','current')
            channel=p.locator('#update-channel-select')
            for close in ['Escape','cancel','confirm']:
                channel.select_option('dev')
                expect(p.locator('#channel-warn-overlay')).to_be_visible()
                if close=='Escape': p.keyboard.press('Escape')
                else: p.locator('#channel-warn-'+close).click()
                expect(p.locator('#channel-warn-overlay')).not_to_be_visible()
                self.assertEqual(self.calls(p,'setUpdateChannel'), [{'channel':'dev'}] if close=='confirm' else [])
            expect(channel).to_have_value('dev')
            p.evaluate("qa.power.reject('setUpdateChannel')")
            channel.select_option('preview')
            p.locator('#channel-warn-confirm').click()
            expect(channel).to_have_value('dev')
            expect(p.locator('#update-channel-badge-text')).to_contain_text('Dev')
            self.assertEqual(len(self.calls(p,'setUpdateChannel')),2)
            p.locator('#btn-check-updates').click()
            expect(p.locator('#update-status')).to_have_text('Manual check complete')
            route(p,'settings','maintenance')
            self.choose(p,'maintenance','backup')
            p.locator('#btn-export-settings').click()
            expect(p.locator('#vm-backup-status')).to_contain_text('fixture.json')
            p.locator('#btn-import-settings').click()
            expect(p.locator('#vm-backup-status')).to_contain_text('cancel',ignore_case=True)
            self.choose(p,'maintenance','diagnostics')
            p.locator('#btn-export-diagnostics').click()
            expect(p.locator('#vm-diagnostics-status')).to_contain_text('fixture-report.txt')
            p.locator('#btn-open-logs').click()
            expect(p.locator('#vm-diagnostics-status')).to_contain_text('Fixture failure')
            expect(p.locator('#update-status')).to_have_text('Manual check complete')
            self.assertEqual(self.calls(p,'downloadUpdate'),[])

    def test_local_keyboard_does_not_change_outer_tabs_or_history(self):
        for width,battery in [(1280,True),(820,False)]:
            with self.subTest(width=width), self.page(width=width,battery=battery) as p:
                route(p,'settings'); route(p,'settings','maintenance')
                items=p.locator('[data-vm-detail-list="maintenance"]')
                rail=items.evaluate("e=>getComputedStyle(e).flexDirection")
                arrow='ArrowDown' if rail=='column' else 'ArrowRight'
                start=p.evaluate('({hash:location.hash,len:history.length})')
                p.locator('#vm-detail-tab-maintenance-backup').focus()
                for key,dest in [(arrow,'auto'),('End','diagnostics'),(arrow,'backup'),('Home','backup')]:
                    p.keyboard.press(key)
                    self.selected(p,'maintenance',dest)
                    expect(p.locator('#vm-detail-tab-maintenance-'+dest)).to_be_focused()
                self.assertEqual(p.evaluate('({hash:location.hash,len:history.length})'),start)
                DOM=p.evaluate("""() => ({ outer:[...document.querySelectorAll('[data-vm-subnav-target]')]
                  .filter(e=>e.getAttribute('aria-hidden')!=='true').length,
                  views:document.querySelectorAll('.vm-reorg-view').length,
                  duplicates:[...document.querySelectorAll('[id]')].map(e=>e.id).filter((x,i,a)=>a.indexOf(x)!==i) })""")
                self.assertEqual(DOM,{'outer':21 if battery else 20,'views':7,'duplicates':[]})


if __name__ == '__main__':
    unittest.main()

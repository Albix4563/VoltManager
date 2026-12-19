"""Startup and Settings in real Chromium via the simulated native bridge. Never accesses Windows startup."""
from contextlib import contextmanager
import os
from pathlib import Path
import re
import shutil
import unittest

from playwright.sync_api import expect, sync_playwright
from dashboard import open_context, route, wait
from selected_rail import actual_selection, geometry, reflow_selection

ROOT = Path(os.environ.get('VOLT_WWWROOT', Path(__file__).resolve().parents[2] / 'src/VoltManager/wwwroot')).resolve()
# Steps can delay or reject the next native reply without changing the app or any OS state.
WIRE = """window.createQaPowerFixture = ({send,settings}) => {
    const next = new Map(), pending = [];
    let inventory = {
        enabled: [{id:'a',name:'Alpha Reader',source:'Run',path:'C:/Reader/alpha.exe',enabled:true,isManaged:true},
                  {id:'c',name:'Gamma Notes',source:'Run',path:'C:/Work/notes.exe',enabled:true}],
        disabled: [{id:'b',name:'Beta Player',source:'UserFolder',path:'C:/Music/beta.exe',enabled:false}]
    };
    const defaults = {
        getStartupApps: () => inventory,
        getReleaseHistory: () => ({status:'ok',releases:Array.from({length:12}, (_,i) =>
            ({version:'2.0.'+i,notes:'Fixture release notes '+i}))}),
        pickStartupExecutable: () => ({path:null}),
        addStartupApp: () => ({success:false}), setStartupAppEnabled: () => ({success:false}), removeStartupApp: () => ({success:false}),
        setStartWithWindows: p=>({success:true,enabled:settings.startWithWindows=p.enabled}),
        setStartMaximized: p=>({success:true,enabled:settings.startMaximized=p.enabled}),
        setCloseToTray: p=>({success:true,enabled:settings.closeToTray=p.enabled}),
        setWidgetsMaster: p=>{settings.widgets.enabled=p.enabled;return settings.widgets;}
    };
    return {
        inventory: value => { inventory=value; }, next: (m,s) => next.set(m,s),
        release: () => pending.shift()(),
        handle(id,m,p) {
            if (!Object.hasOwn(defaults,m)) return false;
            const step=next.get(m) || {}; next.delete(m);
            const result=Object.hasOwn(step,'result')?step.result:defaults[m](p);
            const finish=()=>send({id,ok:!step.error,error:step.error,result});
            if (step.hold) pending.push(finish); else queueMicrotask(finish);
            return true;
        }
    };
};"""


class StartupSettings(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pw = sync_playwright().start()
        cls.browser = cls.pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_BIN') or shutil.which('chromium'))

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.pw.stop()

    @contextmanager
    def page(self, lang='it', width=1000, battery=False):
        ctx, page, errors = open_context(self.browser, ROOT, battery, width, 620, lang=lang, init=WIRE)
        try:
            page.goto('https://app.local/index.html')
            wait(page, '!!window.VoltUiReorg?.ready && !!window.__voltSettings')
            page.evaluate('document.fonts.ready')
            yield page
            self.assertEqual(errors, [])
            self.assertEqual(page.evaluate('qa.csp'), [])
        finally:
            ctx.close()

    def calls(self, p, method):
        return p.evaluate('m=>qa.calls.filter(([name])=>name===m).map(([,payload])=>payload)', method)

    def test_inventory_filter_removes_nonmatches_from_layout_keyboard_and_accessibility(self):
        for lang,width,heading in [('it',1000,'Applicazioni di avvio'), ('es',1440,'Aplicaciones de inicio')]:
            with self.subTest(lang=lang,width=width), self.page(lang,width) as p:
                route(p,'system-tools'); route(p,'system-tools','startup')
                root = p.locator('#vm-system-startup')
                cards = root.locator('.startup-card:visible')
                expect(cards).to_have_count(3)
                expect(root.get_by_role('heading', name=heading, exact=True)).to_be_visible()
                refresh = root.locator('#btn-refresh-startup-apps')
                name = refresh.get_attribute('aria-label')
                self.assertTrue(name and refresh.get_attribute('data-tooltip') == name)
                search = root.get_by_role('searchbox')
                search.fill('Alpha')  # One row in a still-visible category: CSS must honor card.hidden.
                expect(cards).to_have_count(1)
                expect(cards).to_contain_text('Alpha Reader')
                self.assertNotIn('Gamma Notes', root.aria_snapshot())
                p.locator('[data-toggle-startup-id="c"]').evaluate('e=>e.focus()')
                expect(search).to_be_focused()
                search.press('Tab'); expect(root.locator('#btn-add-startup-app')).to_be_focused()
                p.keyboard.press('Tab'); expect(root.locator('[data-toggle-startup-id="a"]')).to_be_focused()
                search.fill('MusiC')  # Find by command path, not just app name.
                expect(cards).to_have_count(1)
                expect(cards).to_contain_text('Beta Player')
                self.assertNotIn('Alpha Reader', root.aria_snapshot())
                # Hidden controls cannot take focus even with a direct focus request.
                p.locator('[data-toggle-startup-id="a"]').evaluate('e=>e.focus()')
                expect(search).to_be_focused()
                expect(root.locator('#startup-enabled-count')).to_have_text('2')
                expect(root.locator('#startup-disabled-count')).to_have_text('1')
                none = root.locator('#startup-filter-empty')
                search.fill('no-such-app')
                expect(cards).to_have_count(0)
                expect(none).to_be_visible()
                no_matches = ('Nessuna applicazione corrisponde alla ricerca.' if lang=='it'
                              else 'Ninguna aplicación coincide con la búsqueda.')
                expect(none).to_have_text(no_matches)
                self.assertNotIn('Beta Player', root.aria_snapshot())
                search.fill('')
                expect(none).to_be_hidden()
                expect(cards).to_have_count(3)
                p.evaluate('qa.power.inventory({enabled:[],disabled:[]})')
                refresh.click()
                expect(root.locator('#startup-enabled-count')).to_have_text('0')
                search.fill('nothing')
                empty = p.evaluate('I18n.feature("system","empty",I18n.getLang())')
                self.assertNotEqual(no_matches, empty)
                expect(none).to_have_text(empty)
                expect(root.locator('#startup-disabled-count')).to_have_text('0')
                self.assertEqual([x for x in self.calls(p,'getStartupApps') if x!={}], [])

    def test_read_loading_rejection_and_retry_not_reported_as_empty_even_if_typing(self):
        with self.page('es',1100) as p:
            route(p,'system-tools'); route(p,'system-tools','startup')
            root=p.locator('#vm-system-startup'); loc=root.locator
            count=loc('#startup-enabled-count')
            expect(count).to_have_text('2')
            p.evaluate('qa.power.next("getStartupApps",{hold:true,error:"QA_DENIED_READ"})')
            loc('#btn-refresh-startup-apps').click()
            loc('#startup-search').fill('no match')
            expect(count).to_have_text('--')
            expect(loc('#startup-filter-empty')).to_have_text('Cargando…')
            expect(loc('.startup-card:visible')).to_have_count(0)
            p.evaluate('qa.power.release()')
            expect(loc('#startup-status')).to_contain_text('QA_DENIED_READ')
            expect(loc('#startup-filter-empty')).to_be_hidden()
            loc('#startup-search').fill('alpha')
            expect(count).to_have_text('--')
            expect(loc('#startup-status')).to_contain_text('QA_DENIED_READ')
            loc('#btn-refresh-startup-apps').click()
            expect(count).to_have_text('2')
            expect(loc('.startup-card:visible')).to_have_count(1)
            expect(loc('#startup-status')).to_be_hidden()

    def test_a_late_refresh_cannot_undo_new_inventory_or_turn_a_bad_reply_into_zero_apps(self):
        with self.page('es',1000) as p:
            route(p,'system-tools'); route(p,'system-tools','startup')
            root=p.locator('#vm-system-startup'); loc=root.locator
            count=loc('#startup-enabled-count'); refresh=loc('#btn-refresh-startup-apps')
            expect(count).to_have_text('2')
            p.evaluate('qa.power.next("getStartupApps",{hold:true})')
            refresh.click()
            p.evaluate('qa.power.inventory({enabled:[],disabled:[]})')
            refresh.click()
            expect(count).to_have_text('0')
            p.evaluate('qa.power.release()')  # Old inventory had two enabled apps.
            expect(count).to_have_text('0')
            expect(loc('.startup-card:visible')).to_have_count(0)
            p.evaluate('qa.power.next("getStartupApps",{result:[]})')  # Not the native inventory shape.
            refresh.click()
            expect(count).to_have_text('--')
            expect(loc('#startup-status')).to_have_text('Las aplicaciones de inicio no están disponibles.')
            expect(loc('#startup-filter-empty')).to_be_hidden()

    def test_picker_denial_confirms_only_real_writes_and_leaves_feedback_in_startup(self):
        with self.page('it',1000) as p:
            route(p,'system-tools'); route(p,'system-tools','startup')
            root=p.locator('#vm-system-startup'); loc=root.locator
            add=loc('#btn-add-startup-app')
            add.click()
            self.assertEqual(self.calls(p,'pickStartupExecutable'), [{}])
            self.assertEqual(self.calls(p,'addStartupApp'), [])
            inventory_reads=len(self.calls(p,'getStartupApps'))
            p.evaluate('qa.power.next("pickStartupExecutable",{result:{path:"C:/Demo.exe"}})')
            p.evaluate('qa.power.next("addStartupApp",{result:{success:false,message:"QA_DENIED_ADD"}})')
            p.clock.install()
            add.click()
            expect(loc('#startup-status')).to_contain_text('QA_DENIED_ADD')
            p.clock.fast_forward(5000)
            expect(loc('#startup-status')).to_be_visible()
            self.assertEqual(self.calls(p,'addStartupApp'), [{'path':'C:/Demo.exe'}])
            self.assertEqual(len(self.calls(p,'getStartupApps')), inventory_reads)
            btn = loc('[data-toggle-startup-id="a"]')
            p.evaluate('qa.power.next("setStartupAppEnabled",{error:"QA_DENIED_TOGGLE"})')
            btn.click()
            expect(loc('#startup-status')).to_contain_text('QA_DENIED_TOGGLE')
            expect(btn).to_have_attribute('aria-pressed','true')
            self.assertEqual(self.calls(p,'setStartupAppEnabled'), [{'id':'a','enabled':False}])
            rm = loc('[data-remove-startup-id="a"]')
            p.evaluate('qa.power.next("removeStartupApp",{error:"QA_DENIED_REMOVE"})')
            rm.click()
            expect(loc('#startup-status')).to_contain_text('QA_DENIED_REMOVE')
            expect(loc('#startup-enabled-count')).to_have_text('2')
            expect(p.locator('#system-status')).to_have_text('')
            p.evaluate('qa.power.next("removeStartupApp",{result:{success:true}})')
            p.evaluate('qa.power.inventory({enabled:[],disabled:[]})')
            rm.click()
            expect(loc('#startup-enabled-count')).to_have_text('0')
            self.assertEqual(self.calls(p,'removeStartupApp'), [{'id':'a'},{'id':'a'}])
            self.assertEqual(len(self.calls(p,'getStartupApps')), inventory_reads+1)

    def test_general_and_catalog_switches_take_one_native_action_per_keypress(self):
        for lang,width in [('it',1000),('es',1440)]:
            with self.subTest(lang=lang,width=width), self.page(lang,width) as p:
                route(p,'settings')
                for suffix,method in [('autostart','setStartWithWindows'), ('start-maximized','setStartMaximized'),
                                      ('tray','setCloseToTray')]:
                    switch=p.locator('#toggle-'+suffix)
                    expect(switch).to_have_role('switch')
                    label = switch.evaluate('e=>document.getElementById(e.getAttribute("aria-labelledby")).innerText')
                    expect(switch).to_have_accessible_name(label)
                    expect(switch).to_have_accessible_description(re.compile(r'\S'))
                    old=switch.get_attribute('aria-checked')=='true'
                    switch.focus()
                    for key,state in [('Enter',not old),('Space',old)]:
                        p.keyboard.press(key)
                        expect(switch).to_be_focused()
                        expect(switch).to_have_attribute('aria-checked',str(state).lower())
                        expect(switch).to_have_attribute('data-on',str(state).lower())
                    self.assertEqual(self.calls(p,method), [{'enabled':not old},{'enabled':old}])
                route(p,'widgets')
                switch=p.locator('#toggle-widgets-master')
                expect(switch).to_have_role('switch')
                expect(switch).to_have_accessible_name(re.compile(r'\S'))
                switch.press('Space'); expect(switch).to_have_attribute('aria-checked','false')
                switch.press('Enter'); expect(switch).to_have_attribute('aria-checked','true')
                self.assertEqual(self.calls(p,'setWidgetsMaster'), [{'enabled':False},{'enabled':True}])
                filters=p.locator('.vm-widget-filters')
                expect(filters).to_have_role('group')
                for state in ('disabled','active','all'):
                    button=filters.locator('[data-widget-filter="'+state+'"]')
                    button.press('Enter')
                    expect(button).to_have_attribute('aria-pressed','true')
                    expect(filters.locator('[aria-pressed=true]')).to_have_count(1)
                    expect(filters.locator('[aria-selected]')).to_have_count(0)
                self.assertIsNone(p.locator('#vm-widget-filter-empty button').get_attribute('aria-pressed'))

    def test_settings_tab_reveals_label_only_inside_rail(self):
        for lang in ('it','es'):
            for width in (1000,1100):
                with self.subTest(lang=lang,width=width), self.page(lang,width) as p:
                    before,after=actual_selection(p,'settings','updates')
                    self.assertLessEqual(after,1)
                    tabs=p.locator('[data-vm-subnav-group="settings"]')
                    p.keyboard.press('ArrowLeft')
                    expect(tabs.nth(2)).to_be_focused()
                    p.keyboard.press('ArrowRight')
                    expect(tabs.last).to_be_focused()
                    self.assertLessEqual(max(reflow_selection(p,'settings','updates','#btn-check-updates')),1)
                    # Current updates now fit without scrolling. Use real release entries in the
                    # history detail so this still tests a nonzero scroll, not a clamped zero.
                    p.locator('#vm-detail-tab-updates-history').click()
                    expect(p.locator('#changelog-list h4')).to_have_count(12)
                    tabs.last.evaluate('e=>e.parentElement.scrollLeft=0')
                    p.locator('#main-content').evaluate('e=>e.scrollTop=150')
                    self.assertEqual(geometry(tabs.last)['main'],150)
                    tabs.last.evaluate('e=>e.focus({preventScroll:true})')
                    self.assertEqual(geometry(tabs.last)['main'],150)
                    self.assertLessEqual(geometry(tabs.last)['clip'],1)

    def test_repeated_battery_capability_preserves_single_roving_tab_and_focus(self):
        with self.page('es',1100,True) as p:
            route(p,'monitoring'); route(p,'monitoring','hardware')
            nav=p.locator('[data-vm-subnav="monitoring"]')
            focus=nav.locator('[aria-selected=true]')
            focus.focus()
            for selected in ('hardware','battery'):
                route(p,'monitoring',selected)
                p.evaluate('document.dispatchEvent(new CustomEvent("systeminfoloaded",{detail:{hasBattery:true}}))')
                expect(nav.locator('button[tabindex="0"]')).to_have_count(1)
                expect(nav.locator('[aria-selected=true]')).to_be_focused()


if __name__ == '__main__':
    unittest.main()

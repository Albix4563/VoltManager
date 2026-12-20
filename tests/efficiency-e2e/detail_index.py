"""Rendered detail navigation in the shipped document. Only the native boundary is simulated."""
from contextlib import contextmanager
import os
from pathlib import Path
import shutil
import unittest
from urllib.parse import quote

from playwright.sync_api import expect, sync_playwright
from dashboard import HERE, open_context, route, wait
from tray_route import SHELL

ROOT = Path(os.environ.get('VOLT_WWWROOT', HERE.parents[1] / 'src/VoltManager/wwwroot')).resolve()
HOST = (HERE / 'power-host.js').read_text() + '\n' + (HERE / 'consistency-host.js').read_text()
# Delay just the native capability reply without losing the rich, independently
# available plan data. "Unknown" is not synonymous with a confirmed desktop.
HOLD_INFO = """
const baseDetailFixture = window.createQaPowerFixture;
window.createQaPowerFixture = env => {
  const parent = baseDetailFixture(env), pending = [];
  let held = true;
  return {...parent, confirmBattery(hasBattery) {
    held = false;
    pending.splice(0).forEach(id => env.send({id, ok:true, result:{hasBattery}}));
  }, handle(id, method, payload) {
    if (held && method === 'getSystemInfo') { pending.push(id); return true; }
    return parent.handle(id, method, payload);
  }};
};
"""
# Allow only reads named by the native contract. An unexpected new method must
# fail these navigation-only checks; a list of forbidden write prefixes could miss it.
UNEXPECTED_CALLS = """qa.calls.filter(([m])=>!m.startsWith('get') &&
  !['listPowerPlans','checkDefaultPlans','findExtraPlans','bridge.ping'].includes(m))"""

# Ordered keys are also the keyboard traversal and the default (two-part) route contract.
GROUPS = {
    'advanced': ('power-plans', ('cpu', 'devices', 'cleanup')),
    'gaming': ('automations', ('detection', 'rules', 'idle')),
    'general': ('settings', ('window', 'interface', 'shortcuts')),
    'source': ('power-plans', ('screen', 'battery')),
}


def calls(p, method):
    return p.evaluate('m=>qa.calls.filter(([name])=>name===m).map(([,value])=>value)', method)


def resumed(token):
    return SHELL + '&resume=' + quote(token, safe='')


def choose(p, group, key):
    p.locator(f'#vm-detail-tab-{group}-{key}').click()
    expect(p.locator(f'#vm-detail-panel-{group}-{key}')).to_be_visible()


class DetailIndex(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pw = sync_playwright().start()
        cls.browser = cls.pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_BIN') or shutil.which('chromium'))

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.pw.stop()

    @contextmanager
    def page(self, *, battery=True, init=HOST, width=1100, lang='en', url=SHELL):
        ctx, p, errors = open_context(self.browser, ROOT, battery, width, 760, lang=lang, init=init)
        try:
            p.goto(url, wait_until='domcontentloaded')
            wait(p, 'window.VoltUiReorg?.ready && !!window.__voltSettings')
            yield p
            self.assertEqual(errors, [])
            self.assertEqual(p.evaluate('qa.csp'), [])
        finally:
            ctx.close()

    def test_four_live_indexes_reach_every_detail_without_writing(self):
        with self.page() as p:
            for group, (view, keys) in GROUPS.items():
                route(p, view)
                route(p, view, group)
                root = p.locator(f'#vm-panel-{view}-{group}')
                index = root.locator(f'[data-vm-detail-list="{group}"]')
                expect(index).to_have_role('tablist')
                expect(index).not_to_have_accessible_name('')
                tabs = index.get_by_role('tab')
                self.assertEqual(tabs.evaluate_all('(xs)=>xs.map(t=>t.id)'), [f'vm-detail-tab-{group}-{key}' for key in keys])
                for key in keys:
                    choose(p, group, key)
                    active = root.locator('[role=tab][aria-selected=true]')
                    expect(active).to_have_count(1)
                    expect(active).to_have_attribute('tabindex', '0')
                    expect(active).to_have_attribute('aria-controls', f'vm-detail-panel-{group}-{key}')
                    expect(root.locator('[data-vm-detail-panel]:visible')).to_have_count(1)
                    expect(root.locator(f'#vm-detail-panel-{group}-{key}')).to_have_attribute('aria-labelledby', f'vm-detail-tab-{group}-{key}')
                    expected = f'{view}/{group}' + ('' if key == keys[0] else '/'+key)
                    self.assertEqual(p.evaluate('qa.checkpoints.at(-1)'), expected)
            self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])


    def test_screen_selects_fit_their_cards_without_covering_their_labels(self):
        for lang in ('it', 'en', 'es', 'zh'):
            with self.page(lang=lang, url=resumed('power-plans/source')) as p:
                expect(p.locator('#power-brightness-dc')).to_be_enabled()
                expect(p.locator('html')).to_have_attribute('lang', lang)
                rows = p.locator('#power-timeout-fields .power-timeout-side:visible')
                expect(rows).to_have_count(6)
                p.evaluate('document.fonts.ready')
                for width in (320, 390, 784, 920, 1000, 1100, 1366):
                    with self.subTest(lang=lang, width=width):
                        p.set_viewport_size({'width':width, 'height':760})
                        failures = rows.evaluate_all("""rows => rows.flatMap(row => {
                            const field = row.querySelector('select');
                            const select = field.getBoundingClientRect();
                            const card = row.closest('.power-timeout-card').getBoundingClientRect();
                            const label = row.querySelector('.power-timeout-side-label').getBoundingClientRect();
                            const outside = [select,label].some(r => r.left < Math.max(card.left,0)-1 ||
                                r.right > Math.min(card.right,innerWidth)+1);
                            const overlap = Math.min(select.right,label.right)-Math.max(select.left,label.left)>1 &&
                                Math.min(select.bottom,label.bottom)-Math.max(select.top,label.top)>1;
                            return outside || overlap ? [field.id] : [];
                        })""")
                        self.assertEqual(failures, [], 'select or label overflows its card or overlaps its sibling')
                        # Pointer actionability without changing the native setting.
                        p.locator('#power-timeout-sleep-ac').click(trial=True)
                self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])

    def test_index_and_search_show_one_bundled_glyph_per_icon(self):
        with self.page(width=1366, url=resumed('settings/general')) as p:
            def assert_glyphs(icons):
                for icon in icons.all():
                    text, width, em = icon.evaluate("""node => {
                        const range = document.createRange();
                        range.selectNodeContents(node);
                        return [node.textContent, range.getBoundingClientRect().width,
                            parseFloat(getComputedStyle(node).fontSize)];
                    }""")
                    self.assertAlmostEqual(width, em, delta=1, msg=f'{text} did not shape to a single icon')

            p.evaluate('document.fonts.ready')
            tabs = p.locator('[data-vm-detail-list="general"] .material-symbols-outlined')
            expect(tabs).to_have_count(3)
            assert_glyphs(tabs)
            wait(p, '!!window.VoltGlobalSearch')
            p.keyboard.press('Control+k')
            label = p.evaluate("VoltGlobalSearch.localizedCatalog().find(e=>e.id==='settings-shortcuts').label")
            p.locator('#vm-global-search-input').fill(label)
            result = p.locator('#vm-search-option-settings-shortcuts .vm-search-option__icon')
            expect(result).to_be_visible()
            assert_glyphs(result)

    def test_committed_nondefault_restores_a_fresh_document_with_no_intermediate_checkpoint(self):
        for group, (view, keys) in GROUPS.items():
            for key in keys[1:]:
                token = f'{view}/{group}/{key}'
                with self.subTest(token=token), self.page(url=resumed(token)) as p:
                    expect(p.locator(f'#vm-detail-panel-{group}-{key}')).to_be_visible()
                    self.assertEqual(p.evaluate('qa.checkpoints'), ['mounted:' + token])
                    self.assertNotIn('resume=', p.evaluate('location.search'))
                    self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])

    def test_keyboard_stays_in_current_group_and_emits_only_the_final_checkpoint(self):
        for width, lang in ((390, 'es'), (1366, 'it')):
            with self.subTest(width=width, lang=lang), self.page(width=width, lang=lang) as p:
                route(p, 'settings')
                root = p.locator('[data-vm-detail-list="general"]')
                orientation = root.evaluate('e=>getComputedStyle(e).flexDirection')
                arrow = 'ArrowDown' if orientation == 'column' else 'ArrowRight'
                expect(root).to_have_attribute('aria-orientation', 'vertical' if orientation == 'column' else 'horizontal')
                initial = p.evaluate('({hash:location.hash, length:history.length})')
                p.locator('#vm-detail-tab-general-window').focus()
                for key, selected in ((arrow, 'interface'), ('End', 'shortcuts'), (arrow, 'window'), ('Home', 'window')):
                    p.keyboard.press(key)
                    expect(p.locator('#vm-detail-tab-general-'+selected)).to_be_focused()
                    expect(p.locator('#vm-detail-panel-general-'+selected)).to_be_visible()
                    expect(p.locator('#vm-tab-settings-general')).to_have_attribute('aria-selected', 'true')
                self.assertEqual(initial, p.evaluate('({hash:location.hash, length:history.length})'))
                self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])

    def test_hidden_editors_do_not_read_and_their_controls_keep_identity(self):
        with self.page(url=resumed('power-plans/advanced/cleanup')) as p:
            cleanup = p.locator('#btn-clean-extra-plans')
            expect(cleanup).to_be_visible()
            # Real bridge events delivered while the cleanup action, not an editor, is visible.
            p.evaluate("qa.post('activePlanChanged',{guid:'plan-a',name:'Editing'})")
            self.assertEqual(calls(p, 'getPlanParameters'), [])
            choose(p, 'advanced', 'devices')
            device = p.locator('#adv-pcieLinkState-ac')
            expect(device).to_be_visible()
            expect(device).to_have_value('1')
            original = device.element_handle()
            count = len(calls(p, 'getPlanParameters'))
            self.assertGreater(count, 0)
            choose(p, 'advanced', 'cpu')
            expect(p.locator('#adv-processorMin-ac')).to_have_value('17')
            choose(p, 'advanced', 'devices')
            self.assertTrue(device.evaluate('(e,original)=>e===original && original.isConnected', original))
            self.assertEqual(len(calls(p, 'getPlanParameters')), count, 'CPU and Devices share the same parameter snapshot')
            self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])
            device.select_option('2')
            self.assertEqual(calls(p, 'setPlanParameter'), [{'planGuid':'plan-a','settingKey':'pcieLinkState','acValue':2,'dcValue':2}])
        with self.page(url=resumed('power-plans/source/battery')) as p:
            expect(p.locator('#toggle-power-source-plan-home')).to_be_visible()
            self.assertEqual(calls(p, 'getPlanTimeouts'), [])
            choose(p, 'source', 'screen')
            select = p.locator('#power-timeout-display-ac')
            expect(select).to_have_value('300')
            expect(p.locator('#power-timeout-sleep-ac')).to_be_visible()
            original = select.element_handle()
            choose(p, 'source', 'battery')
            count = len(calls(p, 'getPlanTimeouts'))
            p.evaluate("qa.post('activePlanChanged',{guid:'plan-a',name:'Editing'})")
            self.assertEqual(len(calls(p, 'getPlanTimeouts')), count)
            choose(p, 'source', 'screen')
            expect(select).to_be_enabled()
            self.assertTrue(select.evaluate('(e,original)=>e===original && original.isConnected', original))
            self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])
            select.select_option('600')
            self.assertEqual(calls(p, 'setPlanParameter'), [{'planGuid':'plan-a','settingKey':'displayTimeout','acValue':600,'dcValue':120}])

    def select_search_result(self, p, result):
        wait(p,'!!window.VoltGlobalSearch')
        p.keyboard.press('Control+k')
        expect(p.locator('#vm-global-search-input')).to_be_focused()
        label = p.evaluate('id=>VoltGlobalSearch.localizedCatalog().find(e=>e.id===id)?.label', result)
        self.assertTrue(label, f'{result} absent from localized search catalog')
        p.locator('#vm-global-search-input').fill(label)
        p.locator('#vm-search-option-'+result).click()

    def test_search_reveals_original_control_and_never_uses_it(self):
        with self.page(lang='it', url=resumed('power-plans/advanced/cleanup')) as p:
            # Warm the cleanup command handler (not a parameter editor). Before
            # that handler is bound, the correct focus fallback is the local tab.
            expect(p.locator('#btn-clean-extra-plans')).to_be_enabled()
            route(p, 'overview')
            initial = p.evaluate('history.length')
            for result, group, detail, focus in [
                ('advanced-cleanup','advanced','cleanup','#btn-clean-extra-plans'),
                ('advanced-devices','advanced','devices','#adv-pcieLinkState-ac'),
                ('source-battery','source','battery','#toggle-power-source-plan-home'),
                ('power-timeouts','source','screen','#power-timeout-display-ac'),
                ('gaming-detection','gaming','detection','#heavy-app-target-plan'),
                ('gaming-rules','gaming','rules','.heavy-rules-add[data-list="always"]'),
                ('protections','gaming','idle','#idle-minutes-input'),
                ('settings-interface','general','interface','#animation-level-select'),
                ('settings-shortcuts','general','shortcuts','#toggle-global-hotkeys'),
                ('settings-autostart','general','window','#toggle-autostart'),
            ]:
                with self.subTest(result=result):
                    if result == 'advanced-devices':
                        # An unhydrated editor intentionally focuses its tab; the
                        # separate delayed-read case checks that fallback. Here
                        # require focus on the hydrated, real control.
                        choose(p, 'advanced', 'devices')
                        expect(p.locator(focus)).to_be_enabled()
                    self.select_search_result(p,result)
                    expect(p.locator(f'#vm-detail-panel-{group}-{detail}')).to_be_visible()
                    expect(p.locator(focus)).to_be_focused()
                    if result == 'advanced-cleanup': self.assertEqual(calls(p,'getPlanParameters'), [])
            self.assertEqual(p.evaluate('history.length'), initial)
            self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])

    def test_search_does_not_claim_or_later_steal_focus_for_a_delayed_editor(self):
        with self.page() as p:
            p.evaluate("consistencyHost.next('getPlanParameters','hold')")
            self.select_search_result(p,'advanced-devices')
            wait(p,"consistencyHost.held('getPlanParameters')")
            tab = p.locator('#vm-detail-tab-advanced-devices')
            field = p.locator('#adv-pcieLinkState-ac')
            expect(tab).to_be_focused()
            expect(field).to_be_disabled()
            # Focus somewhere else before the host reply. No delayed focus callback may steal it.
            p.locator('#vm-tab-power-plans-advanced').focus()
            p.evaluate("consistencyHost.release('getPlanParameters')")
            expect(field).to_be_enabled()
            expect(p.locator('#vm-tab-power-plans-advanced')).to_be_focused()
            self.select_search_result(p,'advanced-devices')
            expect(field).to_be_focused()
            self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])

    def test_unknown_capability_does_not_expose_a_rail_or_steal_an_explicit_destination(self):
        for result, action in ((False,'stay'), (True,'stay'), (True,'focus-screen'), (True,'scheduler')):
            with self.subTest(result=result, action=action), self.page(
                    url=resumed('power-plans/source/battery'), init=HOST+'\n'+HOLD_INFO) as p:
                html = p.locator('html')
                expect(html).to_have_attribute('data-vm-has-battery','unknown')
                expect(p.locator('[data-vm-detail-list="source"]')).to_be_hidden()
                expect(p.locator('#toggle-power-source-plan-home')).to_be_hidden()
                display = p.locator('#power-timeout-display-ac')
                expect(display).to_be_visible()
                expect(p.locator('#power-timeout-sleep-ac')).to_be_visible()
                if action == 'scheduler':
                    p.evaluate("qa.post('dashboardOpenScheduler',{})")
                    expect(p.locator('#vm-panel-automations-scheduled')).to_be_visible()
                elif action == 'focus-screen':
                    display.focus()
                    expect(display).to_be_focused()
                p.evaluate('v=>qa.power.confirmBattery(v)',result)
                expect(html).to_have_attribute('data-vm-has-battery',str(result).lower())
                if action == 'scheduler':
                    expect(p.locator('#vm-panel-automations-scheduled')).to_be_visible()
                    self.assertEqual(p.evaluate('qa.checkpoints.at(-1)'), 'automations/scheduled')
                elif result and action == 'stay':
                    expect(p.locator('#vm-detail-panel-source-battery')).to_be_visible()
                    expect(p.locator('#toggle-power-source-plan-home')).to_be_visible()
                else:
                    expect(display).to_be_visible()
                    expect(p.locator('#power-timeout-sleep-ac')).to_be_visible()
                    expect(p.locator('[data-vm-detail-list="source"]')).to_be_visible(visible=result)
                    self.assertEqual(p.evaluate('qa.checkpoints.at(-1).replace(/^mounted:/,"")'), 'power-plans/source')
                    if action == 'focus-screen': expect(display).to_be_focused()
                self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])

    def test_guided_tour_reveals_its_real_target_from_remembered_shortcuts(self):
        not_completed = """const baseTourFixture=window.createQaPowerFixture;
          window.createQaPowerFixture=env=>{env.settings.tourCompleted=false;return baseTourFixture(env);};"""
        with self.page(init=HOST+'\n'+not_completed, url=resumed('settings/general/shortcuts')) as p:
            expect(p.locator('#vm-detail-panel-general-shortcuts')).to_be_visible()
            title=p.locator('.vm-tour-pop__title-text')
            expect(title).to_be_visible()
            expected=p.evaluate("I18n.t('tour_settings_title')")
            for _ in range(24):
                if title.inner_text()==expected: break
                p.keyboard.press('ArrowRight')
            expect(title).to_have_text(expected)
            expect(p.locator('#vm-detail-panel-general-interface')).to_be_visible()
            expect(p.locator('#pref-show-tour')).to_be_visible()
            # A centered fallback tooltip over a hidden row is not a successful step.
            wait(p,"""() => {
              const r=document.getElementById('pref-show-tour').getBoundingClientRect();
              const h=document.querySelector('.vm-tour-hole').getBoundingClientRect();
              return r.width>0 && r.height>0 && h.left<=r.left && h.right>=r.right &&
                     h.top<=r.top && h.bottom>=r.bottom && h.width-r.width<=20;
            }""")
            self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])

    def test_manual_gaming_control_and_general_preferences_keep_their_handlers(self):
        with self.page() as p:
            manual = p.locator('#pref-gaming-mode-home').element_handle()
            route(p, 'automations'); route(p, 'automations', 'gaming')
            buttons = ['toggle-gaming-mode-home', 'toggle-heavy-main', 'toggle-idle-main']
            for key in GROUPS['gaming'][1]:
                choose(p, 'gaming', key)
                self.assertTrue(p.evaluate("""ids=>{
                    const list=document.querySelector('[data-vm-detail-list="gaming"]');
                    const ordered=[...ids.map(id=>document.getElementById(id)),list];
                    return ordered.every((n,i)=>n.checkVisibility() &&
                      (!i || ordered[i-1].compareDocumentPosition(n)&Node.DOCUMENT_POSITION_FOLLOWING))
                }""", buttons))
            self.assertTrue(p.locator('#pref-gaming-mode-home').evaluate('(m,original)=>m===original', manual))
            self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])
            p.locator('#toggle-gaming-mode-home').press('Enter')
            expect(p.locator('#toggle-gaming-mode-home')).to_be_checked()
            self.assertEqual(calls(p,'setGamingMode'), [{'enabled':True}])
            route(p, 'settings'); route(p, 'settings', 'general')
            toggle = p.locator('#toggle-autostart')
            original = toggle.element_handle()
            choose(p,'general','interface')
            expect(p.locator('#animation-level-select')).to_be_visible()
            choose(p,'general','shortcuts')
            expect(p.locator('#pref-global-hotkeys input[data-hotkey-field]:visible')).to_have_count(5)
            choose(p,'general','window')
            self.assertTrue(toggle.evaluate('(n,original)=>n===original',original))
            toggle.press('Space')
            expect(toggle).to_be_checked()
            self.assertEqual(calls(p,'setStartWithWindows'), [{'enabled':True}])


if __name__ == '__main__':
    unittest.main()

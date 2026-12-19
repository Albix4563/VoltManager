"""Exercise the shipped schedule UI, real bridge and router in Chromium; never a live OS host.

Run: python tests/efficiency-e2e/scheduled_actions.py -v [ScheduledActions.test_...]
Set CHROMIUM_BIN to select another Chromium or VOLT_WWWROOT to replay a baseline.
"""
import os
import shutil
import unittest
from pathlib import Path

from playwright.sync_api import expect, sync_playwright
from dashboard import open_context, route, wait

ROOT = Path(os.environ.get('VOLT_WWWROOT', Path(__file__).resolve().parents[2] / 'src/VoltManager/wwwroot')).resolve()
IDLE = {'enabled': False, 'mode': 'Daily', 'action': 'Shutdown', 'dailyTime': '23:00'}
DAILY = {'enabled': True, 'mode': 'Daily', 'action': 'Restart', 'dailyTime': '23:47', 'executeAtUtc': None}

# Use only the audit fixture's native WebView2 boundary. Keep the *actual* bridge byte for byte.
# Hold every relevant call so the test alone determines the order of pushes, replies and errors.
WIRE = """window.createQaPowerFixture = ({send}) => {
    const pending = [];
    return {
        handle(id, method) {
            if (!['getScheduledPowerAction','schedulePowerAction','cancelScheduledPowerAction','executePowerAction'].includes(method)) return false;
            pending.push({id,method});
            return true;
        },
        reply(method, result, error) {
            const index = pending.findIndex(r => r.method === method);
            if (index === -1) throw Error(`No outstanding ${method}`);
            const {id} = pending.splice(index, 1)[0];
            send({id, ok:!error, error, result});
        }
    };
};"""


class ScheduledActions(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pw = sync_playwright().start()
        cls.browser = cls.pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_BIN') or shutil.which('chromium'))

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.pw.stop()

    def setUp(self):
        zone = 'Europe/Rome' if self._testMethodName == 'test_absolute_relative_timestamp_uses_local_day_not_utc' else 'UTC'
        self.context, self.p, self.errors = open_context(self.browser, ROOT, False, 1000, 620, init=WIRE, timezone_id=zone)
        self.p.goto('https://app.local/index.html')
        wait(self.p, '!!window.VoltUiReorg?.ready && !!window.__voltSettings')
        self.nav()
        self.el = self.p.locator
        self.p.set_default_timeout(1800)
        expect.set_options(timeout=1800)

    def tearDown(self):
        self.context.close()
        self.assertEqual(self.errors, [])

    def nav(self):
        route(self.p, 'automations')
        route(self.p, 'automations', 'scheduled')

    def reply(self, method, result=None, error=None):
        self.p.evaluate('([method,state,error])=>qa.power.reply(method,state,error)', [method, result, error])

    def send(self, state):
        self.p.evaluate('state=>qa.post("scheduledPowerActionChanged",state)', state)

    def calls(self, method):
        return self.p.evaluate('name => qa.calls.filter(([m])=>m===name).map(x=>x[1])', method)

    def active(self, state=DAILY):
        self.reply('getScheduledPowerAction', state)
        expect(self.el('#schedule-active')).to_be_visible()

    def idle(self):
        self.reply('getScheduledPowerAction', IDLE)

    def mode(self, name):
        self.el(f'#schedule-mode-tabs [data-mode={name}]').click()

    def preset(self, value):
        self.el(f'#schedule-presets [data-minutes="{value}"]').click()

    def check_daily(self):
        expect(self.el('#schedule-active-text')).to_have_text('Restart')
        expect(self.el('#schedule-active-when')).to_contain_text('Daily')
        expect(self.el('#schedule-active-when')).to_contain_text('23:47')

    def compose_sleep_draft(self):
        self.preset('custom')
        self.el('#scheduled-power-action').select_option('sleep')
        self.el('#schedule-custom-hours').fill('2')
        self.el('#schedule-custom-minutes').fill('19')

    def check_sleep_draft(self):
        expect(self.el('#schedule-editor')).to_be_visible()
        expect(self.el('#schedule-tab-relative')).to_have_attribute('aria-selected', 'true')
        expect(self.el('#schedule-presets [aria-pressed=true]')).to_have_attribute('data-minutes', 'custom')
        expect(self.el('#scheduled-power-action')).to_have_value('sleep')
        expect(self.el('#schedule-custom-hours')).to_have_value('2')
        expect(self.el('#schedule-custom-minutes')).to_have_value('19')

    def test_tray_action_during_new_draft_discard_does_not_change_tray_action(self):
        self.idle()
        self.compose_sleep_draft()
        self.send(IDLE)  # A repeated snapshot is not a request to reset the form.
        self.send(DAILY)
        self.check_daily()
        self.check_sleep_draft()
        expect(self.el('#schedule-custom-minutes')).to_be_focused()
        self.p.evaluate("I18n.setLang('it')")
        self.send(DAILY)
        self.check_sleep_draft()
        expect(self.el('#schedule-active-when')).to_have_text('Ogni giorno · 23:47')
        expect(self.el('#btn-schedule-action')).to_have_text('Sostituisci azione')
        expect(self.el('#btn-discard-schedule')).to_have_text('Scarta modifiche')
        self.el('#btn-discard-schedule').click()
        expect(self.el('#schedule-editor')).to_be_hidden()
        expect(self.el('#btn-edit-schedule')).to_be_focused()
        self.p.evaluate("I18n.setLang('en')")
        self.check_daily()
        self.el('#btn-edit-schedule').click()
        expect(self.el('#scheduled-power-action')).to_have_value('restart')
        expect(self.el('#scheduled-power-time')).to_have_value('23:47')
        self.assertFalse(self.calls('schedulePowerAction') or self.calls('cancelScheduledPowerAction'))

    def test_tray_action_during_new_draft_failed_then_confirmed_atomic_replace(self):
        self.idle()
        self.compose_sleep_draft()
        self.send(DAILY)
        self.check_sleep_draft()
        self.assertEqual(self.calls('schedulePowerAction'), [])
        submit = self.el('#btn-schedule-action')
        expect(submit).to_have_text('Replace action')
        payload = {'mode':'relative', 'action':'sleep', 'delayMinutes':139}
        submit.click()
        self.assertEqual(self.calls('schedulePowerAction'), [payload])
        self.reply('schedulePowerAction', error='Fixture: change rejected')
        expect(self.el('#schedule-feedback')).to_contain_text('Fixture: change rejected')
        self.check_daily()
        self.check_sleep_draft()
        expect(submit).to_be_focused()
        submit.click()
        target = self.p.evaluate('() => new Date(Date.now()+139*60000).toISOString()')
        result = {'enabled':True, 'mode':'Relative', 'action':'Sleep', 'delayMinutes':139, 'executeAtUtc':target}
        self.send(result)
        self.reply('schedulePowerAction', result)
        expect(self.el('#schedule-editor')).to_be_hidden()
        expect(self.el('#schedule-active-text')).to_have_text('Sleep')
        expect(self.el('#btn-edit-schedule')).to_be_focused()
        self.assertEqual(self.calls('schedulePowerAction'), [payload, payload])
        self.assertEqual(self.calls('cancelScheduledPowerAction'), [])

    def test_external_clear_and_late_initial_read_keep_new_draft_but_not_old_timer(self):
        # A draft can be composed while reading the initial host state, but cannot be sent.
        self.compose_sleep_draft()
        expect(self.el('#btn-schedule-action')).to_be_disabled()
        self.send(DAILY)
        self.reply('getScheduledPowerAction', IDLE)
        self.check_daily()
        self.check_sleep_draft()
        self.el('#btn-discard-schedule').focus()
        self.send(IDLE)
        expect(self.el('#schedule-active')).not_to_be_in_viewport()
        expect(self.el('#btn-discard-schedule')).to_be_hidden()
        expect(self.el('#btn-schedule-action')).to_have_text('Schedule action')
        expect(self.el('#scheduled-power-action')).to_be_focused()
        self.check_sleep_draft()
        self.send({**DAILY, 'dailyTime':'08:15'})
        expect(self.el('#schedule-active-when')).to_contain_text('08:15')
        self.check_sleep_draft()
        self.assertFalse(self.calls('schedulePowerAction') or self.calls('cancelScheduledPowerAction'))

    def test_untouched_reverted_and_host_seeded_fields_are_not_new_drafts(self):
        self.idle()
        self.mode('daily'); self.mode('relative')
        self.preset('45'); self.preset('30')
        self.el('#scheduled-power-action').select_option('sleep')
        self.el('#scheduled-power-action').select_option('shutdown')
        self.send(DAILY)
        self.check_daily()
        expect(self.el('#schedule-editor')).to_be_hidden()
        expect(self.el('#btn-edit-schedule')).to_be_focused()
        self.el('#btn-edit-schedule').click()  # Host seeds Restart / 23:47; user changes nothing.
        self.send(IDLE)
        self.send(DAILY)
        expect(self.el('#schedule-editor')).to_be_hidden()
        self.assertFalse(self.calls('schedulePowerAction') or self.calls('cancelScheduledPowerAction'))

    def test_active_icon_shapes_as_one_glyph_in_the_bundled_font(self):
        self.active()
        icon = self.el('#schedule-active .schedule-state-icon')
        faces, size, width = icon.evaluate("""async el => {
            const s = getComputedStyle(el);
            const faces = await document.fonts.load(s.fontSize + ' ' + s.fontFamily, el.textContent);
            const range = document.createRange();
            range.selectNodeContents(el); // Measure the shaped text, not its fixed-size tile.
            return [faces.filter(f => f.status === 'loaded').map(f => f.family),
                    parseFloat(s.fontSize), range.getBoundingClientRect().width];
        }""")
        self.assertIn('Material Symbols Outlined', [f.strip('"\'') for f in faces])
        self.assertGreater(width, 0)
        self.assertLessEqual(width, size * 1.25, f'Icon spells out its name: {width}px at {size}px.')

    def test_idle_30_selected_single_visible_compact_cta_above_immediate(self):
        self.idle()
        active = self.el('#schedule-presets [aria-pressed=true]')
        expect(active).to_have_count(1)
        expect(active).to_have_attribute('data-minutes', '30')
        first = self.el('#schedule-presets [data-minutes="30"]')
        other = self.el('#schedule-presets [data-minutes="45"]')
        color = 'e=>getComputedStyle(e).backgroundColor'
        self.assertNotEqual(first.evaluate(color), other.evaluate(color))
        for selector in ('#btn-schedule-action', '#schedule-presets', '#scheduled-power-action'):
            self.assertTrue(self.el(selector).evaluate('e=>{const r=e.getBoundingClientRect();return r.top>=0 && r.bottom<=innerHeight && r.left>=0 && r.right<=innerWidth}'), selector)
        cta = self.el('#btn-schedule-action').bounding_box()
        immediate = self.el('[data-power-action=shutdown]').bounding_box()
        self.assertLess(cta['y'] + cta['height'], immediate['y'])
        self.assertEqual(self.calls('schedulePowerAction'), [])
        self.el('#btn-schedule-action').click()
        self.assertEqual(self.calls('schedulePowerAction'), [{'mode':'relative', 'action':'shutdown', 'delayMinutes':30}])

    def test_compact_editor_in_all_languages_has_unclipped_primary_action(self):
        self.idle()
        for lang in ('it','en','es','zh'):
            self.p.evaluate('lang=>I18n.setLang(lang)', lang)
            self.mode('relative'); self.preset('30')
            for variant in ('preset','custom','daily'):
                if variant == 'custom': self.preset('custom')
                if variant == 'daily': self.mode('daily')
                self.el('#main-content').evaluate('e=>e.scrollTop=0')
                rect = self.el('#btn-schedule-action').bounding_box()
                self.assertGreaterEqual(rect['y'], 0, (lang, variant, rect))
                self.assertLessEqual(rect['y'] + rect['height'], 620, (lang, variant, rect))
                self.assertLessEqual(rect['x'] + rect['width'], 1000, (lang, variant, rect))
                if lang == 'it' and os.environ.get('VOLT_SCHEDULE_SCREENSHOTS'):
                    out = Path(os.environ['VOLT_SCHEDULE_SCREENSHOTS']); out.mkdir(parents=True, exist_ok=True)
                    self.p.screenshot(path=out / f'schedule-1000x620-it-{variant}.png')
        self.assertEqual(self.calls('schedulePowerAction'), [])

    def test_ctrl_k_first_open_focus_matches_known_idle_active_and_unverified(self):
        def search():
            self.p.keyboard.press('Control+k')
            self.el('#vm-global-search-input').fill('scheduled actions')
            self.el('#vm-search-option-system-scheduled').click()

        self.p.goto('https://app.local/index.html?search-entry#overview')
        wait(self.p, '!!window.VoltUiReorg?.ready')
        self.reply('getScheduledPowerAction', IDLE)
        search()
        expect(self.el('#scheduled-power-action')).to_be_focused()
        self.send(DAILY)
        route(self.p, 'overview'); search()
        expect(self.el('#btn-edit-schedule')).to_be_focused()
        self.el('#btn-edit-schedule').click()
        self.el('#btn-schedule-action').click()
        self.reply('schedulePowerAction', error='Timeout: fixture')
        self.reply('getScheduledPowerAction', error='Fixture unreadable')
        route(self.p, 'overview'); search()
        expect(self.el('#btn-check-schedule')).to_be_focused()
        self.assertEqual(self.calls('cancelScheduledPowerAction'), [])

    def test_preset_custom_exclusive_validation_and_whole_week(self):
        self.idle()
        for n in ('30','45','60','120','240','custom'):
            self.preset(n)
            expect(self.el('#schedule-presets [aria-pressed=true]')).to_have_count(1)
            expect(self.el('#schedule-presets [aria-pressed=true]')).to_have_attribute('data-minutes', n)
        self.el('#scheduled-power-action').select_option('sleep')
        for hours, minutes in [('0','0'),('168','1'),('1','60'),('0','1.5'),('0.5','0'),('-1','5'),('169','0')]:
            with self.subTest(hours=hours, minutes=minutes):
                self.el('#schedule-custom-hours').fill(hours)
                self.el('#schedule-custom-minutes').fill(minutes)
                self.el('#btn-schedule-action').click()
                self.assertEqual(self.calls('schedulePowerAction'), [])
                expect(self.el('#schedule-feedback')).to_be_visible()
        self.el('#schedule-custom-hours').fill('168')
        self.el('#schedule-custom-minutes').fill('0')
        self.el('#schedule-custom-minutes').press('Enter')
        self.assertEqual(self.calls('schedulePowerAction'), [{'mode':'relative','action':'sleep','delayMinutes':10080}])

    def test_daily_has_actual_mode_time_without_editor_or_false_once(self):
        self.active()
        self.check_daily()
        expect(self.el('#schedule-mode-tabs')).to_be_hidden()
        expect(self.el('#btn-edit-schedule')).to_be_visible()
        expect(self.el('#btn-cancel-schedule')).to_be_visible()
        self.assertNotIn('Once', self.el('#schedule-panel').inner_text())

    def test_edit_discard_and_atomic_daily_replace_with_event_before_reply(self):
        self.active()
        edit = self.el('#btn-edit-schedule')
        edit.click()
        expect(self.el('#scheduled-power-time')).to_have_value('23:47')
        expect(self.el('#scheduled-power-action')).to_have_value('restart')
        expect(self.el('#scheduled-power-action')).to_be_focused()
        expect(self.el('#schedule-active')).to_be_visible()
        route(self.p, 'overview')
        expect(self.el('#ov-auto-scheduled')).to_have_text('Scheduled')
        self.nav()
        self.el('#scheduled-power-time').fill('08:15')
        self.el('#btn-discard-schedule').click()
        self.check_daily()
        expect(edit).to_be_focused()
        self.assertFalse(self.calls('schedulePowerAction') or self.calls('cancelScheduledPowerAction'))
        edit.click()
        self.el('#scheduled-power-action').select_option('sleep')
        submit = self.el('#btn-schedule-action')
        expect(submit).to_have_text('Replace action')
        # Double-dispatch submit even though the actual button becomes disabled.
        self.p.evaluate("() => {let f=document.querySelector('#schedule-editor'); f.requestSubmit(); f.requestSubmit();}")
        self.assertEqual(self.calls('schedulePowerAction'), [{'mode':'daily','action':'sleep','time':'23:47'}])
        updated = {**DAILY, 'action':'Sleep'}
        self.send(updated)
        self.reply('schedulePowerAction', updated)
        expect(self.el('#schedule-editor')).to_be_hidden()
        expect(self.el('#schedule-active-text')).to_have_text('Sleep')
        expect(edit).to_be_focused()
        self.assertEqual(self.calls('cancelScheduledPowerAction'), [])

    def test_relative_preset_payload_and_status_is_local_absolute_date(self):
        self.idle()
        self.preset('45')
        self.el('#scheduled-power-action').select_option('sleep')
        self.el('#btn-schedule-action').click()
        self.assertEqual(self.calls('schedulePowerAction'), [{'mode':'relative','action':'sleep','delayMinutes':45}])
        target = self.p.evaluate('() => new Date(Date.now()+45*60000).toISOString()')
        state = {'enabled':True,'mode':'Relative','action':'Sleep','executeAtUtc':target,'delayMinutes':45, 'remainingSeconds':2700}
        self.reply('schedulePowerAction', state)
        expect(self.el('#schedule-active-text')).to_have_text('Sleep')
        expect(self.el('#schedule-active-when')).to_contain_text('Once')
        expect(self.el('#schedule-active-when')).to_contain_text(target[11:16])  # fixture zone UTC
        expect(self.el('#schedule-active-countdown')).to_have_attribute('aria-live','off')
        expect(self.el('#schedule-active-countdown')).to_contain_text('45')
        self.send({**DAILY,'dailyTime':'08:11'})
        expect(self.el('#schedule-active-countdown')).to_be_empty()
        expect(self.el('#schedule-active-when')).to_contain_text('08:11')
        self.send(IDLE)
        expect(self.el('#schedule-active')).to_be_hidden()
        expect(self.el('#schedule-editor')).to_be_visible()

    def test_host_event_beats_delayed_initial_read(self):
        self.send(DAILY)
        self.reply('getScheduledPowerAction', IDLE)
        expect(self.el('#schedule-active')).to_be_visible()
        self.check_daily()

    def test_dashboard_push_before_any_timer_visit_ignores_initial_stale_reply(self):
        self.p.goto('https://app.local/index.html?fresh-load#overview')
        wait(self.p, '!!window.VoltUiReorg?.ready')
        expect(self.el('#ov-auto-scheduled')).to_be_visible()
        self.send(DAILY)
        expect(self.el('#ov-auto-scheduled')).to_have_text('Scheduled', timeout=1400)
        self.reply('getScheduledPowerAction', IDLE)
        self.nav()
        self.check_daily()

    def test_absolute_relative_timestamp_uses_local_day_not_utc(self):
        self.active({'enabled': True, 'mode': 'Relative', 'action': 'Sleep',
                     'executeAtUtc': '2036-12-14T23:15:00Z', 'delayMinutes': None})
        detail = self.el('#schedule-active-when')
        expect(detail).to_contain_text('15 Dec')
        expect(detail).to_contain_text('00:15')

    def test_expiry_push_beats_late_mutation_and_does_not_resurrect(self):
        self.active()
        self.el('#btn-edit-schedule').click()
        self.mode('relative'); self.preset('120')
        self.el('#btn-schedule-action').click()
        self.send(IDLE)
        self.reply('schedulePowerAction', DAILY)
        expect(self.el('#schedule-active')).to_be_hidden()
        expect(self.el('#schedule-editor')).to_be_visible()
        expect(self.el('#btn-schedule-action')).to_have_text('Schedule action')
        self.assertEqual(len(self.calls('schedulePowerAction')), 1)
        self.assertEqual(self.calls('cancelScheduledPowerAction'), [])

    def test_failed_replace_and_locale_tabs_keep_old_status_and_draft(self):
        self.active()
        self.el('#btn-edit-schedule').click()
        self.mode('relative'); self.preset('custom')
        self.el('#schedule-custom-hours').fill('2'); self.el('#schedule-custom-minutes').fill('19')
        self.el('#scheduled-power-action').select_option('sleep')
        self.el('#btn-schedule-action').click()
        self.reply('schedulePowerAction', error='Fixture: change rejected')
        expect(self.el('#schedule-feedback')).to_contain_text('Fixture: change rejected')
        self.check_daily()
        self.mode('daily'); self.mode('relative')
        self.el('#schedule-custom-minutes').focus()
        self.p.evaluate("I18n.setLang('it')")
        expect(self.el('#schedule-custom-minutes')).to_be_focused()
        expect(self.el('#schedule-custom-minutes')).to_have_value('19')
        expect(self.el('#schedule-custom-hours')).to_have_value('2')
        expect(self.el('#scheduled-power-action')).to_have_value('sleep')
        expect(self.el('#schedule-active-when')).to_contain_text('Ogni giorno')
        expect(self.el('#schedule-feedback')).to_contain_text('Fixture: change rejected')
        expect(self.el('#schedule-presets [aria-pressed=true]')).to_have_attribute('data-minutes','custom')
        expect(self.el('#btn-schedule-action')).to_have_text('Sostituisci azione')
        self.assertEqual(self.calls('cancelScheduledPowerAction'), [])

    def test_timeout_rereads_before_retry_and_older_reconcile_does_not_win(self):
        self.active()
        self.el('#btn-edit-schedule').click()
        self.el('#scheduled-power-time').fill('05:13')
        self.el('#btn-schedule-action').click()
        self.reply('schedulePowerAction', error='Timeout: schedulePowerAction')
        self.assertEqual(len(self.calls('getScheduledPowerAction')), 2)
        expect(self.el('#btn-schedule-action')).to_be_disabled()
        self.send({**DAILY, 'dailyTime':'19:58','action':'Sleep'})
        self.reply('getScheduledPowerAction', DAILY)
        expect(self.el('#schedule-active-when')).to_contain_text('19:58')
        expect(self.el('#schedule-active-text')).to_have_text('Sleep')
        expect(self.el('#scheduled-power-time')).to_have_value('05:13')
        self.assertEqual(len(self.calls('schedulePowerAction')), 1)
        self.assertEqual(self.calls('cancelScheduledPowerAction'), [])

    def test_unknown_status_blocks_blind_replace_retry_confirms_last_state(self):
        self.active()
        self.el('#btn-edit-schedule').click()
        self.el('#btn-schedule-action').click()
        self.reply('schedulePowerAction', error='Timeout: schedulePowerAction')
        self.reply('getScheduledPowerAction', error='Fixture: unreadable')
        expect(self.el('#btn-schedule-action')).to_be_disabled()
        expect(self.el('#schedule-feedback')).to_contain_text('verify')
        expect(self.el('#schedule-active-when')).to_contain_text('23:47')
        self.el('#btn-check-schedule').click()
        self.reply('getScheduledPowerAction', DAILY)
        expect(self.el('#btn-schedule-action')).to_be_enabled()
        self.check_daily()
        self.assertEqual(len(self.calls('schedulePowerAction')), 1)

    def test_cancel_only_explicit_immediate_confirmation_decline_accept(self):
        self.active()
        self.el('#btn-cancel-schedule').click()
        self.assertEqual(len(self.calls('cancelScheduledPowerAction')), 1)
        self.reply('cancelScheduledPowerAction', IDLE)
        expect(self.el('#schedule-active')).to_be_hidden()
        for action in ('shutdown','restart'):
            button = self.el(f'[data-power-action={action}]')
            n = len(self.calls('executePowerAction'))
            self.p.once('dialog', lambda d: d.dismiss()); button.click()
            self.assertEqual(len(self.calls('executePowerAction')), n)
            self.p.once('dialog', lambda d: d.accept()); button.click()
            self.assertEqual(self.calls('executePowerAction')[-1], {'action':action})
            self.assertEqual(len(self.calls('executePowerAction')), n+1)
            self.reply('executePowerAction', {'success':True})

    def test_discarded_relative_draft_never_leaks_into_next_empty_editor(self):
        self.active()
        self.el('#btn-edit-schedule').click()
        self.mode('relative'); self.preset('custom')
        self.el('#schedule-custom-hours').fill('168'); self.el('#schedule-custom-minutes').fill('1')
        self.el('#btn-schedule-action').click()
        expect(self.el('#schedule-custom-minutes')).to_have_attribute('aria-invalid','true')
        self.el('#btn-discard-schedule').click()
        self.send(IDLE)
        expect(self.el('#schedule-presets [aria-pressed=true]')).to_have_attribute('data-minutes','30')
        self.preset('custom')
        expect(self.el('#schedule-custom-minutes')).to_have_value('30')
        expect(self.el('#schedule-custom-minutes')).not_to_have_attribute('aria-invalid','true')
        self.assertEqual(self.calls('schedulePowerAction'), [])

    def test_older_tray_relative_job_uses_real_deadline_when_delay_is_missing(self):
        target = self.p.evaluate('() => new Date(Date.now()+17*60000).toISOString()')
        self.active({'enabled': True, 'mode': 'Relative', 'action': 'Hibernate', 'executeAtUtc': target, 'delayMinutes': None})
        expect(self.el('#schedule-active-text')).to_have_text('Hibernate')
        self.el('#btn-edit-schedule').click()
        expect(self.el('#scheduled-power-action')).to_have_value('')
        expect(self.el('#schedule-presets [aria-pressed=true]')).to_have_attribute('data-minutes','custom')
        expect(self.el('#schedule-custom-minutes')).to_have_value('17')
        self.el('#btn-schedule-action').click()
        self.assertEqual(self.calls('schedulePowerAction'), [])

    def test_daily_tab_keyboard_local_blank_invalid_exact_2347_restart(self):
        self.idle()
        self.el('[data-mode=relative][role=tab]').focus()
        self.p.keyboard.press('ArrowRight')
        expect(self.el('[data-mode=daily][role=tab]')).to_be_focused()
        self.el('#scheduled-power-time').fill('')
        self.el('#btn-schedule-action').click()
        self.assertEqual(self.calls('schedulePowerAction'), [])
        self.el('#scheduled-power-time').fill('23:47')
        self.el('#scheduled-power-action').select_option('restart')
        self.el('#btn-schedule-action').click()
        self.assertEqual(self.calls('schedulePowerAction'), [{'mode':'daily','action':'restart','time':'23:47'}])


if __name__ == '__main__':
    unittest.main()

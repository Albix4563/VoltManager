"""One manual cleanup action across the fallback shell, its retry, and a fresh dashboard."""
from contextlib import contextmanager
import os
import shutil
import unittest

from playwright.sync_api import expect, sync_playwright
from dashboard import open_context, route, wait
from detail_index import HOST, ROOT, UNEXPECTED_CALLS, calls, resumed

# A dismissed synthetic duplicate is still listed on explicit request. This lets
# Escape be tested with a checked, deletable row, without touching Windows plans.
FIXTURE = HOST + '''
const baseCleanupFixture = window.createQaPowerFixture;
window.createQaPowerFixture = env => {
    const base = baseCleanupFixture(env);
    return {...base, handle(id, method, payload) {
        if (method !== 'findExtraPlans') return base.handle(id, method, payload);
        queueMicrotask(() => env.send({id, ok:true, result:{hasExtras:true, shouldPrompt:false,
            keep:[{planId:'balanced',guid:'plan-a',name:'Editing'}],
            extras:[{guid:'qa-duplicate',name:'Synthetic duplicate',isActive:false,isDuplicate:true,duplicateOf:'balanced'}]}}));
        return true;
    }};
};
'''


class CleanupAcrossShells(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pw = sync_playwright().start()
        cls.browser = cls.pw.chromium.launch(executable_path=os.environ.get('CHROMIUM_BIN') or shutil.which('chromium'))

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.pw.stop()

    @contextmanager
    def page(self, *, retry_layout=False):
        ctx, p, errors = open_context(self.browser, ROOT, False, 1100, 760, init=FIXTURE)
        attempts = []
        try:
            if retry_layout:
                # Freeze time before navigation, not the app's router. A single real script
                # failure leaves the fallback usable until the production retry timer fires.
                p.clock.install(time='2026-01-01T12:00:00Z')
                p.clock.pause_at('2026-01-01T12:00:01Z')
                def serve_layout(request):
                    attempts.append(request.request.url)
                    if len(attempts) == 1:
                        request.abort('failed')
                    else:
                        request.fallback()
                p.route('**/js/ui-reorganization.layout.js*', serve_layout)
            p.goto(resumed('power-plans/advanced/cleanup'), wait_until='domcontentloaded')
            # The existing one-time startup duplicate check is not a manual open.
            wait(p, "qa.calls.some(([m]) => m === 'findExtraPlans')")
            yield p
            self.assertEqual(p.evaluate(UNEXPECTED_CALLS), [])
            self.assertEqual(p.evaluate('qa.csp'), [])
            if retry_layout:
                self.assertEqual(len(attempts), 2)
                errors = [e for e in errors if e != 'Failed to load resource: net::ERR_FAILED']
            self.assertEqual(errors, [])
        finally:
            ctx.close()

    def open_and_escape(self, p, prior, *, keyboard=False):
        button, modal = p.locator('#btn-clean-extra-plans'), p.locator('#extra-plans-overlay')
        expect(modal).to_be_hidden()
        expect(button).to_be_visible()
        expect(button).to_be_enabled()
        self.assertEqual(len(calls(p, 'findExtraPlans')), prior, 'navigation must not open Cleanup')
        if keyboard:
            button.press('Enter')
        else:
            button.click()
        self.assertEqual(len(calls(p, 'findExtraPlans')), prior + 1, 'one action must perform exactly one fresh lookup')
        expect(modal).to_be_visible()
        expect(modal.get_by_role('checkbox')).to_be_checked()
        expect(p.locator('#btn-extra-plans-delete')).to_be_enabled()
        p.keyboard.press('Escape')
        expect(modal).to_be_hidden()
        expect(button).to_be_focused()
        self.assertEqual(len(calls(p, 'findExtraPlans')), prior + 1)

    def test_fallback_action_survives_automatic_shell_recovery_on_the_same_node(self):
        with self.page(retry_layout=True) as p:
            p.locator('#nav-list [data-view="power"]').press('Enter')
            expect(p.locator('#view-power')).to_be_visible()
            self.assertEqual(calls(p, 'getPlanParameters'), [])
            self.assertEqual(calls(p, 'getPlanTimeouts'), [])
            p.locator('#pm-subnav [data-pm="advanced"]').press('Enter')
            expect(p.locator('#adv-processorMin-ac')).to_have_value('17')  # the fallback actually shows the editor
            original = p.locator('#btn-clean-extra-plans').element_handle()
            self.open_and_escape(p, 1, keyboard=True)
            reads = len(calls(p, 'getPlanParameters'))
            p.clock.resume()
            wait(p, '!!window.__voltUiReorganizationLoaded')
            expect(p.locator('#vm-detail-panel-advanced-cleanup')).to_be_visible()
            self.assertTrue(p.locator('#btn-clean-extra-plans').evaluate('(e, before) => e === before && e.isConnected', original))
            self.open_and_escape(p, 2)
            self.assertEqual(len(calls(p, 'getPlanParameters')), reads, 'the recovered Cleanup detail does not open its hidden editor')

    def test_cold_cleanup_and_return_open_once_only_on_user_input(self):
        with self.page() as p:
            for i in range(2):
                expect(p.locator('#vm-detail-panel-advanced-cleanup')).to_be_visible()
                self.open_and_escape(p, 1 + i)
                if i == 0:
                    route(p, 'overview')
                    route(p, 'power-plans')
            self.assertEqual(calls(p, 'getPlanParameters'), [])
            self.assertEqual(calls(p, 'getPlanTimeouts'), [])


if __name__ == '__main__':
    unittest.main()

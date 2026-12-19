"""Widget catalog lifecycle on the real dashboard. Only the WebView2 host is simulated."""
import argparse
import json
from contextlib import contextmanager
from pathlib import Path

from dashboard import HERE, open_context, route, wait
from playwright.sync_api import expect, sync_playwright


# Capture rows actually attached, including transient paints that a final DOM count would miss.
FIXTURE = r"""
window.catalogRows = 0;
new MutationObserver(records => records.forEach(({target,addedNodes}) => {
    if (['widgets-enabled-list','widgets-disabled-list','widgets-list'].includes(target.id))
        for (const n of addedNodes) if (n.matches?.('[data-widget-row]')) ++window.catalogRows;
})).observe(document,{subtree:true,childList:true});
window.createQaPowerFixture = ({settings,send,post}) => {
    const saved = sessionStorage.getItem('widgetSettings');
    if (saved) Object.assign(settings,JSON.parse(saved));
    const monitors = [{id:'A',number:1,name:'Built-in',isPrimary:true},{id:'B',number:2,name:'Studio',isPrimary:false}];
    const native = structuredClone(settings.widgets);
    native.monitors = monitors;
    const clock = native.items.find(i=>i.type==='clock');
    Object.assign(clock,{monitorId:'B',monitorName:'Studio',monitorNumber:2,pinned:true,width:340,height:195});
    const launcher=native.items.find(i=>i.type==='launcher');
    Object.assign(launcher,{orientation:'vertical',width:103,height:314,customSize:true,
        monitorId:'GONE',monitorName:'Retired',monitorNumber:3,usesFallbackDisplay:true});
    const brightness=native.items.find(i=>i.type==='brightness');
    brightness.enabled=false;
    let mode = window.initialGet, held = new Map(), modes = {};
    function deliver(id, result, behavior, method) {
        const data = structuredClone(result);
        const done = () => send(behavior==='fail' || behavior==='hold-fail' ?
            {id,ok:false,error:'Synthetic failure',code:'qa_denied'} : {id,ok:true,result:data});
        if (behavior?.startsWith('hold')) held.set(method,done);
        else queueMicrotask(done);
    }
    const api = window.widgetTest = {
        release(method='getWidgetsState') {
            if (!held.has(method)) throw Error('No held '+method);
            const done=held.get(method); held.delete(method); done();
        },
        next(method,mode) { modes[method]=mode; },
        push(changes) {
            Object.assign(clock,changes);
            post('widgetsStateChanged',structuredClone(native));
        },
        brightness(enabled) { brightness.enabled=enabled; post('widgetsStateChanged',structuredClone(native)); },
        replayConfirmedSettings() {
            const projection = structuredClone(window.__voltSettings.get().widgets);
            post('widgetsStateChanged', projection);
        },
        thin() {
            const old=structuredClone(settings.widgets);
            Object.assign(old.items.find(i=>i.type==='clock'),{pinned:false,width:null,height:null,monitorId:null,offsetX:0});
            post('widgetsStateChanged',old);
        },
        profileBeforeGet: () => { if (window.initialHide) qa.profile(false); },
        handle(id,method,payload) {
            const behavior=modes[method]; delete modes[method];
            if (method==='getWidgetsState') {
                api.profileBeforeGet();
                deliver(id,native,behavior || mode,method); mode=null;
            } else if (method==='setWidgetAppearance') {
                if (behavior!=='fail' && behavior!=='hold-fail') native.appearance=structuredClone(payload);
                deliver(id,native,behavior,method);
            } else if (method==='setWidgetAppearanceOverride') {
                if (behavior!=='fail' && behavior!=='hold-fail')
                    native.items.find(i=>i.type===payload.type).appearance=structuredClone(payload.appearance);
                deliver(id,native,behavior,method);
            } else if (method==='setWidgetPlacement') {
                deliver(id,native,behavior,method);
            } else if (method==='saveSettings') {
                sessionStorage.setItem('widgetSettings',JSON.stringify(payload));
                deliver(id,{success:true},null,method);
            } else return false;
            return true;
        }
    };
    return api;
};
"""


# WPF drops *all* pushes while its surface is hidden, including uiVisible:false.
# RPC replies still arrive. Keep its saved placements separate from display data and the DOM.
RESTORE_HOST = r"""
window.createQaPowerFixture = ({settings, send, post}) => {
    const saved = structuredClone(settings.widgets);
    const monitors = [{id:'A',number:1,name:'Built-in',isPrimary:true},
                      {id:'B',number:2,name:'Studio',isPrimary:false}];
    for (const item of saved.items) Object.assign(item, {pinned:true, orientation:'horizontal',
        width:null, height:null, x:10, y:15, monitorId:'A', monitorName:'Built-in', monitorNumber:1,
        anchor:'topRight', offsetX:0, offsetY:0, appearance:null});
    const clock = saved.items.find(item => item.type === 'clock');
    if (window.installerClock) {
        saved.enabled = true;
        for (const item of saved.items) Object.assign(item, {enabled:item === clock, pinned:false, x:null, y:null,
            monitorId:null, monitorName:null, monitorNumber:null, anchor:null});
        Object.assign(settings.widgets, structuredClone(saved));
    }
    const snapshot = () => ({...structuredClone(saved), monitors:structuredClone(monitors),
        items:saved.items.map(item => ({...structuredClone(item),
            // An enabled, unplaced widget uses the primary display in the detached rich snapshot.
            ...(saved.enabled && item.enabled && !item.monitorId ? {monitorId:'A',monitorName:'Built-in',monitorNumber:1} : {}),
            width:260, height:150, customSize:false,
            effectiveMonitorId:'A', effectiveAnchor:item.anchor, usesFallbackDisplay:false,
            effectiveAppearance:structuredClone(saved.appearance)}))});
    let visible = true, epoch = window.initialSurfaceEpoch ?? 0, holdGet = window.initialGet === 'hold', failGet = false, finishPin;
    const pendingGets = [];
    const reply = (id, value) => queueMicrotask(() => send({id,ok:true,result:value}));
    function push() { if (visible) post('widgetsStateChanged', snapshot()); }
    function profile(active) {
        post('resourceProfileChanged', {profile:'full',uiVisible:true,uiActive:active,surfaceEpoch:epoch});
    }
    const api = window.wpf = {
        focus:profile, push, replay() { post('widgetsStateChanged', structuredClone(saved)); },
        navigation(navigationEpoch = epoch) { profile(true); post('widgetsStateChanged', {...structuredClone(saved), navigationEpoch}); },
        hide() { visible = false; ++epoch; },  // No DOM hide notification either.
        resume(navigationEpoch) {
            visible = true;
            if (navigationEpoch !== undefined) api.navigation(navigationEpoch);
            profile(true); api.replay();
        },
        replaceDisplay(id='C') { monitors[1] = {id,number:2,name:'Studio '+id,isPrimary:false}; push(); },
        drag() { clock.offsetX = 49; push(); },
        releasePin() { finishPin(); },
        holdRead() { holdGet = true; }, failRead() { failGet = true; },
        releaseRead() { pendingGets.shift()(); },
        handle(id, method, payload) {
            if (method === 'getWidgetsState') {
                const value = snapshot();
                if (holdGet) { holdGet = false; pendingGets.push(() => reply(id, value)); }
                else if (failGet) { failGet = false; queueMicrotask(() => send({id,ok:false,error:'Synthetic failure'})); }
                else reply(id, value);
            } else if (method === 'setWidgetPinned') {
                finishPin = () => { clock.pinned = payload.pinned; push(); reply(id, snapshot()); };
            } else return false;
            return true;
        }
    };
    return api;
};
"""

def settled(p):
    p.evaluate('() => new Promise(ok=>requestAnimationFrame(()=>requestAnimationFrame(ok)))')


def rows(p):
    settled(p)
    return p.evaluate('catalogRows')


def read_count(p, method):
    return p.evaluate('m=>qa.calls.filter(c=>c[0]===m).length', method)


def lang(p, code):
    p.evaluate('l=>I18n.setLang(l)', code)


@contextmanager
def app(browser, root, battery=True, hash='', initial=None, hidden=False, fixture=FIXTURE):
    init = f'window.initialGet={json.dumps(initial)};window.initialHide={json.dumps(hidden)};\n' + fixture
    ctx, p, errors = open_context(browser, root, battery, 1366 if battery else 1000, 768 if battery else 620, init=init)
    try:
        p.goto('https://app.local/index.html' + hash)
        wait(p, '''window.VoltUiReorg?.ready && !!window.__voltSettings &&
            qa.calls.some(c=>c[0]==='getWidgetsState')''')
        yield p
        assert not errors, errors
    finally:
        ctx.close()


def offscreen(browser, root):
    with app(browser, root) as p:
        assert rows(p) == 0, ('rows inserted on overview',p.evaluate('catalogRows'))
        assert read_count(p,'getWidgetsState') == 1
        p.evaluate('widgetTest.replayConfirmedSettings()')
        assert rows(p) == 0 and read_count(p,'getWidgetsState') == 1, 'Thin initial navigation echo must not refetch'
        route(p,'settings')
        # This is the same view/subview pair the global search dispatches synchronously.
        for sub in ('appearance','launcher'):
            p.evaluate('sub=>{VoltUiReorg.activateView("widgets",true); VoltUiReorg.activateSubview("widgets",sub)}',sub)
            expect(p.locator('#vm-panel-widgets-'+sub)).to_be_visible()
            assert rows(p) == 0, ('transient catalog paint on '+sub,p.evaluate('catalogRows'))
            route(p,'settings')
        p.evaluate('qa.profile(false);VoltUiReorg.activateSubview("widgets","widget");VoltUiReorg.activateView("widgets",true)')
        assert rows(p) == 0
        # Both visibility signals must permit painting, irrespective of restore order.
        p.evaluate('qa.visibility(true);qa.profile(true)')
        assert rows(p) == 0
        p.evaluate('qa.visibility(false)')
        expect(p.locator('[data-widget-row]:visible')).to_have_count(11)
        assert rows(p) == 11
        route(p,'overview'); route(p,'widgets')
        assert rows(p) == 11, 'Clean reopen should reuse rows'
        p.evaluate('widgetTest.replayConfirmedSettings()')
        assert rows(p) == 11 and read_count(p,'getWidgetsState') == 2, 'Verify rich monitors after native resume without repainting identical rows'
        route(p,'settings')
        p.evaluate('widgetTest.push({offsetX:11});widgetTest.push({offsetX:22});widgetTest.push({offsetX:33})')
        assert rows(p) == 11
        # An unrelated whole-settings write while catalog is hidden must already contain the latest widgets.
        p.locator('#vm-tab-settings-appearance').click()
        font=p.locator('#font-select')
        value = font.locator('option').evaluate_all('(os)=>os.map(o=>o.value).find(v=>v!==os[0].parentNode.value)')
        font.select_option(value)
        wait(p, "qa.calls.some(c=>c[0]==='saveSettings' && c[1].font===document.querySelector('#font-select').value)")
        stored=p.evaluate("JSON.parse(sessionStorage.getItem('widgetSettings')).widgets.items.find(i=>i.type==='clock')")
        assert (stored['offsetX'],stored['monitorId'],stored['pinned'])==(33,'B',True),stored
        route(p,'widgets')
        assert rows(p) == 22
        expect(p.locator('[data-widget-row][data-widget-type=clock] .startup-detail-line')).to_contain_text('33, 0')
        p.reload()
        wait(p,'window.VoltUiReorg?.ready && !!window.__voltSettings')
        expect(p.locator('[data-widget-row][data-widget-type=clock] .startup-detail-line')).to_contain_text('33, 0')


def bootstrap(browser, root):
    with app(browser,root,hash='#widgets',initial='hold',hidden=True) as p:
        assert rows(p)==0
        p.evaluate('qa.profile(true)')
        # The persisted fallback is usable without waiting for the rich GET.
        expect(p.locator('[data-widget-toggle]:visible')).to_have_count(11)
        assert rows(p)==11 and read_count(p,'getWidgetsState')==1
        p.evaluate('widgetTest.thin()')
        assert read_count(p,'getWidgetsState')==1
        lang(p,'es')
        p.evaluate('widgetTest.release()')
        sel=p.locator('[data-widget-monitor][data-widget-type=clock]')
        expect(sel).to_have_value('B')
        assert sel.locator('option').count()==2
        p.evaluate('widgetTest.push({pinned:false,offsetX:47})')
        lang(p,'zh')
        expect(sel).to_have_value('B')
        expect(p.locator('[data-widget-row][data-widget-type=clock] .startup-detail-value').first).to_have_text('340×195')
        expect(p.locator('[data-widget-pin][data-widget-type=clock]')).to_have_attribute('data-pinned','false')
        launcher=p.locator('[data-widget-row][data-widget-type=launcher]')
        assert launcher.locator('option').count()==3
        assert launcher.locator('option[value=GONE]').evaluate('option=>option.disabled && option.selected')
        expect(launcher.locator('[data-widget-monitor]')).to_have_value('GONE')
        expect(launcher.locator('[data-widget-orientation][data-orientation=vertical]')).to_have_attribute('aria-pressed','true')
        expect(launcher.locator('.startup-detail-value').first).to_contain_text('103×314')
        projected=p.evaluate("__voltSettings.get().widgets.items.find(i=>i.type==='launcher')")
        assert (projected['orientation'],projected['width'],projected['height'])==('vertical',None,314),projected

    for initial in ('hold','fail'):
        with app(browser, root, hash='#widgets', initial=initial) as p:
            if initial=='fail':
                expect(p.locator('[data-widget-toggle]:visible')).to_have_count(11)
                assert read_count(p,'getWidgetsState')==1
            else:
                p.evaluate('widgetTest.push({offsetX:71,width:404});widgetTest.release()')
                expect(p.locator('[data-widget-row][data-widget-type=clock] .startup-detail-line')).to_contain_text('71, 0')
                assert p.evaluate("__voltSettings.get().widgets.items.find(i=>i.type==='clock').offsetX")==71
                lang(p,'it')
                expect(p.locator('[data-widget-row][data-widget-type=clock] .startup-detail-value').first).to_have_text('404×195')


def overlap(browser, root):
    with app(browser,root,hash='#widgets') as p:
        row=p.locator('[data-widget-row][data-widget-type=clock]')
        details=row.locator('details')
        monitor=row.locator('[data-widget-monitor]')
        summary=row.locator('summary')
        summary.click()
        expect(monitor).to_have_value('B')

        # Rich state must not be overwritten by reconnect's thin, possibly older settings record.
        p.evaluate("widgetTest.push({offsetX:81,width:389});widgetTest.next('getWidgetsState','hold');"
                   "document.dispatchEvent(new CustomEvent('bridge:reconnected'));widgetTest.thin()")
        expect(row.locator('.startup-detail-line')).to_contain_text('81, 0')
        assert p.evaluate("__voltSettings.get().widgets.items.find(i=>i.type==='clock').offsetX")==81
        assert monitor.locator('option').count()==2
        p.evaluate('widgetTest.release()')
        settled(p)

        # A late mutation ACK, or a read issued to recover from an error, must not rewind a newer rich push.
        for mode,offset in [('hold',92),('fail',103)]:
            p.evaluate("([mode])=>{widgetTest.next('setWidgetPlacement',mode);if(mode==='fail')widgetTest.next('getWidgetsState','hold')}",[mode])
            monitor.focus()
            monitor.select_option('A')
            if mode=='fail':
                wait(p,"qa.calls.filter(c=>c[0]==='getWidgetsState').length===3")
            p.evaluate("([mode,n])=>{widgetTest.push({offsetX:n});widgetTest.release(mode==='hold'?'setWidgetPlacement':'getWidgetsState')}",[mode,offset])
            expect(row.locator('.startup-detail-line')).to_contain_text(str(offset)+', 0')
            expect(monitor).to_be_focused()
            assert details.evaluate('e=>e.open')

        # A pending global preference survives locale change and an unrelated push. A confirmed
        # reply older than the push must not undo the newer monitor/size.
        route(p,'widgets','appearance')
        material=p.locator('[data-widget-material=acrylic]')
        p.evaluate("widgetTest.next('setWidgetAppearance','hold')")
        material.click()
        lang(p,'es')
        p.evaluate('widgetTest.push({offsetX:141,width:451})')
        expect(material).to_have_attribute('aria-checked','true')
        expect(p.locator('#widget-appearance-preview')).to_have_attribute('data-material','acrylic')
        p.evaluate('widgetTest.release("setWidgetAppearance")')
        route(p,'widgets','widget')
        expect(row.locator('.startup-detail-value').first).to_have_text('451×195')
        expect(row.locator('.startup-detail-line')).to_contain_text('141, 0')

        route(p,'widgets','appearance')
        p.evaluate("widgetTest.next('setWidgetAppearance','fail');widgetTest.next('getWidgetsState','hold')")
        failed=p.locator('[data-widget-material=transparent]')
        failed.click(); wait(p,"qa.calls.filter(c=>c[0]==='getWidgetsState').length===4")
        lang(p,'zh'); p.evaluate('widgetTest.push({offsetX:183,width:532})')
        expect(failed).to_have_attribute('aria-checked','true')
        p.evaluate('widgetTest.release()')
        expect(material).to_have_attribute('aria-checked','true')
        route(p,'widgets','widget')
        expect(row.locator('.startup-detail-line')).to_contain_text('183, 0')
        expect(row.locator('.startup-detail-value').first).to_have_text('532×195')

        # In-flight card appearance does not steal focus after the user leaves. Its original
        # keyboard interaction on the catalog returns focus to the newly checked option.
        if not details.evaluate('e=>e.open'): summary.click()
        override=row.locator('[data-widget-appearance-choice=transparent]')
        p.evaluate("widgetTest.next('setWidgetAppearanceOverride','hold')")
        override.focus(); override.press('Space')
        expect(override).to_be_disabled()
        lang(p,'it'); expect(override).to_be_disabled()
        focus=p.locator('#vm-tab-widgets-launcher')
        focus.focus(); focus.press('Enter')
        count=rows(p)
        p.evaluate("widgetTest.release('setWidgetAppearanceOverride')")
        expect(focus).to_be_focused()
        assert rows(p)==count
        route(p,'widgets','widget')
        expect(override).to_be_enabled()
        expect(override).to_have_attribute('aria-checked','true')
        other=row.locator('[data-widget-appearance-choice=acrylic]')
        other.focus();other.press('Space')
        expect(other).to_have_attribute('aria-checked','true')
        expect(other).to_be_focused()


def native_navigation(browser, root, installer=True, epoch=0, initial=None):
    setup = f'window.installerClock={json.dumps(installer)};window.initialSurfaceEpoch={epoch};\n'
    with app(browser, root, hash='#widgets', initial=initial, fixture=setup + RESTORE_HOST) as p:
        monitor = p.locator('[data-widget-monitor][data-widget-type=clock]')
        projected = "__voltSettings.get().widgets.items.find(i=>i.type==='clock').monitorId"
        if initial == 'hold':
            p.evaluate('wpf.push()')  # Rich state can outrun the cold GET.
        expect(monitor).to_have_value('A')
        p.evaluate("wpf.replaceDisplay('C'); wpf.navigation(); wpf.navigation(); wpf.focus(false); wpf.focus(true); wpf.replay()")
        settled(p)
        assert read_count(p, 'getWidgetsState') == 1, (installer, epoch, initial, 'Navigation must reuse the bootstrap GET')
        assert p.evaluate(projected) == 'A', 'Thin persisted settings must not replace the detached primary monitor'
        if initial == 'hold':
            p.evaluate('wpf.releaseRead()')  # The old A/B snapshot must not supersede the newer rich A/C push.
        expect(monitor.locator('option[value=C]')).to_have_count(1)

        # An already-known recovery must survive an interleaved navigation echo at the next epoch.
        p.evaluate("epoch=>{wpf.hide(); wpf.replaceDisplay('D'); wpf.holdRead(); wpf.resume(epoch+1); wpf.navigation()}", epoch)
        assert read_count(p, 'getWidgetsState') == 2
        p.evaluate('wpf.releaseRead()')
        expect(monitor.locator('option[value=D]')).to_have_count(1)
        # Bridge reconnect, unlike focus or navigation, requires a read even at the same epoch.
        p.evaluate("document.dispatchEvent(new CustomEvent('bridge:reconnected')); wpf.navigation()")
        assert read_count(p, 'getWidgetsState') == 2, 'Navigation alone does not consume the reconnect'
        p.evaluate('wpf.replay()')
        settled(p)
        assert read_count(p, 'getWidgetsState') == 3


def native_document_bootstrap(browser, root):
    native_navigation(browser, root)  # Installer-enabled Clock, no persisted monitor assignment.
    for initial in (None, 'hold'):
        native_navigation(browser, root, installer=False, epoch=4, initial=initial)  # Fresh/reloaded renderer, existing host.
    # The app can hydrate at epoch 4, miss a push, and receive its first NavigationCompleted
    # replay only after the native surface reached epoch 5. The navigation began at 4.
    with app(browser, root, hash='#widgets', fixture='window.initialSurfaceEpoch=4;\n' + RESTORE_HOST) as p:
        monitor = p.locator('[data-widget-monitor][data-widget-type=clock]')
        expect(monitor.locator('option[value=B]')).to_have_count(1)
        p.evaluate("wpf.hide(); wpf.replaceDisplay('C'); wpf.resume(4)")
        expect(monitor.locator('option[value=C]')).to_have_count(1)
        assert read_count(p, 'getWidgetsState') == 2, 'Delayed navigation must not absorb a newer visibility gap'


def native_restore_topology(browser, root):
    with app(browser, root, hash='#widgets', fixture=RESTORE_HOST) as p:
        monitor = p.locator('[data-widget-monitor][data-widget-type=clock]')
        options = lambda: monitor.locator('option').evaluate_all('(os)=>os.map(o=>o.value)')
        expect(monitor).to_have_value('A')
        assert options() == ['A','B']
        p.evaluate('wpf.navigation(); wpf.focus(false); wpf.focus(true)')
        settled(p)
        assert read_count(p, 'getWidgetsState') == 1, 'No duplicate cold-start or ordinary focus read'
        # No persisted placement changes; all widgets are on A. B is replaced while invisible.
        p.evaluate('wpf.hide(); wpf.replaceDisplay(); wpf.resume()')
        settled(p)
        assert options() == ['A','C'], 'Native resume must refresh even when every saved placement matches'
        assert read_count(p, 'getWidgetsState') == 2
        p.evaluate('wpf.focus(false); wpf.focus(true); wpf.replay()')
        settled(p)
        assert read_count(p, 'getWidgetsState') == 2


def native_restore_pending_read(browser, root):
    with app(browser, root, hash='#widgets', initial='hold', fixture=RESTORE_HOST) as p:
        p.evaluate('wpf.push()')  # Makes the UI usable while the older boot GET is in flight.
        row = p.locator('[data-widget-row][data-widget-type=clock]')
        pin = row.locator('[data-widget-pin]')
        expect(row.locator('[data-widget-monitor]')).to_have_value('A')
        expect(pin).to_have_attribute('data-pinned','true')
        pin.click()
        wait(p, "qa.calls.some(c=>c[0]==='setWidgetPinned' && c[1].pinned===false)")
        p.evaluate('wpf.drag(); wpf.hide(); wpf.releasePin()')  # Unrelated push won; mutation push dropped.
        p.evaluate('wpf.resume()')
        p.evaluate('wpf.releaseRead()')
        settled(p)
        expect(pin).to_have_attribute('data-pinned','false',timeout=1500)
        expect(row.locator('.startup-detail-line')).to_contain_text('49, 0')
        actual = p.evaluate("__voltSettings.get().widgets.items.find(i=>i.type==='clock')")
        assert (actual['pinned'], actual['offsetX']) == (False,49)
        assert read_count(p, 'getWidgetsState') == 2, 'One fresh read after the native recovery fence'


def native_restore_coalesces(browser, root):
    with app(browser, root, hash='#widgets', initial='hold', fixture=RESTORE_HOST) as p:
        monitor = p.locator('[data-widget-monitor][data-widget-type=clock]')
        p.evaluate('wpf.push()')
        expect(monitor).to_have_value('A')
        # A boot read + first recovery can hang. Two more gaps share only one successor.
        p.evaluate("wpf.holdRead(); wpf.hide(); wpf.replaceDisplay('C'); wpf.resume()")
        p.evaluate("wpf.hide(); wpf.replaceDisplay('D'); wpf.resume(); wpf.hide(); wpf.replaceDisplay('E'); wpf.resume()")
        assert read_count(p, 'getWidgetsState') == 2
        p.evaluate('wpf.releaseRead()')
        expect(monitor.locator('option[value=E]')).to_have_count(1)
        p.evaluate('wpf.releaseRead()')  # Delayed C cannot replace E.
        settled(p)
        assert monitor.locator('option').evaluate_all('(os)=>os.map(o=>o.value)') == ['A','E']
        assert read_count(p, 'getWidgetsState') == 3

        # A failed reconciliation does not poll on focus. The next fresh host replay retries.
        p.evaluate("wpf.failRead(); wpf.hide(); wpf.replaceDisplay('F'); wpf.resume()")
        settled(p)
        assert read_count(p, 'getWidgetsState') == 4
        p.evaluate('wpf.focus(false); wpf.focus(true)')
        settled(p)
        assert read_count(p, 'getWidgetsState') == 4
        p.evaluate("document.dispatchEvent(new CustomEvent('bridge:reconnected')); wpf.replay()")
        expect(monitor.locator('option[value=F]')).to_have_count(1)
        assert read_count(p, 'getWidgetsState') == 5


def superseded_recovery(browser, root):
    with app(browser, root, hash='#widgets', fixture=RESTORE_HOST) as p:
        monitor = p.locator('[data-widget-monitor][data-widget-type=clock]')
        expect(monitor).to_have_value('A')
        # C was briefly present in a previous visibility epoch. Once D's epoch is known,
        # even C's first-to-settle reply must not publish that retired topology.
        p.evaluate("wpf.holdRead(); wpf.hide(); wpf.replaceDisplay('C'); wpf.resume()")
        p.evaluate("wpf.holdRead(); wpf.hide(); wpf.replaceDisplay('D'); wpf.resume()")
        p.evaluate('wpf.releaseRead()')
        settled(p)
        assert monitor.locator('option').evaluate_all('(os)=>os.map(o=>o.value)') == ['A','B']
        p.evaluate('wpf.releaseRead()')
        expect(monitor.locator('option[value=D]')).to_have_count(1)
        assert read_count(p, 'getWidgetsState') == 3


def labels_and_devices(browser, root):
    # Literal snapshots from the shipped catalogs, including Position vs Widget position.
    labels={'en':['Active','On top','Appearance','Size','Monitor','Widget position','Position','Disabled'],
            'it':['Attivo','In primo piano','Aspetto','Dimensione','Monitor','Posizione widget','Posizione','Disattivo'],
            'es':['Activo','Fijado','Aspecto','Tamaño','Monitor','Posición del widget','Posición','Desactivado'],
            'zh':['已启用','置顶','外观','尺寸','显示器','小部件位置','位置','已停用']}
    with app(browser,root) as p:
        for code,expected in labels.items():
            route(p,'settings');lang(p,code);route(p,'widgets')
            row=p.locator('[data-widget-row][data-widget-type=clock]')
            expect(row).to_be_visible()
            keys=['widget_status_active','widget_pinned_badge','widget_appearance_override','widget_detail_size',
                  'widget_monitor_selector','widget_position_selector','widget_detail_position']
            actual=[row.locator('[data-i18n='+k+']').text_content() for k in keys]
            actual.append(p.locator('[data-widget-row][data-widget-type=brightness] [data-i18n=widget_status_disabled]').text_content())
            assert actual==expected,(code,actual,expected)
            assert row.locator('[data-widget-monitor] option').count()==2
    with app(browser,root,battery=False,hash='#widgets') as p:
        expect(p.locator('[data-widget-row]')).to_have_count(11)
        expect(p.locator('[data-widget-row]:visible')).to_have_count(10)
        expect(p.locator('[data-widget-row][data-widget-type=brightness]')).to_be_hidden()
        p.evaluate('widgetTest.brightness(true)')
        expect(p.locator('[data-widget-row]:visible')).to_have_count(11)
        expect(p.locator('[data-widget-toggle][data-widget-type=brightness]')).to_be_visible()


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root',type=Path,default=HERE.parents[1]/'src/VoltManager/wwwroot')
    parser.add_argument('--chromium')
    args=parser.parse_args()
    with sync_playwright() as pw, pw.chromium.launch(executable_path=args.chromium) as browser:
        for case in (offscreen,bootstrap,labels_and_devices,overlap,native_document_bootstrap,native_restore_topology,native_restore_pending_read,native_restore_coalesces,superseded_recovery):
            case(browser,args.root.resolve())
            print(case.__name__,'PASS',flush=True)


if __name__=='__main__':
    main()

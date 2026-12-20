"""Exercise the shipped UI via real browser input and a stateful, inert WebView2 boundary.

First point --observe at the exact 517 wwwroot, then --reference at its JSON on
an unchanged Chromium executable. --shots is optional. No native OS calls are made.
"""
import argparse
import json
import re
from contextlib import contextmanager
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from dashboard import HERE, open_context, route, wait, widget_matrix

PROFILES = [(1100, 720, True), (1000, 620, False)]
LANGS = ('it', 'en', 'es', 'zh')
PANELS = {'awake': ('power-plans', 'keep-awake'), 'gaming': ('automations', 'gaming'),
          'schedule': ('automations', 'scheduled')}
POWER_METHODS = ('setKeepAwakeSafety', 'setKeepAwake', 'setGamingMode', 'setIdlePowerGuardEnabled',
                 'setIdlePowerGuardSettings', 'refreshHeavyAppDetection', 'pickAppPowerProfileExecutable',
                 'schedulePowerAction', 'cancelScheduledPowerAction', 'executePowerAction')


def box(el):
    """The visible rectangle after intersecting every clipping ancestor on each axis.
    A button inside an overflow:hidden row can be unreachable despite zero body overflow.
    """
    return el.evaluate('''e => {
      let r=e.getBoundingClientRect(), l=Math.max(0,r.left), t=Math.max(0,r.top),
          b=Math.min(innerHeight,r.bottom), h=Math.min(innerWidth,r.right);
      let clipLeft=0, clipRight=innerWidth;
      for(let p=e.parentElement;p;p=p.parentElement){let s=getComputedStyle(p), g=p.getBoundingClientRect();
        if (/auto|scroll|hidden|clip/.test(s.overflowX)) {clipLeft=Math.max(clipLeft,g.left);clipRight=Math.min(clipRight,g.right)}
        if (/auto|scroll|hidden|clip/.test(s.overflowY)) {t=Math.max(t,g.top);b=Math.min(b,g.bottom)}
      }
      l=Math.max(l,clipLeft); h=Math.min(h,clipRight);
      const cx=(r.left+r.right)/2,cy=(r.top+r.bottom)/2, hit=document.elementFromPoint(cx,cy);
      return {top:Math.round(r.top*10)/10,bottom:Math.round(r.bottom*10)/10,width:Math.round(r.width*10)/10,
        clipX:Math.max(0,clipLeft-r.left,r.right-clipRight),inView:r.width>0&&r.height>0&&h-l>=r.width-1&&b-t>=r.height-1,
        hits:!!hit&&(hit===e||e.contains(hit))};
    }''')


def label_clip(tab):
    return tab.evaluate("""e=>{
        const nav=e.closest('[role=tablist]'), n=nav.getBoundingClientRect(),
          r=e.getBoundingClientRect(), label=e.lastElementChild.getBoundingClientRect();
        return {button:Math.max(0,n.left-r.left,r.right-n.right),
            text:Math.max(0,n.left-label.left,label.right-n.right),scroll:nav.scrollLeft};
    }""")


def clipped_controls(panel):
    return panel.evaluate("""root=>[...root.querySelectorAll('button,input,select,summary,[role=switch]')]
      .filter(e=>e.getBoundingClientRect().width>0).flatMap(e=>{
        const r=e.getBoundingClientRect(); let left=0,right=innerWidth;
        for (let n=e.parentElement;n;n=n.parentElement) {
          if (/auto|scroll|hidden|clip/.test(getComputedStyle(n).overflowX)) {
            let b=n.getBoundingClientRect();left=Math.max(left,b.left);right=Math.min(right,b.right);
          }
        }
        const spill=Math.max(0,left-r.left,r.right-right,r.right-root.getBoundingClientRect().right);
        return spill>1?[[e.id||e.textContent.trim(),spill]]:[];
      })""")


def path_geometry(row):
    return row.evaluate("""e=>{
      const p=e.querySelector('.heavy-app-path'), b=e.getBoundingClientRect(),
        text=p.getBoundingClientRect(),remove=e.querySelector('button').getBoundingClientRect();
      const a=document.createRange();a.selectNodeContents(p);const lines=[...a.getClientRects()];
      return {lineCount:lines.length, labelToRow:Math.max(0,b.left-text.left,text.right-b.right),
        textOverflow:Math.max(0,...lines.map(x=>Math.max(text.left-x.left,x.right-text.right))),
        deleteOverlap:Math.max(0,...lines.filter(x=>x.bottom>remove.top && x.top<remove.bottom)
           .map(x=>Math.min(x.right,remove.right)-Math.max(x.left,remove.left)))};
    }""")


def copy_length(panel):
    # Count actual text nodes with a layout box. Exclude icon-font glyph names,
    # option menus when closed, and hidden details rather than counting HTML bytes.
    return panel.evaluate('''p=>{let it=document.createTreeWalker(p,NodeFilter.SHOW_TEXT), len=0,n;
      while(n=it.nextNode()){const e=n.parentElement;if(!e||e.closest('.material-symbols-outlined,select,script,style,[aria-hidden=true]'))continue;
        let d=e.closest('details:not([open])');if(d && !d.querySelector('summary')?.contains(n))continue;
        let r=document.createRange();r.selectNodeContents(n);if([...r.getClientRects()].some(x=>x.width>0&&x.height>0))len+=n.textContent.trim().length;
      }return len;}''')


@contextmanager
def app(browser, args, lang='en', profile=PROFILES[0]):
    w,h,battery=profile
    extra=(HERE/'power-host.js').read_text() + '\n' + (HERE/'route-probe.js').read_text() + ';'
    ctx,p,errors=open_context(browser,args.root.resolve(),battery,w,h,lang=lang,init=extra)
    try:
        p.goto('https://app.local/index.html');wait(p,'window.VoltUiReorg?.ready && !!window.__voltSettings')
        expect(p.locator('html')).to_have_attribute('lang',lang)
        expect(p.locator('html')).to_have_attribute('data-vm-has-battery',str(battery).lower())
        p.evaluate('document.fonts.ready');p.mouse.move(1,1)
        yield p
        assert not p.evaluate('qa.csp'), p.evaluate('qa.csp')
        # Host.fail intentionally reports our injected rejection as a console error.
        expected = [s for s in errors if 'QA_DENIED_' not in s]
        assert not expected, expected
        assert not p.evaluate("qa.calls.filter(c=>c[0]==='logError')"), 'unhandled page errors sent to the host'
    finally: ctx.close()


def tab(p, kind):
    group,sub=PANELS[kind];route(p,group);route(p,group,sub)
    scope=p.locator(f'#vm-panel-{group}-{sub}')
    anchor={'awake':'#keep-awake-panel','gaming':'#heavy-app-state-label','schedule':'#schedule-panel'}[kind]
    expect(scope.locator(anchor)).to_be_attached();return scope


def top(p):
    p.locator('#main-content').evaluate('e=>e.scrollTop=0');p.mouse.move(1,1)


def calls(p,method): return p.evaluate('m=>qa.calls.filter(c=>c[0]===m).map(c=>c[1])',method)


def change(p,selector,value):
    q=p.locator(selector);q.fill(value);q.press('Tab')


def visible_switch(p,selector):
    q=p.locator(selector);expect(q).to_be_visible();expect(q).to_have_role('switch')
    expect(q).to_have_accessible_name(re.compile(r'\S'))
    return q


def disclosure(p,root,control):
    # Open only the native parent disclosures of this control via actual summary clicks.
    result=root.locator(control)
    parent = result.locator('xpath=ancestor::*[@data-vm-detail-panel]')
    if parent.count() and not parent.is_visible():
        tab = parent.get_attribute('aria-labelledby')
        p.locator('#'+tab).click()
        expect(parent).to_be_visible()
    for i in range(result.locator('xpath=ancestor::details').count()):
        d=result.locator('xpath=ancestor::details').nth(i)
        if not d.evaluate('e=>e.open'): d.locator(':scope > summary').click()
    return result


def snap(p,args,name):
    if args.shots:
        args.shots.mkdir(exist_ok=True,parents=True)
        p.screenshot(path=args.shots/(name+'.png'),animations='disabled',caret='hide')


def layout(browser,args):
    cases={}
    for lang in LANGS:
        for profile in PROFILES:
            w,h,battery=profile;label=f'{lang}-{w}x{h}'
            with app(browser,args,lang,profile) as p:
                case=cases[label]={}
                p.evaluate('window.firstManual=document.getElementById("pref-gaming-mode-home")');assert p.evaluate('!!firstManual')
                for name in ('awake','gaming','schedule'):
                    panel=tab(p,name);top(p)
                    group,sub=PANELS[name]
                    q=case[name]={'defaultCharacters':copy_length(panel),'clippedControls':clipped_controls(panel),
                                  'selectedTab':label_clip(p.locator(f'#vm-tab-{group}-{sub}'))}
                    if not args.observe:
                        assert not q['clippedControls'] and q['selectedTab']['text'] <= 1, (label, name, q)
                    snap(p,args,label+'-'+name)
                    if name=='awake':
                        main=p.locator('#pref-keep-awake-toggle');q['primary']=box(main)
                        q['manualRole']=main.get_attribute('role') or main.evaluate('e=>e.tagName')
                        safety=disclosure(p,panel,'#keep-awake-max-input');expect(safety).to_be_visible()
                        q['batteryVisible']=p.locator('#pref-keep-awake-battery').is_visible()
                        assert q['batteryVisible']==battery, (label,q)
                        if not args.observe:
                            visible_switch(p,'#toggle-keep-awake-toggle')
                            expect(safety).to_have_accessible_name(re.compile(r'\S'))
                            assert q['primary']['inView'] and q['primary']['hits'],(label,q)
                    elif name=='gaming':
                        q['manualNodePreserved']=p.evaluate('firstManual.isConnected && firstManual===document.getElementById("pref-gaming-mode-home")')
                        if not args.observe: assert q['manualNodePreserved'],(label,q)
                        for id in ('#pref-heavy-main','#pref-idle-main'):
                            source=panel.locator(id);expect(source).to_be_visible();q[id]=box(source)
                            if not args.observe: assert q[id]['clipX']<=1,(label,id,q[id])
                    else:
                        preset=panel.locator('[data-minutes="30"]');expect(preset).to_be_visible()
                        q['initial30Selected']=preset.get_attribute('aria-pressed')=='true'
                        paint='e=>[getComputedStyle(e).backgroundColor,getComputedStyle(e).color,getComputedStyle(e).borderColor,getComputedStyle(e).fontWeight]'
                        q['selectionPaintDiffers']=preset.evaluate(paint)!=panel.locator('[data-minutes="45"]').evaluate(paint)
                        q['primary']=box(panel.locator('#btn-schedule-action'))
                        if not args.observe:
                            assert q['initial30Selected'] and q['selectionPaintDiffers'] and q['primary']['inView'] and q['primary']['hits'], (label,q)
                            expect(panel.locator('#btn-schedule-action')).to_have_accessible_name(re.compile(r'\S'))
                # Arrow navigation in both directions and a real pointer on the edge
                # of a partially exposed tab. Only the selected tab must be exposed:
                # horizontal overflow of the rail itself is intentional.
                qlast=p.locator('#vm-tab-automations-scheduled');qfirst=p.locator('#vm-tab-automations-rules')
                qlast.focus();p.keyboard.press('Home');expect(qfirst).to_be_focused();left=label_clip(qfirst)
                nav=qfirst.locator('xpath=..'); nav_box=nav.bounding_box(); timer_box=qlast.bounding_box()
                right_corner=min(nav_box['x']+nav_box['width']-3,timer_box['x']+timer_box['width']-3)
                if right_corner>=timer_box['x']+1:
                    p.mouse.click(right_corner,timer_box['y']+timer_box['height']/2)
                    expect(qlast).to_have_attribute('aria-selected','true');right=label_clip(qlast)
                else:
                    qfirst.press('End');expect(qlast).to_be_focused();right=label_clip(qlast)
                nav.evaluate('e=>e.scrollLeft=0')  # e.g. user panned the rail before leaving
                route(p,'overview'); route(p,'automations');expect(qlast).to_have_attribute('aria-selected','true')
                restored=label_clip(qlast)
                case['navEdge']={'first':left,'last':right,'reentry':restored}
                if not args.observe:
                    assert max(v['text'] for v in case['navEdge'].values())<=1, (label,'selected tab unreachable',case['navEdge'])
                    assert p.locator('#main-content').evaluate('e=>e.scrollTop')==0, 'revealing a tab scrolled page content'
                assert not [m for m in POWER_METHODS if calls(p,m)], (label, 'viewing wrote to host')
            print('layout',label,flush=True)
    return cases


def motion(browser,args):
    with app(browser,args) as p:
        nav=lambda view:p.locator(f'#nav-list a[data-view="{view}"]')
        def step(view,key=False,mode=None):
            q=nav(view);p.evaluate('o=>qaProbe.arm(o)',{'view':view,'mode':mode})
            if key: q.focus();p.keyboard.press('Enter')
            else: q.click()
            wait(p,'qaProbe.done',timeout=4000);r=p.evaluate('qaProbe.result()')
            assert r['routeNow'] and r['focusedNow'], (view,r)
            assert len(r['frames'])>=4,(view,'insufficient sampling')
            assert r['oneRoute'], (view,'two active pages')
            return r
        # Tab then Enter, independent of Playwright's own click animation checks.
        nav('overview').focus();p.keyboard.press('Tab');expect(nav('monitoring')).to_be_focused()
        normal=step('monitoring',key=True);same=step('monitoring')
        p.emulate_media(reduced_motion='reduce');reduced=step('power-plans');p.emulate_media(reduced_motion='no-preference')
        hidden=step('automations',mode='hideAfterStart');p.evaluate('qa.visibility(false)')
        # Slowing only browser animations makes the OS preference change reproducible
        # without stretching any application timers. Normal navigation above is unaltered.
        cdp=p.context.new_cdp_session(p);cdp.send('Animation.enable');cdp.send('Animation.setPlaybackRate',{'playbackRate':0.2})
        p.evaluate('o=>qaProbe.arm(o)',{'view':'system-tools'});nav('system-tools').click()
        if not args.observe: wait(p,'qaProbe.active().length>0')
        p.emulate_media(reduced_motion='reduce');p.evaluate('qaProbe.settle()')
        assert not p.evaluate('qaProbe.active().length'), 'dynamic reduced motion did not cancel before second paint'
        wait(p,'qaProbe.done');dynamic=p.evaluate('qaProbe.result()')
        expect(p.locator('#view-system-tools')).to_be_visible();assert not p.evaluate('qaProbe.active().length')
        cdp.send('Animation.setPlaybackRate',{'playbackRate':1});p.emulate_media(reduced_motion='no-preference')
        # Rapid physical clicks without locator stabilization or synthetic DOM dispatch.
        coords=[]
        for v in ('monitoring','settings','power-plans','overview'):
            r=nav(v).bounding_box();coords.append((r['x']+r['width']/2,r['y']+r['height']/2))
        for x,y in coords:p.mouse.click(x,y)
        expect(p.locator('.vm-reorg-view:visible')).to_have_count(1);expect(nav('overview')).to_be_focused();expect(p.locator('#view-overview')).to_be_visible()
        p.mouse.move(1,1)
        # Cross one actual independent status watchdog first, then sample a quiet window
        # well before the next tick. Probe rAFs are the original, uninstrumented frames.
        before=p.evaluate('qa.counts().statusTimerTicks');wait(p,'n=>qa.counts().statusTimerTicks>n',before,timeout=8000)
        p.evaluate('qaProbe.settle()');a=p.evaluate('({counts:qa.counts(), animations:qaProbe.continuous()})')
        p.wait_for_timeout(420);b=p.evaluate('({counts:qa.counts(), animations:qaProbe.continuous()})')
        rest={'ms':420,'scriptFrames':b['counts']['frames']-a['counts']['frames'],
              'statusWatchdog':b['counts']['statusTimerTicks']-a['counts']['statusTimerTicks'],
              'separateWatchdogTicks':a['counts']['statusTimerTicks']-before,'intervals':b['counts']['intervals'],
              'continuousBefore':a['animations'],'continuousAfter':b['animations']}
        if not args.observe:
            assert normal['markerIntermediate'] or normal['headingIntermediate'],('no rendered feedback',normal)
            assert sorted(normal['effectTargets'])==['heading','marker'],normal
            assert not same['effectTargets'] and not reduced['effectTargets'],(same,reduced)
            assert hidden['beforeHide'] and hidden['afterHide']==0,(hidden,'visibility did not cancel')
            assert rest['separateWatchdogTicks']==1 and rest['scriptFrames']==0 and rest['statusWatchdog']==0,(rest,'idle work')
        return {'normal':normal,'same':same,'reduced':reduced,'hidden':hidden,'dynamic':dynamic,'idle':rest}


def change_cpu(p,value):
    route(p,'automations');route(p,'automations','rules')
    disclosure(p,p.locator('#vm-panel-automations-rules'),'#cpu-sample-interval')
    change(p,'#cpu-sample-interval',str(value))
    wait(p,'v=>qa.calls.some(c=>c[0]==="saveSettings" && c[1].cpuAutomation?.sampleIntervalSeconds===v)', value)
    return calls(p,'saveSettings')


def settings_race(browser,args,action,*,settle_first=False):
    with app(browser,args) as p:
        tab(p,'awake');expect(p.locator('#keep-awake-max-input')).to_have_value('0')
        p.evaluate("a=>qa.power.next('setKeepAwakeSafety',a)",action);change(p,'#keep-awake-max-input','43')
        wait(p,"qa.power.pending('setKeepAwakeSafety')");native_before=p.evaluate("qa.power.state('awake').maxMinutes")
        assert native_before==(43 if action=='late-echo' else 0),('fixture did not model commit-before-echo',native_before)
        def release():
            p.evaluate("qa.power.release('setKeepAwakeSafety')"); p.evaluate('qaProbe.settle()')
        if settle_first: release()
        saves=change_cpu(p,9);full_write=saves[-1]['keepAwake']['maxMinutes']
        if not settle_first: release()
        cache_before_reentry=p.evaluate('__voltSettings.get().keepAwake.maxMinutes');tab(p,'awake')
        result={'nativeBeforeEcho':native_before,'unrelatedWriteMax':full_write,'cacheAfterEcho':cache_before_reentry,
            'nativeAfterEcho':p.evaluate("qa.power.state('awake').maxMinutes"),
            'cpuSaved':p.evaluate("qa.power.state('settings').cpuAutomation.sampleIntervalSeconds"),
            'onReentry':p.locator('#keep-awake-max-input').input_value()}
        if settle_first and not args.observe:
            assert result['nativeAfterEcho']==0 and result['unrelatedWriteMax']==0, result
        if action=='late-echo': assert [result[k] for k in ('unrelatedWriteMax','nativeAfterEcho','cacheAfterEcho')]==[43,43,43],result
        # When the unrelated full save lands *before* a denial, report separately from
        # rollback-before-save: SettingsRpcHandler does not protect keepAwake in full saves.
        return result


def awake_flow(browser,args):
    with app(browser,args) as p:
        panel=tab(p,'awake'); toggle=visible_switch(p,'#toggle-keep-awake-toggle');status=p.locator('#keep-awake-status')
        def state(data): p.evaluate("x=>qa.power.update('awake',x)",data)
        state({'enabled':False,'applied':True,'automationRequested':True,'message':'active'})
        expect(toggle).not_to_be_checked();expect(status).to_have_attribute('data-active','true');auto=status.inner_text()
        state({'enabled':True,'applied':False,'automationRequested':False,'message':'inactive'})
        expect(toggle).to_be_checked();expect(status).to_have_attribute('data-active','false');not_applied=status.inner_text()
        assert re.search(r'profile|automation',auto,re.I) and re.search(r'not|unavailable|couldn.t|unable',not_applied,re.I),(auto,not_applied)
        state({'enabled':False,'applied':False,'automationRequested':False,'maxMinutes':0,'message':'inactive'})
        # Tab all the way from the selected subnav to the real, accessible switch.
        p.locator('#vm-tab-power-plans-keep-awake').focus()
        for _ in range(10):
            p.keyboard.press('Tab')
            if toggle.evaluate('e=>e===document.activeElement'): break
        expect(toggle).to_be_focused();p.keyboard.press('Space');expect(toggle).to_be_checked()
        assert calls(p,'setKeepAwake')==[{'enabled':True}],calls(p,'setKeepAwake')
        p.evaluate("qa.power.next('setKeepAwakeSafety','deny')");change(p,'#keep-awake-max-input','43')
        wait(p,"qa.power.pending('setKeepAwakeSafety')");assert calls(p,'setKeepAwakeSafety')==[{'maxMinutes':43}]
        # Settle the refusal first: the next unrelated full save must not resend 43.
        p.evaluate("qa.power.release('setKeepAwakeSafety')")
        expect(p.locator('#keep-awake-max-input')).to_have_value('0')
        alert=p.locator('#keep-awake-max-error');expect(alert).to_be_visible();error=alert.inner_text();assert error.strip()
        state({'enabled':False,'applied':True,'automationRequested':True});expect(alert).to_have_text(error)
        saves=change_cpu(p,9);assert saves[-1]['keepAwake']['maxMinutes']==0,saves[-1]['keepAwake']
        assert p.evaluate("qa.power.state('settings').cpuAutomation.sampleIntervalSeconds")==9
        p.evaluate("qa.power.next('getKeepAwakeState','old-read')");tab(p,'awake');wait(p,"qa.power.pending('getKeepAwakeState')")
        state({'enabled':False,'applied':False,'automationRequested':False,'message':'auto_off_timeout','lastAutoDisableReason':'timeout'})
        after_new=status.inner_text();p.evaluate("qa.power.release('getKeepAwakeState')");expect(status).to_have_text(after_new)
        expect(toggle).not_to_be_checked();assert after_new!=auto
        return {'automated':auto,'requestedNotApplied':not_applied,'safetyRejected':error,'laterEvent':after_new,
                'unrelatedSample':saves[-1]['cpuAutomation']['sampleIntervalSeconds'],'persistedMax':saves[-1]['keepAwake']['maxMinutes'],
                'commands':[c for c in p.evaluate('qa.calls') if c[0] in POWER_METHODS]}


def gaming_flow(browser,args,lang,profile):
    longpath='C:\\Games\\'+('A very long installation directory\\'*5)+'Production Game.exe'
    medium='D:\\Games\\Arcade\\Separate.exe';ordinary='C:\\Games\\Adventure\\Game.exe'
    with app(browser,args,lang,profile) as p:
        p.evaluate('window.firstManual=document.querySelector("#pref-gaming-mode-home")');panel=tab(p,'gaming')
        assert p.evaluate('firstManual===document.querySelector("#pref-gaming-mode-home") && firstManual.isConnected')
        ctrl=visible_switch(p,'#toggle-gaming-mode-home');ctrl.focus();p.keyboard.press('Enter');expect(ctrl).to_be_checked()
        assert calls(p,'setGamingMode')==[{'enabled':True}]
        # Manual override, detected processes and idle protection are three different host states.
        p.evaluate("a=>qa.power.update('heavy',{active:true,gameActive:true,detectedCount:1,activeProcesses:[a]})",{
            'name':'OracleGame.exe','kind':'game','path':longpath,'reason':'userAlwaysGame','confidenceLevel':'confirmed',
            'confidenceScore':91,'workingSetMb':1024,'evidence':[]})
        expect(p.locator('#heavy-app-count')).to_have_text('1');det=disclosure(p,panel,'#heavy-app-list');expect(det).to_contain_text('OracleGame.exe')
        idle=p.locator('#idle-status');p.evaluate("qa.power.update('idle',{enabled:true,active:false,idleMinutes:10,idleSeconds:120,message:'waiting'})")
        idle_wait=idle.inner_text();p.evaluate("qa.power.update('idle',{enabled:true,active:true,message:'active'})");idle_active=idle.inner_text();assert idle_wait.strip() and idle_active.strip() and idle_wait!=idle_active
        expect(ctrl).to_be_checked()
        # Real pick RPC, move the same executable between policies and verify both row and
        # persisted list. Get a geometric and hit-test oracle for delete before every move.
        paths=[('always',ordinary),('priority',longpath),('never',medium),('always',longpath)]
        rows={};keys={'always':'alwaysGamePaths','priority':'priorityApplicationPaths','never':'neverGamePaths'}
        for policy,path in paths:
            add=disclosure(p,panel,f'.heavy-rules-add[data-list="{policy}"]');p.evaluate('path=>qa.power.pick(path)',path);add.click()
            row=panel.locator(f'#heavy-rules-{policy}-list .heavy-rule-row').filter(has_text=path.split('\\')[-1]);expect(row).to_have_count(1)
            # The full path must be recoverable even if a narrow row truncates the text.
            assert row.evaluate('(e,path)=>[...e.querySelectorAll("[title]")].some(n=>n.title===path) || e.innerText.includes(path)',path),path
            remove=row.locator('.heavy-rules-remove');remove.scroll_into_view_if_needed();rect=box(remove);word=path_geometry(row);rows[policy+'-'+str(len(path))]={'delete':rect,'path':word}
            assert word['lineCount']>0 and max(word['labelToRow'],word['textOverflow'],word['deleteOverlap'])<=1,(lang,profile,policy,word)
            if path==longpath: assert word['lineCount']>=2,(lang,'long path did not wrap')
            if policy=='always' and path==longpath: snap(p,args,f'{lang}-{profile[0]}-applications')
            assert rect['inView'] and rect['hits'] and rect['clipX']<=1,(lang,profile,policy,rect)
        key=keys['always'];wait(p,'([k,path])=>qa.power.state("settings").heavyAppDetection[k].includes(path)',[key,longpath])
        before=p.evaluate('qa.power.state("settings").heavyAppDetection');assert before[key]==[ordinary,longpath] and before[keys['priority']]==[] and before[keys['never']]==[medium],before
        remove=panel.locator('#heavy-rules-always-list .heavy-rule-row').filter(has_text='Production Game.exe').locator('.heavy-rules-remove');remove.click()
        wait(p,'([k,path])=>!qa.power.state("settings").heavyAppDetection[k].includes(path)',[key,longpath]);route(p,'overview');tab(p,'gaming')
        expect(ctrl).to_be_checked();assert p.evaluate('firstManual===document.querySelector("#pref-gaming-mode-home")')
        assert len(calls(p,'pickAppPowerProfileExecutable'))==4
        return {'checkedRemoveGeometry':rows,'idleWaiting':idle_wait,'idleApplied':idle_active,
                'policiesBeforeDelete':{k:before[k] for k in keys.values()},'pickCalls':len(calls(p,'pickAppPowerProfileExecutable'))}


def scheduled_flow(browser,args,lang,profile):
    # Translation oracle independent of CSS and of ARIA alone. A stray English CTA
    # in the Chinese editor or an active English verb on the Italian card must fail.
    verbs={'it':('sostitui','annull|scart|mantien'),'en':('replac','discard|cancel|keep'),
           'es':('reemplaz|sustit','descart|cancel|conserv'),'zh':('替换|更换|取代','放弃|取消|保留')}[lang]
    with app(browser,args,lang,profile) as p:
        # A pushed schedule while overview is open must update its own status without
        # having visited the schedule page (so it cannot read hidden panel visibility).
        dash=p.locator('#ov-auto-scheduled');none=dash.inner_text()
        day={'enabled':True,'mode':'daily','action':'restart','dailyTime':'23:47','delayMinutes':None,'executeAtUtc':None,'remainingSeconds':0}
        p.evaluate("s=>qa.power.update('schedule',s)",day)
        expected={'it':'Programmato','en':'Scheduled','es':'Programado','zh':'已计划'}[lang]
        expect(dash).to_have_text(expected,timeout=1400)
        panel=tab(p,'schedule');old=panel.locator('#schedule-active');expect(old).to_be_visible();expect(old).to_contain_text('23:47')
        route(p,'overview');tab(p,'schedule');expect(old).to_contain_text('23:47');expect(panel.locator('#schedule-editor')).to_be_hidden()
        edit=panel.locator('#btn-edit-schedule');edit.click()
        mode=panel.locator('#schedule-mode-tabs [data-mode=daily]');expect(mode).to_have_attribute('aria-selected','true');expect(panel.locator('#scheduled-power-time')).to_have_value('23:47')
        cta=panel.locator('#btn-schedule-action');discard=panel.locator('#btn-discard-schedule')
        snap(p,args,f'{lang}-{profile[0]}-edit-2347');replace=cta.inner_text();discard_name=discard.inner_text();assert re.search(verbs[0],replace,re.I) and re.search(verbs[1],discard_name,re.I),(lang,replace,discard_name)
        change(p,'#scheduled-power-time','21:12');expect(old).to_contain_text('23:47');discard.click();expect(old).to_contain_text('23:47')
        assert not calls(p,'schedulePowerAction') and not calls(p,'cancelScheduledPowerAction')
        edit.click();panel.locator('#schedule-mode-tabs [data-mode=relative]').click();panel.locator('[data-minutes="45"]').click()
        panel.locator('#scheduled-power-action').select_option('sleep');p.evaluate("qa.power.next('schedulePowerAction','hold')");cta.click();wait(p,"qa.power.pending('schedulePowerAction')")
        expect(old).to_contain_text('23:47');assert not calls(p,'cancelScheduledPowerAction')
        p.evaluate("qa.power.release('schedulePowerAction')");expect(panel.locator('#schedule-editor')).to_be_hidden()
        assert calls(p,'schedulePowerAction')==[{'mode':'relative','action':'sleep','delayMinutes':45}],calls(p,'schedulePowerAction')
        assert not calls(p,'cancelScheduledPowerAction');assert p.evaluate("qa.power.state('schedule').action")== 'sleep'
        # Keyboard default confirmation (never a real Windows action). Capture the native
        # dialog and the exact boundary writes separately. Reject both, then accept both.
        confirms=[]
        for accepted in (False,True):
            for action in ('shutdown','restart'):
                btn=disclosure(p,panel,'[data-power-action="'+action+'"]');before=len(calls(p,'executePowerAction'))
                def handle(dialog):
                    confirms.append(dialog.message);dialog.accept() if accepted else dialog.dismiss()
                p.once('dialog',handle);btn.focus();p.keyboard.press('Enter');assert len(confirms)>0
                assert len(calls(p,'executePowerAction'))==before+int(accepted),(action,accepted)
        assert len(confirms)==4 and all(s.strip() for s in confirms)
        assert calls(p,'executePowerAction')==[{'action':'shutdown'},{'action':'restart'}]
        panel.locator('#btn-cancel-schedule').click();expect(old).to_be_hidden();route(p,'overview');expect(dash).to_have_text(none,timeout=1400)
        assert calls(p,'cancelScheduledPowerAction')==[{}]
        # Enter the daily task too, using the translated production form rather than
        # a fixture push. Independently reopen it and inspect action + actual local time.
        panel=tab(p,'schedule');panel.locator('#schedule-mode-tabs [data-mode=daily]').click()
        panel.locator('#scheduled-power-action').select_option('restart');change(p,'#scheduled-power-time','23:47');cta.click()
        expect(old).to_contain_text('23:47');route(p,'overview');expect(dash).to_have_text(expected,timeout=1400)
        tab(p,'schedule');edit.click();expect(panel.locator('#scheduled-power-time')).to_have_value('23:47');expect(panel.locator('#scheduled-power-action')).to_have_value('restart')
        assert calls(p,'schedulePowerAction')[-1]=={'mode':'daily','action':'restart','time':'23:47'}
        assert len(calls(p,'schedulePowerAction'))==2 and len(calls(p,'cancelScheduledPowerAction'))==1
        return {'activeDashboardLabel':expected,'idleDashboardLabel':none,'replace':replace,'discard':discard_name,
                'confirmations':confirms,'commands':[c for c in p.evaluate('qa.calls') if c[0] in POWER_METHODS]}


def legacy_flow(browser,args):
    with app(browser,args) as p:
        tab(p,'awake');p.evaluate("qa.power.update('awake',{enabled:false,applied:true,automationRequested:true,message:'active'})")
        awake=p.locator('#keep-awake-status').inner_text();tab(p,'schedule');p.evaluate("qa.power.update('schedule',{enabled:true,mode:'daily',action:'restart',dailyTime:'23:47'})")
        expect(p.locator('#schedule-active')).to_be_visible();expected_live=p.locator('#schedule-active').inner_text()
        route(p,'overview');tab(p,'schedule');p.locator('#schedule-mode-tabs [data-mode=daily]').click()
        return {'automationOnlyStatus':awake,'dailyActiveSummary':expected_live,'openedDraftTime':p.locator('#scheduled-power-time').input_value(),
                'oldAndEditorSimultaneouslyVisible':p.locator('#schedule-active').is_visible() and p.locator('#schedule-daily-content').is_visible()}


def main():
    ap=argparse.ArgumentParser(description=__doc__);ap.add_argument('--root',type=Path,default=HERE.parents[1]/'src/VoltManager/wwwroot');ap.add_argument('--chromium')
    ap.add_argument('--output',type=Path,required=True);ap.add_argument('--shots',type=Path);ap.add_argument('--reference',type=Path)
    ap.add_argument('--observe',action='store_true',help='Measure the exact 517 for the A/B comparison (includes obsolete workflows).')
    ap.add_argument('--only',choices=('layout','motion','flows','widgets','all'),default='all');args=ap.parse_args()
    result={'scope':'Shipped web UI in Chromium with a simulated WebView2 JSON-RPC endpoint. No native OS calls, Windows resource measurements or real user files.'}
    ref=json.loads(args.reference.read_text()) if args.reference else None
    try:
        with sync_playwright() as pw:
            with pw.chromium.launch(executable_path=args.chromium) as browser:
                print('Chromium',browser.version,flush=True);result['browser']=browser.version
                if ref: assert ref['browser']==browser.version
                if args.only in ('layout','all'):
                    result['layout']=layout(browser,args)
                    if ref:
                        for k,case in result['layout'].items():
                            assert case['awake']['defaultCharacters']<ref['layout'][k]['awake']['defaultCharacters'],(k,'density not reduced',case,ref['layout'][k])
                            assert not ref['layout'][k]['gaming']['manualNodePreserved'] and not ref['layout'][k]['schedule']['initial30Selected'], (k,'invalid 517 baseline')
                if args.only in ('motion','all'):
                    result['motion']=motion(browser,args)
                    if ref:
                        old,new=ref['motion'],result['motion'];assert not old['normal']['headingIntermediate'] and not old['normal']['markerIntermediate'], '517 did not snap'
                        for key in ('continuousBefore','continuousAfter','intervals','scriptFrames','statusWatchdog'):
                            assert old['idle'][key]==new['idle'][key],(key,old['idle'],new['idle'])
                if args.only in ('flows','all'):
                    result['acceptedBeforeEcho']=settings_race(browser,args,'late-echo')
                    result['rollbackBeforeNextSave']=settings_race(browser,args,'deny',settle_first=True)
                    result['concurrentDenialDiagnostic']=settings_race(browser,args,'deny')
                    if args.observe: result['legacy']=legacy_flow(browser,args)
                    else:
                        result['awake']=awake_flow(browser,args); print('Awake',flush=True)
                        result['gaming']={};result['schedule']={}
                        for i,lang in enumerate(LANGS):
                            profile=PROFILES[i%2]
                            result['gaming'][lang]=gaming_flow(browser,args,lang,profile);print('Gaming',lang,flush=True)
                            result['schedule'][lang]=scheduled_flow(browser,args,lang,profile);print('Schedule',lang,flush=True)
            if args.only in ('widgets','all'):
                with pw.chromium.launch(executable_path=args.chromium,args=['--disable-partial-raster']) as browser:
                    result['widgets']=widget_matrix(browser,args.root.resolve())
                assert len(result['widgets'])==39
                if ref: assert result['widgets']==ref['widgets'], [k for k,v in result['widgets'].items() if v!=ref['widgets'].get(k)]
                print('39 widget configurations',flush=True)
        result['complete']=True
    finally: args.output.write_text(json.dumps(result,ensure_ascii=False,indent=2)+'\n')


if __name__=='__main__': main()

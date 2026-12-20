"""The actual web UI of VoltManager, exercised through the inert native bridge.

Record the exact Git archive with --observe; run without it to enforce product gates.
Pass --reference for exact, reviewed control-count deltas. JSON records measured
geometry, accessibility results, native-boundary calls and each failed check.
Use --dashboard-comparison with the separate dashboard.py baseline and candidate
JSONs to gate both rendered PNGs and computed geometry for all 39 desktop widgets.
"""
import argparse
import json
import re
from collections import Counter
from contextlib import contextmanager
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from dashboard import HERE, ROUTES, open_context, route, wait
from selected_rail import geometry
from detail_inventory import GROUPS as INDEX_GROUPS, inventory

# Given physical dimensions and scale, Chromium lays out this many device-independent
# CSS pixels. See matrix(): CDP sets both layout viewport and raster DPR. This checks
# WebView layout equivalence, not the zoom controls of Windows/WebView2 itself.
PROFILES = [(lang, w, h, laptop, 1) for lang in ('it','es') for w,h in ((1000,620),(1100,720)) for laptop in (True,False)] + [
    ('en',1440,860,False,1), ('zh',1440,860,True,1), ('it',1100,720,True,1.25), ('es',1100,720,False,1.5)]
MUTATION = re.compile('^(?:set|schedule|execute|cancel|pick|save|remove|add|export|openLog|clear|reset)')
SETTLE = '() => new Promise(ok => requestAnimationFrame(() => requestAnimationFrame(ok)))'
RECT = """el => {
  const r=el.getBoundingClientRect(), main=document.getElementById('main-content');
  let left=0,right=innerWidth,top=0,bottom=innerHeight;
  for(let n=el;n;n=n.parentElement){const s=getComputedStyle(n),b=n.getBoundingClientRect();
    const paint=/\\b(?:paint|strict|content)\\b/.test(s.contain);
    if(paint || /auto|scroll|hidden|clip/.test(s.overflowX)) {left=Math.max(left,b.left+n.clientLeft);right=Math.min(right,b.left+n.clientLeft+n.clientWidth)}
    if(paint || /auto|scroll|hidden|clip/.test(s.overflowY)) {top=Math.max(top,b.top+n.clientTop);bottom=Math.min(bottom,b.top+n.clientTop+n.clientHeight)}
  }
  const t=document.createRange();t.selectNodeContents(el);
  const lines=[...t.getClientRects()].filter(b=>b.width && b.height), zero=!lines.length;
  return {x:r.x,y:r.y,w:r.width,h:r.height,text:el.innerText,zero,
    clippedX:Math.max(0,...lines.map(b=>Math.max(left-b.left,b.right-right))),
    clippedY:Math.max(0,...lines.map(b=>Math.max(top-b.top,b.bottom-bottom))),mainScroll:main.scrollTop};
}"""

def check(results, name, actual, ok):
    results[name]={'ok':bool(ok),'measured':actual}

@contextmanager
def app(browser, root, profile, extra=''):
    lang,w,h,laptop,z=profile
    code=(HERE/'power-host.js').read_text()+'\n'+(HERE/'consistency-host.js').read_text()+'\n'+extra
    ctx,p,errors=open_context(browser,root,laptop,round(w/z),round(h/z),lang=lang,init=code)
    try:
        if z!=1:
            ctx.new_cdp_session(p).send('Emulation.setDeviceMetricsOverride', {'width':round(w/z),'height':round(h/z),'deviceScaleFactor':z,'mobile':False})
        p.goto('https://app.local/index.html');wait(p,'window.VoltUiReorg?.ready && !!window.__voltSettings')
        expect(p.locator('html')).to_have_attribute('lang',lang)
        expect(p.locator('html')).to_have_attribute('data-vm-has-battery',str(laptop).lower())
        p.evaluate('document.fonts.ready');p.mouse.move(1,1)
        yield p
        assert not p.evaluate('qa.csp'), p.evaluate('qa.csp')
        assert not [s for s in errors if 'QA_DENIED_' not in s], errors
        assert not p.evaluate("qa.calls.filter(c=>c[0]==='logError')"), 'unhandled page errors sent to the host'
    finally:ctx.close()

def top(p):
    p.locator('#main-content').evaluate('e=>e.scrollTop=0');p.mouse.move(1,1);p.evaluate(SETTLE)

def panel(p, group, tab):
    route(p,group);route(p,group,tab);return p.locator(f'#vm-panel-{group}-{tab}')

def calls(p,method): return p.evaluate('m=>qa.calls.filter(c=>c[0]===m).map(c=>c[1])',method)

def totals(p): return dict(sorted(Counter(n for n,v in p.evaluate('qa.calls')).items()))

def shot(p,out,key):
    if out:
        out.mkdir(exist_ok=True,parents=True);p.screenshot(path=out/(key+'.png'),animations='disabled',caret='hide')

def matrix(browser,args,result):
    for profile in PROFILES[:1] if args.smoke else [x for x in PROFILES if x[4]!=1] if args.zoom else PROFILES:
        lang,w,h,laptop,z=profile; key=f'{lang}-{w}x{h}-'+('laptop' if laptop else 'desktop')+f'-{z:g}'
        c=result[key]={'checks':{},'panels':{}};q=c['checks'];regular=z==1
        with app(browser,args.root,profile) as p:
            c['cssViewportAndDPR']=p.evaluate('[innerWidth,innerHeight,devicePixelRatio]')
            c['hadSettingsIndexes'] = p.locator('[data-vm-detail-list="maintenance"]').count() == 1
            c['views']=p.locator('#nav-list a[data-view]:visible').evaluate_all('(xs)=>xs.map(x=>x.dataset.view)');assert c['views']==list(ROUTES)
            p.evaluate('qa.metric(23)');expect(p.locator('#ov-metric-cpu')).to_have_text('23%')
            for group,tabs in ROUTES.items():
                route(p,group);active=[t for t in tabs if laptop or t!='battery']
                assert p.locator(f'[data-vm-subnav-group="{group}"]:visible').evaluate_all('(xs)=>xs.map(x=>x.dataset.vmSubnavTarget)')==active
                for sub in active or [None]:
                    if sub:route(p,group,sub)
                    scope=p.locator(f'#vm-panel-{group}-{sub}' if sub else '#view-overview');top(p)
                    key2=group+'/'+sub if sub else group
                    if sub=='processes':expect(scope.locator('.process-name').first).to_have_text('Compiler QA')
                    if sub=='advanced':expect(p.locator('#adv-processorMin-ac')).to_have_value('17')
                    if sub=='source':expect(p.locator('#power-timeout-display-ac')).to_have_value('300')
                    if sub=='startup':expect(p.locator('#startup-enabled-count')).to_have_text('1')
                    if sub=='profiles':expect(p.locator('.app-profile-plan')).to_have_count(2)
                    if sub=='widget':expect(p.locator('[data-widget-row]:visible').first).to_be_visible()
                    if sub=='memory':expect(p.locator('#ram-val-inuse')).to_have_text('12.0 GB',use_inner_text=True)
                    c['panels'][key2]=scope.evaluate('''root=>({controls: [...root.querySelectorAll('button,input,select,summary')].filter(e=>e.checkVisibility() && e.getClientRects().length).length, overflow:Math.max(document.documentElement.scrollWidth-innerWidth,document.getElementById('main-content').scrollWidth-document.getElementById('main-content').clientWidth)})''')
                    if sub in INDEX_GROUPS:
                        controls, legacy = inventory(scope, sub)
                        c['panels'][key2].update(controls=len(legacy), reachableControlKeys=controls)
                    if not regular:
                        clipped=scope.evaluate((HERE/'action-layout.js').read_text());c['panels'][key2]['actions']=clipped
                        check(q,'zoom-action-geometry:'+key2,clipped,not clipped['clipped'] and not clipped['overlaps'])
                    if not sub:
                        kpis=[p.locator('#ov-metric-'+s).evaluate(RECT) for s in ('cpu','gpu','ram','disk')]
                        assert [i['text'] for i in kpis]==['23%','25%','42%','8%']
                        tail=scope.evaluate('''e=>{const m=document.getElementById('main-content'),s=getComputedStyle(m),last=Math.max(...[...e.querySelectorAll('.vm-ui-panel')].filter(x=>x.checkVisibility() && x.getClientRects().length).map(x=>x.getBoundingClientRect().bottom));return {tail: m.scrollHeight-(last-m.getBoundingClientRect().top+m.scrollTop),padding:parseFloat(s.paddingBottom),scrollable:m.scrollHeight>m.clientHeight+1}}''')
                        height=p.locator('#ov-status-plan').evaluate('e=>e.closest("section").getBoundingClientRect().height');assert scope.locator('.vm-overview-grid').count()==1
                        if regular:check(q,'overview-four-kpis-in-initial-viewport',kpis,all(not k['zero'] and max(k['clippedX'],k['clippedY'])<=1 for k in kpis))
                        if w==1100 and regular:check(q,'overview-status-height',height,height<=320)
                        check(q,'overview-vacant-tail',tail,not tail['scrollable'] or tail['tail']<=tail['padding']+2)
                        quick=scope.locator('[data-vm-action]').evaluate_all('(xs)=>xs.map(x=>x.dataset.vmAction)')
                        assert quick==['saver','balanced','performance','automatic','gaming','keep-awake']
                        order=scope.evaluate('''r=>{const m=[...r.querySelectorAll('.vm-overview-grid .vm-compact-metric')],s=[r.querySelector('#vm-brightness-card'),r.querySelector('#vm-energy-suggestions')];return {count:m.length,later:s.map(x=>!!x && m.every(v=>!!(v.compareDocumentPosition(x) & Node.DOCUMENT_POSITION_FOLLOWING)))}}''')
                        check(q,'overview-four-kpis-before-secondary-sections',order,order['count']==4 and all(order['later']))
                    elif sub=='processes':
                        rows=scope.locator('.process-row');real=rows.locator('.process-ram .process-value').first
                        vals=[item.evaluate(RECT) for item in rows.locator('.process-ram .process-value').all()[:6]]
                        assert real.inner_text()=='2.3 GB'
                        spare=rows.evaluate_all('(xs)=>xs.map(e=>e.getBoundingClientRect().height)');check(q,'six-processes-no-blank-rows',spare,len([v for v in spare if v>0])==6)
                        check(q,'process-ram-text-not-clipped',vals,all(not x['zero'] and x['clippedX']<=1 for x in vals))
                    elif sub=='profiles' and lang=='it' and regular:
                        add=scope.locator('#btn-app-profile-add');r=add.evaluate(RECT);check(q,'profiles-primary-action-height',r,36<=r['h']<=44)
                    elif sub=='startup':
                        counts=[p.locator(s).evaluate('e=>e.closest(".startup-summary-card").getBoundingClientRect().height') for s in ('#startup-enabled-count','#startup-disabled-count')];
                        if regular:check(q,'startup-summary-height',counts,max(counts)<=64)
                    elif sub=='widget' and w==1000 and regular:
                        first=scope.locator('[data-widget-row]:visible').first.bounding_box();check(q,'catalog-first-real-row',first,first['y']<=540)
                    if (args.smoke or lang=='it' and w==1000 or z!=1) and sub in (None,'profiles','processes','advanced','startup','widget','updates'):
                        shot(p,args.shots,key+'-'+(sub or 'overview'))
            check(q,'main-and-document-no-horizontal-overflow',{k:v['overflow'] for k,v in c['panels'].items() if v['overflow']>1},all(v['overflow']<=1 for v in c['panels'].values()))
            c['rpcTotals']=totals(p);written={m:n for m,n in c['rpcTotals'].items() if MUTATION.match(m)};check(q,'read-only-route-sweep',written,not written)
            assert len(c['panels'])==(22 if laptop else 21)
        print(key,'failed gates:',[name for name,test in q.items() if not test['ok']],flush=True)

def accessibility(p, selector):
    """Use Chromium's computed, localized accessible name, not aria-label text in isolation."""
    session=p.context.new_cdp_session(p)
    try:
        doc=session.send('DOM.getDocument')['root']['nodeId']
        node=session.send('DOM.querySelector',{'nodeId':doc,'selector':selector})['nodeId']
        if not node:return {}
        ax=session.send('Accessibility.getPartialAXTree',{'nodeId':node,'fetchRelatives':False})['nodes'][0]
        return {'role':ax.get('role',{}).get('value'),'name':ax.get('name',{}).get('value',''),
                'ignored':ax['ignored'],'states':{x['name']:x['value'].get('value') for x in ax.get('properties',[]) if x['name'] in ('checked','disabled','focusable','pressed')}}
    finally:session.detach()

def flow(browser,args,q,lang,laptop):
    with app(browser,args.root,(lang,1000,620,laptop,1)) as p:
        # The complete suggestions remain available after compacting the overview.
        overview=p.locator('#view-overview');open_all=overview.locator('#vm-suggestions-open');open_all.click()
        modal=p.get_by_role('dialog');expect(modal).to_be_visible();tip=modal.locator('#energy-tip-body');expect(tip).not_to_have_text(re.compile(r'^\s*$'))
        previous=tip.inner_text();modal.locator('#energy-tip-next').click();expect(tip).not_to_have_text(previous);modal.locator('#energy-tips-close').click();expect(modal).to_be_hidden()
        # Enter a daily draft, navigate all the way through utilities, then return.
        schedule=panel(p,'automations','scheduled');schedule.locator('[data-mode="daily"]').click()
        schedule.locator('#scheduled-power-time').fill('22:37');schedule.locator('#scheduled-power-action').select_option('restart')
        startup=panel(p,'system-tools','startup');qbox=startup.locator('#startup-search');expect(startup.locator('.startup-card:visible')).to_have_count(2)
        qbox.fill('nothing-matches-QA');ax=startup.aria_snapshot()
        count=startup.locator('.startup-card:visible').count();msg=startup.locator('#startup-filter-empty:visible')
        check(q,'startup-zero-match-render-and-AX',{'visible':count,'hasStatus':msg.count(),'snapshot':ax},not count and msg.count()==1 and 'Example Alpha' not in ax and 'Sample Beta' not in ax)
        qbox.fill('Example');candidate=startup.locator('[data-toggle-startup-id="one"]');p.evaluate('consistencyHost.next("setStartupAppEnabled","deny")');candidate.click();p.evaluate(SETTLE)
        start_text=startup.inner_text();other=p.locator('#vm-panel-automations-scheduled').text_content()
        check(q,'startup-denial-local',{'local': 'QA_DENIED_setStartupAppEnabled' in start_text,'inSchedule':'QA_DENIED_setStartupAppEnabled' in other},'QA_DENIED_setStartupAppEnabled' in start_text and 'QA_DENIED_setStartupAppEnabled' not in other)
        assert calls(p,'setStartupAppEnabled')==[{'id':'one','enabled':False}]
        # Existing memory fixture and all four IDs/units are also used by native harness checks.
        memory=panel(p,'system-tools','memory');initial={s:memory.locator('#'+s).inner_text() for s in ('ram-val-inuse','ram-val-standby','ram-val-free','ram-total-val')}
        p.evaluate('qa.profile(false);qa.setUsed(17);qa.visibility(true)');before=totals(p);p.wait_for_timeout(5150)
        hidden=memory.locator('#ram-val-inuse').inner_text();after=totals(p);p.evaluate('qa.setUsed(19);qa.profile(true);qa.visibility(false)')
        expect(memory.locator('#ram-val-inuse')).to_have_text('19.0 GB',use_inner_text=True,timeout=1800)
        restored={s:memory.locator('#'+s).inner_text() for s in initial};nr=after.get('getMemoryStatus',0)-before.get('getMemoryStatus',0)
        check(q,'memory-real-ids-and-resume',{'initial':initial,'hidden':hidden,'hiddenReads':nr,'restored':restored},list(initial.values())==['12.0 GB','4.0 GB','16.0 GB','32.0 GB'] and hidden=='12.0 GB' and nr==0 and list(restored.values())==['19.0 GB','4.0 GB','9.0 GB','32.0 GB'])
        # Synthetic tray hide/resume: in contrast to reading a utility endpoint, these are
        # the same action, visibility signals and last sample that redraw the real hardware UI.
        hardware=panel(p,'monitoring','hardware');p.evaluate('qa.metric(23)')
        expect(hardware.locator('#cpu-pct')).to_have_text('23%');expect(hardware.locator('#gpu-pct')).to_have_text('25%')
        p.locator('#btn-minimize-tray').click();p.evaluate('qa.profile(false);qa.visibility(true);qa.metric(61)')
        p.evaluate('qa.profile(true);qa.visibility(false)');expect(hardware.locator('#cpu-pct')).to_have_text('61%');expect(hardware.locator('#gpu-pct')).to_have_text('63%')
        tray_calls=calls(p,'minimizeToTray');check(q,'tray-routes-to-latest-hardware-readout',{'rpc':tray_calls,'cpu':hardware.locator('#cpu-pct').inner_text(),'gpu':hardware.locator('#gpu-pct').inner_text()},tray_calls==[{}])
        # Preserve the last confirmed sample until a new host enumeration actually returns.
        section=panel(p,'monitoring','processes');expect(section.locator('.process-name').first).to_have_text('Compiler QA')
        def receive_processes(n):
            # After a native resume our real Host deliberately caches process results for a
            # polling interval. Wait for a *new boundary read*, never treat a replay as [].
            seen=len(calls(p,'getTopProcesses'));p.evaluate('n=>consistencyHost.processCount(n)',n)
            route(p,'monitoring','hardware');route(p,'monitoring','processes')
            wait(p,'n=>qa.calls.filter(c=>c[0]==="getTopProcesses").length>n',arg=seen,timeout=14000)
            p.evaluate(SETTLE)
        receive_processes(0)
        empty=section.inner_text();left=section.locator('.process-row:visible').count();check(q,'confirmed-empty-does-not-present-old-pids',{'rows':left,'text':empty},not left and 'PID 2200' not in empty and section.locator('[role=status]:visible').count()==1)
        receive_processes(2)
        check(q,'processes-return-after-empty',section.locator('.process-row:visible').count(),section.locator('.process-row:visible').count()==2)
        if laptop:
            batt=panel(p,'monitoring','battery');wait(p,'qa.calls.some(c=>c[0]==="getBatteryHistory")');p.evaluate(SETTLE)
            no_data=batt.locator('#vm-monitoring-battery').inner_text();check(q,'laptop-no-data-is-not-a-blank-panel',no_data,bool(no_data.strip()) and batt.locator('#power-flow-percent').is_hidden())
            p.evaluate('consistencyHost.battery(true)');route(p,'monitoring','hardware');route(p,'monitoring','battery')
            expect(batt.locator('#power-flow-percent')).to_have_text('67%');expect(batt.locator('#battery-history-current')).to_have_text('71%');expect(batt.locator('#battery-history-current')).to_be_visible()
        source=panel(p,'power-plans','source');expect(source.locator('#power-timeout-display-ac')).to_have_value('300')
        ax_field=[accessibility(p,'#power-timeout-'+kind+'-ac') for kind in ('display','sleep')]
        check(q,'property-and-source-are-named-separately',ax_field,all(x.get('name') for x in ax_field) and len({x['name'] for x in ax_field})==2)
        if not laptop:
            ghosts=source.locator('[data-vm-i18n="power_source_behavior_title"]:visible,#power-timeout-display-dc:visible,#power-brightness-ac:visible,#power-brightness-dc:visible').count()
            check(q,'desktop-screen-no-laptop-ghosts',ghosts,not ghosts)
        advanced=panel(p,'power-plans','advanced');selector=advanced.locator('#adv-plan-select');slider=advanced.locator('#adv-processorMin-ac');expect(slider).to_have_value('17');expect(selector).to_have_value('plan-a')
        ax_fields=[]
        for detail, kinds in [('cpu',('processorMin','processorMax','processorEpp','boostMode','coreParkingMin')),
                              ('devices',('pcieLinkState','diskIdle','wakeTimers'))]:
            tab = advanced.locator('#vm-detail-tab-advanced-'+detail)
            if tab.count(): tab.click()  # The archived baseline predates the detail index.
            ax_fields.extend(accessibility(p,'#adv-'+kind+'-ac') for kind in kinds)
        cpu = advanced.locator('#vm-detail-tab-advanced-cpu')
        if cpu.count(): cpu.click()
        check(q,'eight-real-advanced-names',ax_fields,all(x.get('name') and not x['ignored'] for x in ax_fields) and len({x['name'] for x in ax_fields})==8)
        slider.focus();slider.press('ArrowRight');expect(slider).to_have_value('18');selector.select_option('plan-b');expect(slider).to_have_value('31');p.wait_for_timeout(750)
        timed=calls(p,'setPlanParameter');check(q,'no-cross-plan-debounced-write',timed,all(c.get('planGuid')=='plan-a' and c.get('acValue')==18 for c in timed))
        # Now B's own input really must be transmitted once, with B's value and DC baseline.
        n=len(timed);slider.press('ArrowRight');wait(p,'n=>qa.calls.filter(c=>c[0]==="setPlanParameter").length>n',arg=n,timeout=2000)
        writes=calls(p,'setPlanParameter')[n:];check(q,'confirmed-plan-write-once',writes,writes==[{'planGuid':'plan-b','settingKey':'processorMin','acValue':32,'dcValue':24}])
        profiles=panel(p,'automations','profiles');row_select='.app-profile-plan[data-rule-id="p1"]';expect(profiles.locator(row_select)).to_have_value('balanced')
        for selector_name in ('.app-profile-plan','.app-profile-toggle-rule','.app-profile-keep-awake','.app-profile-remove-rule'):
            a=accessibility(p,selector_name+'[data-rule-id="p1"]');b=accessibility(p,selector_name+'[data-rule-id="p2"]');check(q,'profiles-specific-'+selector_name,[a,b],'Editing Studio' in a.get('name','') and 'Render Studio' in b.get('name',''))
        label=profiles.locator('.app-profile-toggle-rule[data-rule-id="p1"]');label.press('Space');wait(p,'qa.calls.some(c=>c[0]==="saveSettings")');p.wait_for_timeout(100)
        focus=p.evaluate('document.activeElement?.className');saves=calls(p,'saveSettings');check(q,'profiles-keypress-saves-once-and-retains-focus',{'focus':focus,'saves':len(saves),'rules':saves[-1]['appPowerProfiles']['rules']},len(saves)==1 and saves[-1]['appPowerProfiles']['rules'][0]['enabled'] is False and label.evaluate('e=>e===document.activeElement'))
        general=panel(p,'settings','general')
        for sel,method in [('#toggle-autostart','setStartWithWindows'),('#toggle-start-maximized','setStartMaximized'),('#toggle-tray','setCloseToTray')]:
            el=general.locator(sel);ax=accessibility(p,sel);el.focus();focused=el.evaluate('e=>e===document.activeElement');el.press('Space');p.evaluate(SETTLE);writes=calls(p,method)
            check(q,'general-'+method,{'ax':ax,'focused':focused,'writes':writes},ax.get('role')=='switch' and bool(ax.get('name')) and focused and writes==[{'enabled':True}])
        catalog=panel(p,'widgets','widget');sel='#toggle-widgets-master';el=catalog.locator(sel);ax=accessibility(p,sel);el.press('Space');p.evaluate(SETTLE);writes=calls(p,'setWidgetsMaster')
        check(q,'widget-master-real-keyboard-action',{'ax':ax,'writes':writes},ax.get('role')=='switch' and bool(ax.get('name')) and writes==[{'enabled':False}] and el.evaluate('e=>e===document.activeElement'))
        # Empty-filter message already existed before this pass: don't credit it as a new feature.
        filters=catalog.locator('.vm-widget-filters');button=filters.locator('[data-widget-filter="disabled"]');button.click();expect(catalog.locator('#widgets-disabled-list [data-i18n=widget_empty_disabled]')).to_be_visible()
        check(q,'widget-visible-filter-selection',button.aria_snapshot(),button.get_attribute('aria-pressed')=='true')
        schedule=panel(p,'automations','scheduled');draft=schedule.locator('#scheduled-power-time').input_value();action=schedule.locator('#scheduled-power-action').input_value()
        for key in ('shutdown','restart'):
            btn=schedule.locator(f'[data-power-action="{key}"]');parents=btn.locator('xpath=ancestor::details').all()
            for d in parents:
                if not d.evaluate('e=>e.open'): d.locator(':scope > summary').click()
            p.once('dialog',lambda dialog:dialog.dismiss());btn.click()
        powers={m:calls(p,m) for m in ('executePowerAction','schedulePowerAction','cancelScheduledPowerAction')}
        check(q,'daily-draft-survives-and-decline-is-inert',{'time':draft,'action':action,'powerCalls':powers},draft=='22:37' and action=='restart' and not any(powers.values()))

def rail(browser,args,q,lang,laptop):
    with app(browser,args.root,(lang,1000,620,laptop,1)) as p:
        route(p,'settings');first=p.locator('#vm-tab-settings-general');last=p.locator('#vm-tab-settings-updates')
        top(p);first.focus();last.evaluate('e=>e.parentElement.scrollLeft=0');before=geometry(last)
        clicked = before['edgeX']>before['startX']
        if clicked:p.mouse.click(before['edgeX'],before['y']) # Playwright .click would autoscroll, hiding the real bug.
        else:first.press('End')
        expect(last).to_have_attribute('aria-selected','true');expect(last).to_be_focused();selected=geometry(last)
        last.press('Home');expect(first).to_be_focused();first.press('End');expect(last).to_be_focused();end=geometry(last)
        last.evaluate('e=>e.parentElement.scrollLeft=0');route(p,'overview');route(p,'settings');reentry=geometry(last)
        p.set_viewport_size({'width':1440,'height':860});p.evaluate(SETTLE)
        field=p.locator('#update-channel-select');field.focus();p.locator('#main-content').evaluate('e=>e.scrollTop=Math.min(24,e.scrollHeight-e.clientHeight)');wide=geometry(last)
        p.set_viewport_size({'width':1000,'height':620});p.evaluate(SETTLE);narrow=geometry(last);expect(field).to_be_focused()
        toggle=p.locator('#btn-sidebar-toggle');toggle.click();p.evaluate(SETTLE);closed=geometry(last);toggle.click();p.evaluate(SETTLE);opened=geometry(last);expect(toggle).to_be_focused()
        ss=[selected,end,reentry,narrow,closed,opened];chk={label:{k:dict_[k] for k in ('clip','main','pageX','mainX','pageY','scroll')} for label,dict_ in zip(('before','selected','end','reentry','wide','narrow','closed','opened'),[before,selected,end,reentry,wide,narrow,closed,opened])}
        check(q,'settings-rail-click-end-reenter-resize-sidebar',{'actualEdgeClick':clicked,**chk},max(s['clip'] for s in ss)<=1 and all(s[k]==before[k] for s in [selected,end,reentry] for k in ('pageX','pageY','mainX','main')) and all(s[k]==wide[k] for s in [narrow,closed,opened] for k in ('pageX','pageY','mainX','main')))

def compare_matrix(new,old):
    # Native buttons now replace inert divs: +1 per affected switch, +3 in General.
    # The rich fixture has a committed plan and supported parameters, so no editor
    # is allowed to disappear. A whitelist of panel names would miss a lost control.
    for key,c in new.items():
        prev=old[key];assert c['views']==prev['views'] and c['panels'].keys()==prev['panels'].keys(), key
        diffs={k:[prev['panels'][k]['controls'],v['controls']] for k,v in c['panels'].items() if v['controls']!=prev['panels'][k]['controls']}
        want={'automations/profiles':1,'widgets/widget':1,'settings/general':3}
        if 'monitoring/battery' in c['panels']:want.update({'power-plans/source':1,'power-plans/advanced':1})
        if prev.get('hadSettingsIndexes'):
            # A Settings-index baseline (such as 1.0.526) already has every native
            # control named above. This release adds navigation, not functional controls.
            want = {}
            changed = {k:{'before':prev['panels'][k]['reachableControlKeys'],
                          'after':panel['reachableControlKeys']}
                       for k,panel in c['panels'].items() if 'reachableControlKeys' in panel and
                       prev['panels'][k]['reachableControlKeys'] != panel['reachableControlKeys']}
            check(c['checks'],'exact-reachable-control-identities',changed,not changed)
        check(c['checks'],'exact-reviewed-control-changes',diffs,{k:n-o for k,(o,n) in diffs.items()}==want)
        c['rpcCountChanges']={m:[prev['rpcTotals'].get(m,0),c['rpcTotals'].get(m,0)] for m in set(prev['rpcTotals'])|set(c['rpcTotals']) if prev['rpcTotals'].get(m,0)!=c['rpcTotals'].get(m,0)}


def compare_dashboard(baseline, candidate):
    """Strict parity of the separate legacy dashboard/widget replay, with its empty-plan fixture."""
    old,new=[json.loads(path.read_text()) for path in (baseline,candidate)]
    assert old['browser']==new['browser'] and old['widgetChromiumArgs']==new['widgetChromiumArgs']==['--disable-partial-raster']
    assert len(new['widgets'])==39 and old['widgets']==new['widgets'], [k for k,v in new['widgets'].items() if old['widgets'].get(k)!=v]
    result={'widgetPaintAndTreeMatches':len(new['widgets']),'profiles':{}}
    for profile,laptop in [('laptop',True),('desktop',False)]:
        a,b=old['dashboard'][profile],new['dashboard'][profile]
        for k in ('views','panels','previewStyles'):assert a[k]==b[k],(profile,k)
        counts={k:[a['controls'][k],b['controls'][k]] for k in a['controls'] if a['controls'][k]!=b['controls'][k]}
        # Unlike consistency-host.js this long-standing fixture lists no plans. Editors
        # without an acknowledged snapshot no longer expose invented writable defaults.
        expected={'power-plans/source':[6,4] if laptop else [3,2], 'power-plans/advanced':[10,4] if laptop else [10,3],
                  'automations/profiles':[1,2], 'widgets/widget':[47,48], 'settings/general':[8,11]}
        assert counts==expected,(profile,'unreviewed dashboard control counts',counts,expected)
        assert a['independentStatusWatchdog']==b['independentStatusWatchdog'] and b['independentStatusWatchdog']['statusTimerTicks']==1
        for k in ('frames','statusScans','statusTimerTicks'):
            assert a['identicalMetricEvents'][k]==b['identicalMetricEvents'][k]==0,(profile,k)
        assert a['identicalMetricEvents']['scans']==b['identicalMetricEvents']['scans']==(10 if laptop else 0)
        assert b['hostHidden5s']['readings']==0 and (b['initialText'],b['hiddenText'],b['restoredText'])==('12.0 GB','12.0 GB','19.0 GB')
        result['profiles'][profile]={'panels':len(b['panels']),'countChanges':counts,'identicalMetricEvents':b['identicalMetricEvents'],'independentWatchdog':b['independentStatusWatchdog']}
    return result

def main():
    ap=argparse.ArgumentParser(description=__doc__);ap.add_argument('--root',type=Path,default=HERE.parents[1]/'src/VoltManager/wwwroot');ap.add_argument('--chromium')
    ap.add_argument('--dashboard-comparison',type=Path,nargs=2,metavar=('BASE_JSON','CANDIDATE_JSON'),help='Only compare separate dashboard.py captures, including 39 rendered widgets');ap.add_argument('--output',type=Path,required=True);ap.add_argument('--shots',type=Path);ap.add_argument('--reference',type=Path);ap.add_argument('--observe',action='store_true');ap.add_argument('--smoke',action='store_true');ap.add_argument('--zoom',action='store_true',help='Only the two scaled layout profiles');ap.add_argument('--only',choices=('all','matrix','flows'),default='all')
    args=ap.parse_args();args.root=args.root.resolve();result={'scope':'Shipped app in Chromium with in-memory WebView2 bridge. No native OS, WebView2, CPU/GPU/RAM performance or power actions. Zoom uses equivalent CSS viewport and raster DPR.','matrix':{},'flows':{}}
    if args.dashboard_comparison:
        report=compare_dashboard(*args.dashboard_comparison);args.output.write_text(json.dumps(report,indent=2)+'\n')
        print('39/39 widget images and computed signatures, reviewed dashboard counts and runtime samples match.');return
    try:
        with sync_playwright() as pw,pw.chromium.launch(executable_path=args.chromium) as browser:
            result['browser']=browser.version;print(browser.version,flush=True)
            if args.only in ('all','matrix'):matrix(browser,args,result['matrix'])
            if args.only in ('all','flows'):
                for lang,laptop in ([('it',True)] if args.smoke else [('it',True),('es',False)]):
                    q=result['flows'][lang]={};flow(browser,args,q,lang,laptop);rail(browser,args,q,lang,laptop)
                    print(lang,'failed flow gates:',[name for name,test in q.items() if not test['ok']],flush=True)
        if args.reference:
            ref=json.loads(args.reference.read_text());assert ref.get('complete') and ref['browser']==result['browser']
            compare_matrix(result['matrix'],ref['matrix'])
        failures={group:[name for name,test in tests.items() if not test['ok']] for group,tests in [(k,c['checks']) for k,c in result['matrix'].items()]+list(result['flows'].items())}
        result['failures']={k:f for k,f in failures.items() if f};result['complete']=True
    finally:args.output.write_text(json.dumps(result,indent=2,ensure_ascii=False)+'\n')
    if not args.observe and result['failures']:raise SystemExit('Product gates failed: '+str(result['failures']))

if __name__=='__main__':main()

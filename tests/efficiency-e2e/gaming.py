"""Chromium replay of Gaming and idle protection, through the real UI/Host bridge, with a simulated native endpoint."""
import argparse
import json
import re
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from dashboard import open_context, route, wait

HERE = Path(__file__).resolve().parent
STEAM = r'C:\Program Files (x86)\Steam\steamapps\common\Age of Empires IV Anniversary Edition\RelicCardinal\Binaries\Win64\RelicCardinal-Win64-Shipping.exe'
MAIN = ('#toggle-gaming-mode-home', '#toggle-heavy-main', '#toggle-idle-main')


def boot(browser, root, lang='it', width=1000, height=620, battery=True):
    ctx, p, errors = open_context(browser, root, battery, width, height, lang=lang, init=(HERE/'power-host.js').read_text())
    p.goto('https://app.local/index.html'); wait(p,'window.VoltUiReorg?.ready && !!window.__voltSettings'); p.evaluate('document.fonts.ready')
    p.evaluate('window.manualAtBoot=document.getElementById("pref-gaming-mode-home")'); return ctx,p,errors


def visit(p):
    route(p,'automations'); route(p,'automations','gaming')
    assert p.evaluate('manualAtBoot?.isConnected && document.querySelectorAll("#pref-gaming-mode-home").length===1 && manualAtBoot===document.getElementById("pref-gaming-mode-home")'), 'First Gaming visit detached/replaced the relocated manual control'


def calls(p, method):
    return p.evaluate('m=>qa.calls.filter(c=>c[0]===m).map(c=>c[1])',method)


def native(p, key):
    return p.evaluate('k=>qa.power.state("settings")[k]',key)


def delay(p, method, step):
    p.evaluate('([m,s])=>qa.power.next(m,s)',[method,step])


def release(p, method):
    wait(p,'m=>qa.power.pending(m)',method); p.evaluate('m=>qa.power.release(m)',method)


def bounds(p, css):
    return p.locator(css).evaluate('''e=>{ const r=e.getBoundingClientRect();return [r.left,r.top,r.right,r.bottom] }''')


def settings_detail(p, key, control):
    tab=p.locator('#vm-detail-tab-gaming-'+key)
    tab.press('Enter')
    expect(tab).to_be_focused()
    expect(p.locator('#vm-detail-panel-gaming-'+key).locator(control)).to_be_visible()


def check_default(p,width,height):
    pos=[bounds(p,s) for s in MAIN]
    assert all(0<=l<r<=width and 0<=t<b<=height for l,t,r,b in pos),(width,height,'switch outside initial viewport',pos)
    assert pos[0][3]<pos[1][1]<pos[1][3]<pos[2][1],pos
    for s in MAIN:
        sw=p.locator(s);expect(sw).to_have_role('switch');assert sw.get_attribute('type')=='button'
        assert sw.evaluate("e=>!!document.getElementById(e.getAttribute('aria-labelledby'))?.textContent.trim()")
        assert sw.evaluate('''e=>{ const r=e.getBoundingClientRect(); return e.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2)); }''')
    index=p.locator('[data-vm-detail-list="gaming"]')
    expect(index.get_by_role('tab')).to_have_count(3)
    expect(index.get_by_role('tab',selected=True)).to_have_count(1)
    expect(p.locator('#vm-detail-panel-gaming-detection')).to_be_visible()
    assert p.locator(MAIN[-1]).evaluate('(e,list)=>!!(e.compareDocumentPosition(list) & Node.DOCUMENT_POSITION_FOLLOWING)',index.element_handle())
    return pos


def keyboard_and_quick_action(p):
    p.keyboard.press('Control+k');p.locator('#vm-global-search-input').fill('Gaming');p.locator('#vm-search-option-automation-gaming-mode').click()
    expect(p.locator(MAIN[0])).to_be_focused();assert p.evaluate('manualAtBoot===document.querySelector(".vm-search-target-highlight")')
    for key,active in [('Space','true'),('Enter','false')]:
        n=len(calls(p,'setGamingMode'));p.keyboard.press(key);expect(p.locator(MAIN[0])).to_have_attribute('aria-checked',active)
        assert len(calls(p,'setGamingMode'))==n+1
    p.keyboard.press('Tab');expect(p.locator(MAIN[1])).to_be_focused()
    for key,active in [('Space','false'),('Enter','true')]:
        n=len(calls(p,'saveSettings'));p.keyboard.press(key);expect(p.locator(MAIN[1])).to_have_attribute('aria-checked',active)
        wait(p,'n=>qa.calls.filter(c=>c[0]==="saveSettings").length>n',n);assert len(calls(p,'saveSettings'))==n+1
        if active=='false':
            n=len(calls(p,'refreshHeavyAppDetection'));p.locator('#btn-heavy-app-refresh').click();assert len(calls(p,'refreshHeavyAppDetection'))==n+1;p.locator(MAIN[1]).focus()
    p.locator(MAIN[2]).focus()
    for key,active in [('Space','true'),('Enter','false')]:
        n=len(calls(p,'setIdlePowerGuardEnabled'));p.keyboard.press(key);expect(p.locator(MAIN[2])).to_have_attribute('aria-checked',active)
        assert len(calls(p,'setIdlePowerGuardEnabled'))==n+1
    route(p,'overview');p.locator('[data-vm-action="gaming"]').click();assert calls(p,'setGamingMode')[-1]=={'enabled':True}
    visit(p);expect(p.locator(MAIN[0])).to_have_attribute('aria-checked','true')


def settings_flow(p,battery):
    settings_detail(p,'detection','#heavy-app-target-plan');p.locator('#heavy-app-target-plan').select_option('balanced')
    for id in ('heavy-gamepaths','heavy-resources','heavy-windows'):
        switch=p.locator('#toggle-'+id); switch.focus(); n=len(calls(p,'saveSettings'));p.keyboard.press('Space');wait(p,'n=>qa.calls.filter(c=>c[0]==="saveSettings").length>n',n);assert len(calls(p,'saveSettings'))==n+1
    cfg=native(p,'heavyAppDetection');assert cfg['targetPlan']=='balanced' and cfg['useWindowsGpuPreferences'] and not cfg['useGameInstallHeuristics'] and not cfg['useResourceHeuristics'],cfg
    settings_detail(p,'idle','#idle-minutes-input');expect(p.locator('#toggle-idle-battery')).to_be_visible(visible=battery)
    if battery:
        # Measure the rendered text, not the fixed-width icon badge: a name
        # absent from the bundled font spills many ems outside its container.
        icon=p.locator('#pref-idle-battery .material-symbols-outlined')
        expect(icon).to_be_visible()
        width,em,loaded=icon.evaluate("""async e=>{
            await document.fonts.ready;
            const range=document.createRange(), style=getComputedStyle(e);
            range.selectNodeContents(e);
            const loaded=[...document.fonts].some(f=>f.status==='loaded' && style.fontFamily.includes(f.family));
            return [range.getBoundingClientRect().width, parseFloat(style.fontSize), loaded];
        }""")
        assert loaded and 0 < width <= 1.25*em, ('battery icon is not a single loaded glyph',width,em,loaded)
    n=len(calls(p,'saveSettings'));p.locator('#idle-minutes-input').fill('16');p.locator('#idle-minutes-input').press('Tab');p.locator('#idle-target-plan').select_option('performance')
    if battery:p.locator('#toggle-idle-battery').press('Enter')
    idle=native(p,'idlePowerGuard');assert idle['idleMinutes']==16 and idle['targetPlan']=='performance' and idle['onlyOnBattery']==(not battery),idle
    assert len(calls(p,'saveSettings'))==n,'Dedicated idle setter must not duplicate persistence with a full settings snapshot'


def rules(p,width,screenshot=None):
    settings_detail(p,'rules','.heavy-rules-add[data-list=always]'); count=len(calls(p,'saveSettings')); p.evaluate('qa.power.pick(null)');p.locator('.heavy-rules-add[data-list=always]').click();expect(p.locator('.heavy-rules-add[data-list=always]')).to_be_enabled();assert len(calls(p,'saveSettings'))==count
    for name in ('always','priority','never'):
        p.evaluate('s=>qa.power.pick(s)',STEAM);p.locator(f'.heavy-rules-add[data-list={name}]').click();row='#heavy-rules-'+name+'-list .heavy-rule-row'; text=p.locator(row+' .heavy-app-path');expect(text).to_have_text(STEAM)
        assert p.locator('#heavy-rules .heavy-rule-row').count()==1
        remove=p.locator(row+' button');expect(remove).to_have_accessible_name(re.compile(re.escape(STEAM)))
        remove.scroll_into_view_if_needed();rect=bounds(p,row+' button'); line=text.evaluate('''e=>({w:e.clientWidth,sw:e.scrollWidth,h:e.clientHeight,lh:parseFloat(getComputedStyle(e).lineHeight),white:getComputedStyle(e).whiteSpace})''');assert line['w']==line['sw'] and line['white']!='nowrap' and rect[2]<=width,(name,line,rect)
        if width==1000:assert line['h']>=1.8*line['lh'],(line,'ordinary Steam path should wrap')
        assert remove.evaluate('''e=>{const r=e.getBoundingClientRect();return e.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2))}''')
        if name=='always' and screenshot:p.screenshot(path=screenshot)
    cfg=native(p,'heavyAppDetection');assert [cfg[k] for k in ('alwaysGamePaths','priorityApplicationPaths','neverGamePaths')]==[[],[],[STEAM]]
    delay(p,'saveSettings','deny');p.locator('#heavy-rules-never-list .heavy-rules-remove').press('Enter');release(p,'saveSettings');expect(p.locator('#heavy-rules-error')).to_contain_text('QA_DENIED_saveSettings');expect(p.locator('#heavy-rules-never-list .heavy-app-path')).to_have_text(STEAM)
    assert native(p,'heavyAppDetection')['neverGamePaths']==[STEAM]
    p.locator('#heavy-rules-never-list .heavy-rules-remove').click();expect(p.locator('#heavy-rules .heavy-rule-row')).to_have_count(0);assert native(p,'heavyAppDetection')['neverGamePaths']==[]


def statuses(p):
    row={'kind':'priorityApp','name':'Fixture Editor','path':STEAM,'reason':'priorityApplication','confidenceScore':0,'confidenceLevel':'ignored','workingSetMb':100,'evidence':[]}
    p.evaluate('a=>qa.power.update("heavy",{enabled:false,active:true,planSwitchActive:false,explicitPriorityActive:true,detectedCount:13,activeProcesses:Array.from({length:8},(_,i)=>({...a,name:a.name+i}))})',row)
    expect(p.locator('#heavy-app-count')).to_have_text('13');label=p.locator('#heavy-app-state-label');expect(label).to_have_text(p.evaluate('I18n.feature("power","heavyStatusPriority",I18n.getLang())'))
    settings_detail(p,'detection','#heavy-app-list');expect(p.locator('#heavy-app-list .heavy-app-row')).to_have_count(8);expect(p.locator('#heavy-app-list .heavy-app-path').last).to_have_text(STEAM)
    p.evaluate('qa.power.update("heavy",{enabled:true,planSwitchActive:true,targetPlan:"balanced"})');expect(label).to_contain_text(p.evaluate('I18n.feature("power","plan_balanced",I18n.getLang())'))
    p.evaluate('qa.power.update("idle",{enabled:true,active:false,idleSeconds:120,idleMinutes:10,message:"waiting"})');expect(p.locator('#idle-status')).to_contain_text('2');expect(p.locator('#idle-status')).to_contain_text('10')
    p.evaluate('qa.power.update("idle",{active:true,targetPlan:"performance",message:"active"})');expect(p.locator('#idle-status')).to_contain_text(p.evaluate('I18n.feature("power","plan_performance",I18n.getLang())'))


def races(browser,root):
    ctx,p,errors=boot(browser,root)
    try:
        for method in ('getHeavyAppStatus','getIdlePowerGuardState'):delay(p,method,'old-read')
        visit(p); p.evaluate('qa.power.update("heavy",{active:true,detectedCount:12,explicitPriorityActive:true})');p.evaluate('qa.power.update("idle",{enabled:true,active:false,idleMinutes:33,message:"waiting",idleSeconds:180})')
        for method in ('getHeavyAppStatus','getIdlePowerGuardState'):release(p,method)
        expect(p.locator('#heavy-app-count')).to_have_text('12');expect(p.locator('#idle-status')).to_contain_text('33');expect(p.locator(MAIN[2])).to_be_checked()
        for result in ('hold','deny'):
            heavy_before=native(p,'heavyAppDetection')['enabled']; idle_before=native(p,'idlePowerGuard')['enabled']; start=len(calls(p,'setIdlePowerGuardEnabled'))
            delay(p,'saveSettings',result);p.locator(MAIN[1]).click();wait(p,'qa.power.pending("saveSettings")');p.locator(MAIN[2]).click();assert len(calls(p,'setIdlePowerGuardEnabled'))==start, 'Idle edit overtook full detection save';release(p,'saveSettings')
            wait(p,'n=>qa.calls.filter(c=>c[0]==="setIdlePowerGuardEnabled").length>n',start);assert native(p,'idlePowerGuard')['enabled']!=idle_before
            assert native(p,'heavyAppDetection')['enabled']==(not heavy_before if result=='hold' else heavy_before)
            if result=='deny':expect(p.locator('#heavy-app-error')).to_contain_text('QA_DENIED_saveSettings')
        prior=native(p,'idlePowerGuard')['enabled'];delay(p,'setIdlePowerGuardEnabled','deny');p.locator(MAIN[2]).click();release(p,'setIdlePowerGuardEnabled');expect(p.locator('#idle-error')).to_contain_text('QA_DENIED_setIdlePowerGuardEnabled');expect(p.locator(MAIN[2])).to_be_checked(checked=prior)
        unexpected=[e for e in errors if 'QA_DENIED_' not in e];assert not unexpected and not p.evaluate('qa.csp'),unexpected
    finally:ctx.close()


def unrelated_snapshot(browser, root, method, result, full_save_last):
    """The CPU tab also writes the whole settings document. Verify both disk and UI, not just an error toast."""
    ctx,p,errors=boot(browser,root)
    try:
        visit(p)
        heavy=method=='saveSettings'
        control=MAIN[1] if heavy else MAIN[2]
        key='heavyAppDetection' if heavy else 'idlePowerGuard'
        delay(p,method,result); p.locator(control).click(); wait(p,'m=>qa.power.pending(m)',method)
        route(p,'automations','rules'); p.locator('#vm-rules-sampling>summary').click()
        if full_save_last and not heavy: delay(p,'saveSettings','hold')
        p.locator('#cpu-sample-interval').fill('9'); p.locator('#cpu-sample-interval').press('Tab')
        if full_save_last:
            wait(p,'qa.power.pending("saveSettings")'); release(p,method); release(p,'saveSettings')
        else:
            wait(p,'qa.power.state("settings").cpuAutomation.sampleIntervalSeconds===9'); release(p,method)
        visit(p); wait(p,'qa.power.state("settings").cpuAutomation.sampleIntervalSeconds===9')
        # The independently successful full write includes the pending flag, a 517 contract.
        expected = not heavy
        assert native(p,key)['enabled']==expected,(method,result,'another tab undid an accepted change')
        expect(p.locator(control)).to_be_checked(checked=expected)
        assert p.evaluate('k=>window.__voltSettings.get()[k].enabled',key)==expected
        if result=='deny': expect(p.locator('#heavy-app-error' if heavy else '#idle-error')).to_contain_text('QA_DENIED_'+method)
        assert all('QA_DENIED_' in e for e in errors),errors
    finally:ctx.close()


def main():
    arg=argparse.ArgumentParser(description=__doc__);arg.add_argument('--root',type=Path,default=HERE.parents[1]/'src/VoltManager/wwwroot');arg.add_argument('--chromium');arg.add_argument('--output',type=Path);arg.add_argument('--shots',type=Path);args=arg.parse_args();root=args.root.resolve()
    if args.shots:args.shots.mkdir(parents=True,exist_ok=True)
    report={}
    with sync_playwright() as pw,pw.chromium.launch(executable_path=args.chromium) as browser:
        for lang,w,h,battery in [('it',1000,620,True),('es',1000,620,False),('en',1100,720,True),('zh',1366,768,False)]:
            ctx,p,errors=boot(browser,root,lang,w,h,battery)
            try:
                visit(p);report[lang]=check_default(p,w,h)
                if args.shots:p.screenshot(path=args.shots/(lang+'-default.png'))
                if lang=='it':keyboard_and_quick_action(p)
                settings_flow(p,battery);rules(p,w,args.shots/(lang+'-rule.png') if args.shots else None);statuses(p)
                unexpected=[e for e in errors if 'QA_DENIED_saveSettings' not in e];assert not unexpected and not p.evaluate('qa.csp'),unexpected
                print(lang,w,h,'PASS',flush=True)
            finally:ctx.close()
        races(browser,root)
        unrelated_snapshot(browser,root,'saveSettings','deny',False)
        unrelated_snapshot(browser,root,'setIdlePowerGuardEnabled','hold',True)
        unrelated_snapshot(browser,root,'setIdlePowerGuardEnabled','deny',False)
        report['browser']=browser.version;report['raceTests']='PASS'
    print(json.dumps(report,indent=2));
    if args.output:args.output.write_text(json.dumps(report,indent=2)+'\n')
if __name__=='__main__':main()

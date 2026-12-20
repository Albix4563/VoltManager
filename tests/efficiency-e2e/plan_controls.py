"""Plan editor and per-app keyboard regression replay; all power RPCs end in an inert fixture."""
import argparse
from contextlib import contextmanager
from pathlib import Path
import re
from playwright.sync_api import expect, sync_playwright
from dashboard import HERE, open_context, route, wait

# A pending response snapshots the requested plan. Tests deliver it out of order or reject it.
FIXTURE = r"""
window.createQaPowerFixture = ({settings,send}) => {
  const a = 'plan-a', b = 'plan-b', held = new Map(), pending = new Map();
  settings.rules = ['saver','balanced','performance'].map(id=>({id,thresholdPct:30,durationMinutes:2,enabled:true}));
  settings.appPowerProfiles = {enabled:true,rules:[
    {id:'one',enabled:true,name:'Design Studio',path:'C:/Mock/Studio.exe',targetPlan:'performance',keepAwake:false},
    {id:'two',enabled:true,name:'Notes',path:'C:/Mock/Notes.exe',targetPlan:'balanced',keepAwake:false}]};
  const source = {enabled:true,lowBatteryThresholdPercent:20};
  let active=a, catalog=[a,b];
  const advanced = g => {
    const obj = {planGuid:g,planName:g,processorEppSupported:true,coreParkingSupported:true,
      diskIdleSupported:true,wakeTimersSupported:g===a};
    for(const [key,v] of Object.entries({processorMin:g===a?11:21,processorMax:95,processorEpp:40,
      coreParkingMin:10,boostMode:2,pcieLinkState:1,diskIdle:123,wakeTimers:1})) {
      obj[key+'Ac']=v;obj[key+'Dc']=key==='processorMin'?v+2:v;
    }
    return obj;
  };
  const timeouts = g => ({planGuid:g,planName:g,displayTimeoutAc:g===a?600:900,displayTimeoutDc:120,
    sleepTimeoutAc:1800,sleepTimeoutDc:600,displayBrightnessAc:42,displayBrightnessDc:32});
  const data = Object.fromEntries([a,b].map(g=>[g,{...advanced(g),...timeouts(g)}]));
  window.planFixture={
    hold:(method,tag)=>held.set(method,tag), pending:tag=>pending.has(tag),
    release:(tag,fail=false)=>{const fn=pending.get(tag); if(!fn)throw Error('Missing '+tag);
      pending.delete(tag);fn(fail);}, remove:g=>catalog=catalog.filter(plan=>plan!==g)
  };
  const methods={
    listPowerPlans:()=>catalog.map(g=>({guid:g,name:g.toUpperCase(),isActive:g===active})),
    getPlanParameters:p=>data[p.planGuid||active], getPlanTimeouts:p=>data[p.planGuid||active],
    setPlanParameter:p=>{data[p.planGuid][p.settingKey+'Ac']=p.acValue;data[p.planGuid][p.settingKey+'Dc']=p.dcValue;return {success:true};},
    getPowerSourcePlanState:()=>source,setPowerSourcePlanSwitch:p=>Object.assign(source,p),
    getAppPowerProfileStatus:()=>({active:false,detectedCount:0,activeProfiles:[]}),
    saveSettings:p=>{Object.assign(settings,structuredClone(p));return {success:true};},
    pickAppPowerProfileExecutable:()=>({path:'C:/Mock/Fresh.exe'})
  };
  return { handle(id,method,payload) {
    if(!Object.hasOwn(methods,method))return false;
    // Reads snapshot at request time. A held write changes the fake OS only on
    // native completion, never on a rejected request.
    const write=method==='setPlanParameter', value=write?null:structuredClone(methods[method](payload));
    const finish=fail=>send(fail?{id,ok:false,error:'QA_DENIED_'+method}:
      {id,ok:true,result:write?methods[method](payload):value});
    if(held.has(method)){pending.set(held.get(method),finish);held.delete(method);}
    else queueMicrotask(()=>finish(false));return true;
  }};
};
"""

@contextmanager
def app(browser, root, lang, laptop, *, clock=False):
    w,h=(1100,720) if laptop else (1000,620)
    context,page,errors=open_context(browser,root,laptop,w,h,lang=lang,init=FIXTURE)
    try:
        if clock: page.clock.install()
        page.goto('https://app.local/index.html')
        wait(page,'window.VoltUiReorg?.ready && !!window.__voltSettings')
        expect(page.locator('html')).to_have_attribute('data-vm-has-battery',str(laptop).lower())
        yield page
        unexpected=[e for e in errors if 'QA_DENIED_' not in e]
        assert not unexpected,unexpected
        assert not page.evaluate("qa.csp.length || qa.calls.some(([m]) => m==='logError')")
    finally:
        context.close()

def hold(p,method,tag):
    p.evaluate('([m,t])=>planFixture.hold(m,t)',[method,tag])

def release(p,tag,fail=False):
    wait(p,'t=>planFixture.pending(t)',tag)
    p.evaluate('([t,f])=>planFixture.release(t,f)',[tag,fail])

def writes(p,method='setPlanParameter'):
    return p.evaluate("m=>qa.calls.filter(([name])=>m===name).map(x=>x[1])",method)

def tr(p,key):
    return p.evaluate('k=>I18n.t(k)',key)

def plans(p,sub):
    route(p,'power-plans');route(p,'power-plans',sub)

def read_states(p,kind):
    adv=kind=='advanced';method='getPlanParameters' if adv else 'getPlanTimeouts'
    select=p.locator('#adv-plan-select' if adv else '#power-timeout-plan-select')
    value=p.locator('#adv-processorMin-ac' if adv else '#power-timeout-display-ac')
    retry=p.get_by_role('button',name=tr(p,'setup_retry'),exact=True)
    hold(p,method,'initial')
    plans(p,'advanced' if adv else 'source')
    wait(p,"planFixture.pending('initial')")
    expect(value).to_be_disabled()
    release(p,'initial',True)
    expect(retry).to_be_visible()
    expect(value).to_be_disabled()
    expect(value).to_be_hidden()
    assert writes(p)==[]
    retry.press('Enter')
    expect(value).to_have_value('11' if adv else '600')
    expect(retry).to_be_hidden()
    for fail in (False,True):
        hold(p,method,'old')
        select.select_option('plan-b');wait(p,"planFixture.pending('old')")
        select.select_option('plan-a')
        expect(value).to_have_value('11' if adv else '600')
        release(p,'old',fail)
        expect(select).to_have_value('plan-a')
        expect(value).to_be_enabled()
        expect(retry).to_be_hidden()
        expect(value).to_have_value('11' if adv else '600')
    assert writes(p)==[], 'choosing a plan for editing or retrying never writes/activates it'
    return select,value

def advanced(p,laptop):
    select,value=read_states(p,'advanced')
    expect(value).to_have_accessible_name(re.compile(re.escape(tr(p,'adv_ac'))))
    expect(value).to_have_accessible_name(re.compile(re.escape(tr(p,'adv_proc_min'))))
    dc_switch=p.locator('#adv-toggle-dc')
    if laptop:
        expect(dc_switch).to_have_role('switch');expect(dc_switch).to_have_accessible_name(tr(p,'adv_show_dc'))
        dc_switch.press('Space');expect(dc_switch).to_be_checked()
        expect(p.locator('#adv-processorMin-dc')).to_have_accessible_name(re.compile(re.escape(tr(p,'adv_dc'))))
        dc_switch.press('Enter');expect(dc_switch).not_to_be_checked()
    else:
        expect(dc_switch).to_be_hidden()
    # Keyboard edits made just before changing plan never write another plan's values.
    value.press('ArrowRight');select.select_option('plan-b')
    expect(value).to_have_value('21')
    p.wait_for_timeout(680)  # cross the product debounce, including stale callbacks
    assert all(w=={'planGuid':'plan-a','settingKey':'processorMin','acValue':12,'dcValue':13}
               for w in writes(p)), writes(p)
    p.locator('#vm-detail-tab-advanced-devices').click()
    expect(p.locator('#adv-row-wakeTimers')).to_be_visible()
    expect(p.locator('#adv-row-wakeTimers')).to_contain_text(tr(p,'plan_value_unavailable'))
    expect(p.locator('#adv-wakeTimers-ac')).to_be_disabled()
    expect(p.locator('#adv-wakeTimers-ac')).to_be_hidden()
    p.locator('#vm-detail-tab-advanced-cpu').click()
    value.press('ArrowRight');wait(p,"qa.calls.some(([m,v])=>m==='setPlanParameter' && v.planGuid==='plan-b')")
    assert writes(p)[-1]=={'planGuid':'plan-b','settingKey':'processorMin','acValue':22,'dcValue':23}
    # A rejected old write must not trigger a retry/read/status for B after the switch.
    select.select_option('plan-a');expect(value).to_be_enabled()
    hold(p,'setPlanParameter','old-write');p.locator('#adv-boostMode-ac').select_option('3')
    select.select_option('plan-b');expect(value).to_have_value('22')
    reads=len(writes(p,'getPlanParameters'));release(p,'old-write',True)
    assert len(writes(p,'getPlanParameters'))==reads
    expect(p.locator('#adv-status-msg')).to_be_hidden()
    # The cleanup dialog or Windows can legitimately remove a selected plan.
    # A catalog refresh must not reintroduce a deleted GUID as a selectable option.
    n=len(writes(p))
    p.evaluate("planFixture.remove('plan-b');VoltAdvanced.reloadPowerPlans()")
    expect(select.locator('option[value=plan-b]')).to_have_count(0)
    expect(select).to_have_value('plan-a');expect(value).to_have_value('11')
    assert len(writes(p))==n

def screen(p,laptop):
    select,value=read_states(p,'screen')
    expect(value).to_have_accessible_name(re.compile(re.escape(tr(p,'power_timeout_display'))))
    expect(value).to_have_accessible_name(re.compile(re.escape(tr(p,'adv_ac'))))
    switch=p.locator('#toggle-power-source-plan-home')
    if laptop:
        p.locator('#vm-detail-tab-source-battery').click()
        expect(switch).to_have_role('switch');expect(switch).to_have_accessible_name(tr(p,'dash_power_source_title'))
        switch.press('Space');expect(switch).not_to_be_checked()
        assert writes(p,'setPowerSourcePlanSwitch')==[{'enabled':False}]
        p.locator('#vm-detail-tab-source-screen').click()
        expect(p.locator('#power-timeout-display-dc')).to_be_visible()
    else:
        expect(switch).to_be_hidden()
        expect(p.locator('#vm-panel-power-plans-source [data-vm-i18n=power_source_behavior_title]')).to_be_hidden()
        expect(p.locator('#power-timeout-display-dc')).to_be_hidden()
    select.select_option('plan-b');expect(value).to_have_value('900')
    value.select_option('300')
    assert writes(p)==[{'planGuid':'plan-b','settingKey':'displayTimeout','acValue':300,'dcValue':120}]
    hold(p,'setPlanParameter','old-write');value.select_option('1200')
    select.select_option('plan-a');expect(value).to_have_value('600')
    reads=len(writes(p,'getPlanTimeouts'));release(p,'old-write',True)
    assert len(writes(p,'getPlanTimeouts'))==reads
    expect(p.locator('#power-timeout-status')).to_be_empty()
    assert not any(writes(p,m) for m in ['setActivePlan','switchPlan','setManualOverride'])

def ordered_edits(p,laptop,adv):
    """Same GUID + parameter is ordered; other keys/GUIDs keep working."""
    plans(p,'advanced' if adv else 'source')
    prefix='#adv-boostMode' if adv else '#power-timeout-display'
    ac=p.locator(prefix+'-ac');dc=p.locator(prefix+'-dc')
    key='boostMode' if adv else 'displayTimeout'
    old,new,original_dc,edited_dc=('3','4',2,'1') if adv else ('300','1200',120,'300')
    select=p.locator('#adv-plan-select' if adv else '#power-timeout-plan-select')
    other=p.locator('#adv-pcieLinkState-ac' if adv else '#power-timeout-sleep-ac')
    status=p.locator('#adv-status-msg' if adv else '#power-timeout-status')
    read='getPlanParameters' if adv else 'getPlanTimeouts'
    expect(ac).to_have_value('2' if adv else '600')
    if adv and laptop: p.locator('#adv-toggle-dc').press('Space')
    count=len(writes(p,read))
    for rejected in (False,True):
        hold(p,'setPlanParameter','first');ac.select_option(old);wait(p,"planFixture.pending('first')")
        start=len(writes(p));ac.select_option(new)
        assert len(writes(p))==start, 'newer native write overtook a held write to the same pair'
        p.evaluate("I18n.setLang(I18n.getLang()==='es'?'it':'es')")
        expect(ac).to_have_value(new);expect(ac).to_be_enabled()
        if adv: p.locator('#vm-detail-tab-advanced-devices').click()
        hold(p,'setPlanParameter','other');other.select_option(('2' if not rejected else '0') if adv else ('300' if not rejected else '120'))
        wait(p,"planFixture.pending('other')");release(p,'other')
        if adv: p.locator('#vm-detail-tab-advanced-cpu').click()
        expect(status).to_be_empty()
        hold(p,'setPlanParameter','second');release(p,'first',rejected);wait(p,"planFixture.pending('second')")
        assert writes(p)[-1]=={'planGuid':'plan-a','settingKey':key,'acValue':int(new),'dcValue':original_dc}
        expect(status).to_be_empty();expect(ac).to_have_value(new);expect(ac).to_be_enabled()
        expect(status).to_have_attribute('aria-busy','true')
        release(p,'second');expect(status).to_have_text(tr(p,'adv_save_ok' if adv else 'power_timeout_saved'))
    assert len(writes(p,read))==count, 'superseded failure or success caused an unsolicited parameter read'
    p.evaluate("I18n.setLang('en')");expect(ac).to_have_value(new)
    if laptop:
        dc.select_option(edited_dc)
        assert writes(p)[-1]=={'planGuid':'plan-a','settingKey':key,'acValue':int(new),'dcValue':int(edited_dc)}
    before=len(writes(p));hold(p,'setPlanParameter','denied');ac.select_option(old)
    expect(status).to_be_empty();release(p,'denied',True)
    expect(ac).to_have_value(new);expect(status).to_have_text(tr(p,'adv_save_err' if adv else 'power_timeout_save_err'))
    assert len(writes(p,read))==count+1 and len(writes(p))==before+1
    # A rejected A edit cannot block B, nor write a queued A pair to B.
    hold(p,'setPlanParameter','a');ac.select_option(old);ac.select_option(new);select.select_option('plan-b')
    expect(ac).to_have_value('2' if adv else '900');ac.select_option(old)
    assert writes(p)[-1]['planGuid']=='plan-b'
    last=len(writes(p));release(p,'a',True)
    wait(p,"n=>qa.calls.filter(c=>c[0]==='setPlanParameter').length===n+1",last)
    assert writes(p)[-1]=={'planGuid':'plan-a','settingKey':key,'acValue':int(new),'dcValue':int(edited_dc) if laptop else original_dc}
    expect(select).to_have_value('plan-b');expect(ac).to_have_value(old)
    # A full read may snapshot the old pair while a write is hung. The read
    # must not wait for that write or roll back the eventual verified value.
    hold(p,'setPlanParameter','hung');ac.select_option(new)
    hold(p,read,'snapshot');p.evaluate("void VoltAdvanced.reloadPowerPlans()");wait(p,"planFixture.pending('snapshot')")
    release(p,'snapshot');expect(ac).to_have_value(new);expect(other).to_be_enabled()
    if adv: p.locator('#vm-detail-tab-advanced-devices').click()
    initial=other.input_value()
    hold(p,'setPlanParameter','independent-failure');other.select_option('2' if adv else '120')
    release(p,'independent-failure',True)
    expect(other).to_have_value(initial);expect(status).to_have_text(tr(p,'adv_save_err' if adv else 'power_timeout_save_err'))
    assert p.evaluate("planFixture.pending('hung')"), 'an unrelated native write remains outstanding'
    if adv: p.locator('#vm-detail-tab-advanced-cpu').click()
    release(p,'hung');expect(ac).to_have_value(new)
    for removed in (False,True):
        hold(p,'setPlanParameter','b');ac.select_option(old);ac.select_option(new);n=len(writes(p))
        if removed: p.evaluate("planFixture.remove('plan-b')")
        hold(p,'listPowerPlans','uncertain');p.evaluate("void VoltAdvanced.reloadPowerPlans()")
        wait(p,"planFixture.pending('uncertain')");release(p,'b')
        assert len(writes(p))==n, 'a queued write was dispatched against an unverified catalog'
        if removed:  # Even a permanently late older catalog cannot block the latest.
            p.evaluate("VoltAdvanced.reloadPowerPlans()")
            expect(select).to_have_value('plan-a');expect(ac).to_be_enabled()
        release(p,'uncertain')
        if removed:
            assert len(writes(p))==n, 'queued write was sent to a deleted GUID'
        else:
            wait(p,"n=>qa.calls.filter(c=>c[0]==='setPlanParameter').length===n+1",n)
            assert writes(p)[-1]['planGuid']=='plan-b' and writes(p)[-1]['acValue']==int(new)
            expect(ac).to_have_value(new)

def screen_order(p,laptop):
    ordered_edits(p,laptop,False)

def advanced_order(p,laptop):
    ordered_edits(p,laptop,True)

def catalog_reopen(p,adv):
    sub='advanced' if adv else 'source';read='getPlanParameters' if adv else 'getPlanTimeouts'
    plans(p,sub)
    select=p.locator('#adv-plan-select' if adv else '#power-timeout-plan-select')
    field=p.locator('#adv-processorMin-ac' if adv else '#power-timeout-display-ac')
    a,b=('11','21') if adv else ('600','900')
    expect(field).to_have_value(a);select.select_option('plan-b');expect(field).to_have_value(b)
    route(p,'settings');hold(p,'listPowerPlans','valid');route(p,'power-plans');wait(p,"planFixture.pending('valid')")
    expect(field).to_be_disabled();expect(field).to_be_hidden()
    release(p,'valid');expect(select).to_have_value('plan-b');expect(field).to_be_enabled();expect(field).to_have_value(b)
    route(p,'settings')
    # Older list includes B. A newly completed list removes B while hidden.
    hold(p,'listPowerPlans','old');p.evaluate("void VoltAdvanced.reloadPowerPlans()");wait(p,"planFixture.pending('old')")
    p.evaluate("planFixture.remove('plan-b');VoltAdvanced.reloadPowerPlans()")
    hold(p,'listPowerPlans','reopening');route(p,'power-plans');wait(p,"planFixture.pending('reopening')")
    expect(select).to_have_value('plan-a');expect(field).to_be_disabled();expect(field).to_be_hidden()
    release(p,'old');expect(field).to_be_disabled();expect(field).to_be_hidden()
    hold(p,read,'new-values');release(p,'reopening');wait(p,"planFixture.pending('new-values')")
    expect(select).to_have_value('plan-a');expect(select.locator('option[value=plan-b]')).to_have_count(0)
    expect(field).to_be_disabled();expect(field).to_be_hidden()
    field.dispatch_event('input' if adv else 'change');assert not writes(p)
    release(p,'new-values');expect(field).to_be_enabled();expect(field).to_have_value(a);assert not writes(p)

def screen_reopen(p,_):
    catalog_reopen(p,False)

def advanced_reopen(p,_):
    catalog_reopen(p,True)

# Typed on plan B while plan A remains active. Assert the native pair as well
# as the rendered field: a temporary UI update alone is not a successful edit.
SLIDER_PAIR = {'planGuid':'plan-b','settingKey':'processorMin','acValue':22,'dcValue':23}

def stage_b(p):
    plans(p,'advanced')
    select=p.locator('#adv-plan-select'); field=p.locator('#adv-processorMin-ac')
    select.select_option('plan-b');expect(field).to_have_value('21')
    field.press('ArrowRight');expect(field).to_have_value('22')
    assert writes(p)==[]
    return select,field

def catalog_hold(p,tag):
    hold(p,'listPowerPlans',tag);p.evaluate("void VoltAdvanced.reloadPowerPlans()")
    wait(p,'t=>planFixture.pending(t)',tag)

def assert_b_saved(p):
    assert writes(p)==[SLIDER_PAIR],writes(p)
    assert p.evaluate("""async()=>{const v=await Host.call('getPlanParameters',{planGuid:'plan-b'});
                         return [v.processorMinAc,v.processorMinDc]}""")==[22,23]

def slider_redundant(p,_):
    select,field=stage_b(p)
    p.evaluate("qa.post('activePlanChanged',{guid:'plan-a',name:'PLAN-A'})")
    p.clock.fast_forward(700)
    assert_b_saved(p)
    expect(select).to_have_value('plan-b');expect(field).to_have_value('22');expect(field).to_be_focused()
    # Leaving the view and a deliberate change of selected plan are different.
    field.press('ArrowRight');select.select_option('plan-a');expect(field).to_have_value('11')
    p.clock.fast_forward(700);assert_b_saved(p)

def slider_removed(p,_):
    select,_field=stage_b(p)
    route(p,'settings');p.evaluate("planFixture.remove('plan-b')");catalog_hold(p,'deleted')
    p.clock.fast_forward(700)
    assert writes(p)==[],('deleted GUID written before the catalog answered',writes(p))
    release(p,'deleted')
    expect(select.locator('option[value=plan-b]')).to_have_count(0)
    p.clock.fast_forward(700);assert writes(p)==[]

def slider_delayed(p,_):
    select,field=stage_b(p);catalog_hold(p,'older');catalog_hold(p,'current')
    p.clock.fast_forward(700)
    assert writes(p)==[]
    hold(p,'getPlanParameters','snapshot');hold(p,'setPlanParameter','native')
    release(p,'current')  # the older catalog may never answer
    wait(p,"planFixture.pending('native') && planFixture.pending('snapshot')")
    assert writes(p)==[SLIDER_PAIR]
    release(p,'native');release(p,'snapshot')  # read captured 21 before the setter completed
    expect(select).to_have_value('plan-b');expect(field).to_have_value('22');expect(field).to_be_focused()
    release(p,'older');p.clock.fast_forward(700);assert_b_saved(p)

def slider_old_catalog(p,_):
    select,_field=stage_b(p);route(p,'settings')
    catalog_hold(p,'old-b-exists')
    p.evaluate("planFixture.remove('plan-b')");catalog_hold(p,'new-b-deleted')
    release(p,'old-b-exists');p.clock.fast_forward(700)
    assert writes(p)==[],('obsolete catalog released a staged write',writes(p))
    release(p,'new-b-deleted')
    expect(select.locator('option[value=plan-b]')).to_have_count(0)
    p.clock.fast_forward(700);assert writes(p)==[]

def slider_failed_catalog(p,_):
    select,field=stage_b(p);catalog_hold(p,'rejected')
    p.clock.fast_forward(700);release(p,'rejected',True)
    expect(field).to_be_disabled();expect(p.locator('#adv-read-error')).to_be_visible()
    n=len(writes(p,'listPowerPlans'));p.clock.fast_forward(2000)
    assert not writes(p) and len(writes(p,'listPowerPlans'))==n,'failed catalog must not write or poll'
    p.locator('#adv-retry').press('Enter')
    expect(field).to_be_enabled();expect(select).to_have_value('plan-b');assert_b_saved(p)
    expect(field).to_have_value('22')

STAGED_CASES=[slider_redundant,slider_removed,slider_delayed,slider_old_catalog,slider_failed_catalog]

def profiles(p,_):
    hold(p,'getAppPowerProfileStatus','initial-profiles')
    route(p,'automations');route(p,'automations','profiles')
    wait(p,"planFixture.pending('initial-profiles')")
    p.evaluate("qa.post('appPowerProfileActivityChanged',{active:true,detectedCount:1,activeProfiles:[{ruleId:'two'}]})")
    release(p,'initial-profiles')
    expect(p.locator('#app-profile-count')).to_have_text('1')
    master=p.locator('#toggle-app-profile-main')
    expect(master).to_have_role('switch');expect(master).to_have_accessible_name(re.compile(r'\S'))
    master.press('Space');expect(master).not_to_be_checked()
    master.press('Enter');expect(master).to_be_checked()
    row=p.locator('.app-profile-row[data-rule-id=one]')
    for cls in ('plan','keep-awake','toggle-rule','remove-rule'):
        expect(row.locator('.app-profile-'+cls)).to_have_accessible_name(re.compile('Design Studio'))
    target=row.locator('select');target.focus();target.press('ArrowDown');target.press('Enter')
    expect(target).to_have_value('balanced');expect(target).to_be_focused()
    keep=row.locator('.app-profile-keep-awake'); keep.press('Space')
    expect(keep).to_have_attribute('aria-pressed','true');expect(keep).to_be_focused()
    toggle=row.locator('.app-profile-toggle-rule'); toggle.press('Enter')
    expect(toggle).to_have_attribute('aria-pressed','false');expect(toggle).to_be_focused()
    p.evaluate("qa.post('appPowerProfileActivityChanged',{active:true,detectedCount:1,activeProfiles:[{ruleId:'two'}]})")
    expect(toggle).to_be_focused()
    row.locator('.app-profile-remove-rule').press('Enter')
    expect(p.locator('.app-profile-row[data-rule-id=two] .app-profile-remove-rule')).to_be_focused()
    p.locator('.app-profile-remove-rule').press('Space')
    add=p.locator('#btn-app-profile-add');expect(add).to_be_focused()
    add.press('Enter');expect(p.locator('.app-profile-row')).to_have_count(1)
    wait(p,"qa.calls.some(([m,v])=>m==='saveSettings' && v.appPowerProfiles.rules.some(r=>r.path==='C:/Mock/Fresh.exe'))")
    assert len(writes(p,'pickAppPowerProfileExecutable'))==1

def rules(p,_):
    route(p,'automations');route(p,'automations','rules')
    for id,title in [('master-toggle','power_master_title'),('rule-saver-toggle','power_rule_saver'),
                     ('rule-balanced-toggle','power_rule_balanced'),('rule-performance-toggle','power_rule_performance')]:
        cb=p.locator('#'+id);expect(cb).to_have_role('checkbox')
        expect(cb).to_have_accessible_name(re.compile(re.escape(tr(p,title)),re.I))
        cb.focus();expect(cb).to_be_focused();cb.press('Space');expect(cb).not_to_be_checked()
    wait(p,"qa.calls.some(([m,v])=>m==='saveSettings' && !v.masterAutomationEnabled && v.rules.every(r=>!r.enabled))")

if __name__=='__main__':
    ap=argparse.ArgumentParser(description=__doc__);ap.add_argument('--root',type=Path,default=HERE.parents[1]/'src/VoltManager/wwwroot')
    cases=[advanced,screen,profiles,rules,screen_order,advanced_order,screen_reopen,advanced_reopen,*STAGED_CASES]
    ap.add_argument('--chromium');ap.add_argument('--only',choices=[c.__name__ for c in cases])
    args=ap.parse_args()
    with sync_playwright() as pw,pw.chromium.launch(executable_path=args.chromium) as browser:
        for case in cases:
            if args.only and case.__name__!=args.only: continue
            for lang,laptop in [('it',True),('es',False)]:
                with app(browser,args.root.resolve(),lang,laptop,clock=case in STAGED_CASES) as p: case(p,laptop)
                print('PASS',case.__name__,lang,'laptop' if laptop else 'desktop',browser.version,flush=True)

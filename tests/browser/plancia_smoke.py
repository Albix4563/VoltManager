"""Optional Chromium/WebView-frontend smoke. Uses synthetic native replies, never Windows power actions."""
import json, os, threading
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from io import BytesIO
from PIL import Image
from playwright.sync_api import sync_playwright, expect
ROOT = Path(__file__).resolve().parents[2] / "src/VoltManager/wwwroot"
class Quiet(SimpleHTTPRequestHandler):
    def log_message(self, *args): pass
fixture = """({lang,hasBattery}) => {
localStorage.setItem('volt_lang',lang); let handlers=[];
window.calls=[];
window.push=(event,data)=>handlers.forEach(fn=>fn({data:{event,data}}));
window.s={appearanceMode:sessionStorage.getItem('qa-mode') || 'light',font:'georgia',animationLevel:'high',themeColor:'red',customThemeColor:'#FF0000',language:lang,
rules:[], welcomeCompleted:true,tourCompleted:true,widgets:{enabled:true,items:[],appearance:{material:'solid',tint:'ember',gradient:'diagonal',intensity:73}},
globalHotkeys:{enabled:false},cpuAutomation:{enabled:false,rules:[]},appPowerProfiles:{enabled:false,profiles:[]},
heavyAppDetection:{enabled:false},idlePowerGuard:{enabled:false,idleMinutes:10},masterAutomationEnabled:false,autoUpdates:{enabled:false},powerSourcePlan:{},keepAwake:{}};
const plan={planId:'balanced',name:'Balanced'};
function reply(m,p) {switch(m) {
case 'getSettings':return {settings:s,theme:{appearanceMode:s.appearanceMode},resolvedLanguage:lang,resolvedLocale:lang};
case 'setAppearanceMode': s.appearanceMode=p.appearanceMode;sessionStorage.setItem('qa-mode',s.appearanceMode); push('themeChanged',{appearanceMode:s.appearanceMode});return {appearanceMode:s.appearanceMode};
case 'getLanguage':return {language:lang,locale:lang}; case 'getSystemInfo':return {hasBattery,appVersion:'test',ramTotalGb:32,logicalCores:8};
case 'checkDefaultPlans':return {allPresent:true,installed:[],missing:[]};
case 'getActivePlan':return plan; case 'getActivePlanReason':return {source:'appProfile',detail:'Editor-QA'};
case 'getPowerTimeouts':return {displayAcMinutes:15,displayDcMinutes:5,sleepAcMinutes:30,sleepDcMinutes:10};
case 'getKeepAwakeState':return {enabled:false};case 'getHeavyAppActivity':return {active:false};
case 'getWidgetsState':return {...s.widgets,monitors:[]};
case 'getBatteryPower':return {available:hasBattery,status:'discharging',batteryPercent:75,onAc:false};
case 'getStorageDrives':case 'getLaunchers':case 'listPowerPlans':case 'getStartupApps':case 'getTopProcesses':return [];
case 'getPlanHistory':return {entries:[],revision:1}; case 'getBatteryHistory':return {samples:[]};
case 'getScreenBrightness':return {supported:hasBattery,level:50}; default:return {};
}}
window.chrome=window.chrome||{};Object.defineProperty(chrome,'webview',{value:{addEventListener:(name,fn)=>handlers.push(fn),postMessage:({id,method,payload})=>{calls.push({method,payload});queueMicrotask(()=>handlers.forEach(fn=>fn({data:{id,ok:true,result:reply(method,payload||{})}})));}}});
}"""
def check_ink(page,selector):
    """Compare computed foreground with the rendered (including gradient) surface below it."""
    element=page.locator(selector).first
    expect(element).to_be_visible(); element.scroll_into_view_if_needed()
    rgba=element.evaluate("""el=>{const ctx=document.createElement('canvas').getContext('2d');
      ctx.fillStyle=getComputedStyle(el).color;ctx.fillRect(0,0,1,1);
      let a=1;for(let n=el;n;n=n.parentElement)a*=Number(getComputedStyle(n).opacity);
      return [...ctx.getImageData(0,0,1,1).data,a];}""")
    im=Image.open(BytesIO(element.screenshot())).convert('RGB')
    background=max(im.getcolors(im.width*im.height),key=lambda item:item[0])[1]
    alpha=rgba[3]/255*rgba[4]
    foreground=[a*alpha+b*(1-alpha) for a,b in zip(rgba[:3],background)]
    def l(rgb):
        c=[v/255 for v in rgb]
        return sum(w*(v/12.92 if v<=.04045 else ((v+.055)/1.055)**2.4) for w,v in zip((.2126,.7152,.0722),c))
    lo,hi=sorted([l(foreground),l(background)])
    ratio=(hi+.05)/(lo+.05)
    assert ratio>=4.5,(selector,rgba,background,ratio)

def check_panels(page):
    def route(view,panel):
        page.locator('#nav-list [data-view="'+view+'"]').click()
        page.locator('#vm-tab-'+view+'-'+panel).click()
    check_ink(page,'#vm-top-plan')
    route('monitoring','hardware');check_ink(page,'#vm-tab-monitoring-hardware span:last-child')
    route('power-plans','active')
    history=page.locator('.plan-history-filter[aria-pressed="false"]').first
    if not history.is_visible():page.locator('#open-plan-history').click()
    check_ink(page,'.plan-history-filter[aria-pressed="false"]')
    route('power-plans','source')
    for id in ['display-ac','display-dc','sleep-ac','sleep-dc']:check_ink(page,'#power-timeout-'+id+'-label')
    route('power-plans','keep-awake');check_ink(page,'#keep-awake-badge-label')
    route('automations','rules');check_ink(page,'#rule-saver-target');check_ink(page,'#rule-balanced-target')
    route('automations','gaming');check_ink(page,'#heavy-app-state-label')
    page.locator('#nav-list [data-view="overview"]').click()

def main():
    sv=ThreadingHTTPServer(('127.0.0.1',0),partial(Quiet,directory=str(ROOT))); threading.Thread(target=sv.serve_forever,daemon=True).start()
    url=f'http://127.0.0.1:{sv.server_port}/'
    try:
        with sync_playwright() as pw:
            browser=pw.chromium.launch(executable_path=os.getenv('VOLTMANAGER_CHROME') or None,args=['--disable-dev-shm-usage','--no-sandbox'])
            for i,lang in enumerate(('it','en','es','zh')):
                context=browser.new_context(viewport={'width':1100 if i%2==0 else 1440,'height':700 if i%2==0 else 900},reduced_motion='reduce' if i%2 else 'no-preference')
                context.add_init_script('('+fixture+')('+json.dumps({'lang':lang,'hasBattery':i%2==0})+')')
                p=context.new_page(); p.set_default_timeout(5500); errors=[];p.on('pageerror',lambda e: errors.append(str(e)))
                p.goto(url+'index.html?appearanceMode=light')
                hero=p.locator('.plancia-hero'); expect(hero).to_be_visible(); expect(hero).to_contain_text('Editor-QA')
                if i==0:check_panels(p)
                assert p.locator('.side-nav__title').evaluate("el=>el.scrollWidth<=el.clientWidth+1"),'clipped brand'
                assert p.evaluate("I18n.getLang()")==lang
                expect(p.locator('#ov-status-plan')).not_to_have_text('--')
                metrics={'cpu':38,'gpu':24,'gpuAvailable':True,'ramPct':56,'ramUsedGb':18,'ramTotalGb':32,'disk':12,'diskAvailable':True}
                p.evaluate("m=>push('metrics',m)",metrics)
                for k,v in [('cpu',38),('gpu',24),('ram',56),('disk',12)]:expect(p.locator('#ov-metric-'+k)).to_have_text(f'{v}%')
                assert p.evaluate("getComputedStyle(document.documentElement).colorScheme")=='light'
                assert p.evaluate("getComputedStyle(document.body).fontFamily").startswith('Inter')
                assert p.evaluate("document.getAnimations().filter(a=>a.playState==='running').length")==0
                assert not p.locator('#font-select, #animation-level-select,[data-widget-tint],#theme-chooser-open').count()
                assert p.evaluate("document.documentElement.scrollWidth <= innerWidth")
                if i==0:
                    old=p.viewport_size
                    for width,height in [(900,560),(820,560),(690,520),(640,480)]:
                        p.set_viewport_size({"width":width,"height":height})
                        assert p.locator('#side-nav').bounding_box()['width']<=61
                        assert p.locator('#app-main').bounding_box()['x']<=61
                        assert p.locator('#ov-metric-disk').bounding_box()['y']<height
                        expect(p.locator('#nav-list [data-view="widgets"]')).to_have_attribute('aria-label','Widget desktop')
                    p.set_viewport_size(old)
                for k in ['#ov-status-plan','#ov-plan-reason','#ov-metric-disk']:
                    box=p.locator(k).bounding_box(); assert box and 0<=box['y']<p.viewport_size['height'],(k,box)
                if os.getenv('VOLTMANAGER_SCREENSHOT') and i==0:p.screenshot(path=os.getenv('VOLTMANAGER_SCREENSHOT')+'-light.png')
                p.locator('.plancia-open').focus();p.keyboard.press('Enter');expect(p.locator('#vm-panel-power-plans-active')).to_be_visible()
                p.keyboard.press('Control+k');search=p.locator('#vm-global-search-input');expect(search).to_be_focused();search.fill({'it':'scuro','en':'dark','es':'oscuro','zh':'深色'}[lang]);p.keyboard.press('Enter')
                select=p.locator('#appearance-mode');expect(select).to_be_visible();expect(select).to_have_value('light')
                select.select_option('dark');expect(p.locator('html')).to_have_attribute('data-appearance-mode','dark')
                assert 'appearanceMode=dark' in p.url and p.evaluate("getComputedStyle(document.documentElement).colorScheme")=='dark'
                p.locator('#btn-sidebar-toggle').click(); expect(p.locator('#btn-sidebar-toggle')).to_have_attribute('aria-expanded','false')
                p.locator('#btn-sidebar-toggle').click();expect(p.locator('#btn-sidebar-toggle')).to_have_attribute('aria-expanded','true')
                p.locator('#nav-list [data-view="overview"]').click();expect(hero).to_be_visible()
                if i==0:check_panels(p)
                if os.getenv('VOLTMANAGER_SCREENSHOT') and i==0:p.screenshot(path=os.getenv('VOLTMANAGER_SCREENSHOT')+'-dark.png')
                p.evaluate("push('activePlanChanged',{name:'Native custom plan',plan:null});push('activePlanReasonChanged',{source:'heavyApp',detail:'App-QA'})")
                expect(p.locator('#ov-status-plan')).to_have_text('Native custom plan');expect(hero).to_contain_text('App-QA')
                p.locator('#nav-list [data-view="monitoring"]').click();p.locator('#vm-tab-monitoring-hardware').focus();p.keyboard.press('ArrowDown');expect(p.locator('#vm-panel-monitoring-processes')).to_be_visible()
                p.locator('#nav-list [data-view="system-tools"]').click();expect(p.locator('#storage-drive')).to_be_visible();assert not p.locator('[data-storage-tool],#storage-optimize,#thermal-guard-panel').count()
                p.locator('#nav-list [data-view="widgets"]').click();p.locator('#vm-tab-widgets-appearance').click()
                for kind in ['material','gradient']:expect(p.locator('[data-widget-'+kind+']').first).to_be_visible()
                expect(p.locator('#widget-appearance-intensity')).to_be_visible()
                for kind in ('clock','calendar','usage','power','plans','launcher','apps','actions','brightness','processes','memory'):
                    p.goto(url+'widgets.html?w='+kind+'&s=medium&appearanceMode=light')
                    card=p.locator('.desktop-widget');expect(card).to_be_visible();expect(card).to_have_attribute('data-gradient','diagonal');expect(card).to_have_attribute('data-tint','theme')
                    dims=card.bounding_box();p.evaluate("window.originalCard=document.querySelector('.desktop-widget');push('themeChanged',{appearanceMode:'dark'})")
                    expect(p.locator('html')).to_have_attribute('data-appearance-mode','dark');assert card.bounding_box()==dims and p.evaluate("originalCard===document.querySelector('.desktop-widget')")
                    if kind=='clock':
                        # Native may recover its requested acrylic after previously falling back to solid.
                        for material in ('acrylic','solid'):
                            p.evaluate("m=>push('widgetAppearanceChanged',{...s.widgets.appearance,material:m})",material)
                            expect(card).to_have_attribute('data-material',material)
                            expect(card).to_have_attribute('data-gradient','diagonal')
                            assert card.bounding_box()==dims and p.evaluate("originalCard===document.querySelector('.desktop-widget')")
                    if kind=='usage':
                        p.evaluate("m=>push('metrics',m)",metrics);expect(p.locator('#usage-cpu')).to_have_text('38%')
                assert not errors,errors
                print('PASS',lang,p.viewport_size,'both modes, live plan/reason/metrics, keyboard search/nav, 11 widgets',flush=True)
                context.close()
            browser.close()
    finally:sv.shutdown();sv.server_close()
if __name__=='__main__':main()

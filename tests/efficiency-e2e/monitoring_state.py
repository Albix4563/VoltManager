"""Monitoring regressions through the shipped page/bridge. Only native sensor replies are simulated."""
import argparse
import json
from contextlib import contextmanager
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from dashboard import HERE, open_context, route, wait

PROCESS = 'getTopProcesses'
HEALTH, FLOW, HISTORY = 'getBatteryHealth', 'getBatteryPower', 'getBatteryHistory'
FIXTURE = """
window.createQaPowerFixture = ({send}) => {
  const sensors = new Set(['getTopProcesses','getBatteryHealth','getBatteryPower','getBatteryHistory']);
  const waiting = new Map();
  window.sensor = {
    pending: m => !!waiting.get(m)?.length,
    reply: ([m,value,rejected,index=0]) => {
      const ids=waiting.get(m); if(!ids || index>=ids.length) throw Error('No reading: '+m);
      const id=ids.splice(index,1)[0];
      send(rejected ? {id,ok:false,error:'QA_MONITOR_DENIED'} : {id,ok:true,result:value});
    }
  };
  return {handle(id,m) {
    if(m==='getPowerSourcePlanState' && window.initialSource) {
      queueMicrotask(()=>send({id,ok:true,result:structuredClone(window.initialSource)})); return true;
    }
    if(!sensors.has(m)) return false;
    if(!waiting.has(m)) waiting.set(m,[]);
    waiting.get(m).push(id); return true;
  }};
};
"""

@contextmanager
def app(browser, root, battery=True, lang='en', initial_source=None):
    prelude='window.initialSource='+json.dumps(initial_source)+';\n'
    ctx, p, errors = open_context(browser, root, battery, 1000, 620, lang=lang, init=prelude+FIXTURE)
    try:
        p.goto('https://app.local/index.html')
        wait(p, 'window.VoltUiReorg?.ready && !!window.__voltSettings')
        p.evaluate('document.fonts.ready')
        yield p
        assert not [e for e in errors if 'QA_MONITOR_DENIED' not in e], errors
        assert not p.evaluate('qa.csp'), p.evaluate('qa.csp')
        assert not p.evaluate("qa.calls.filter(c=>/^(set|schedule|execute|clear|save|logError)/.test(c[0]))")
    finally:
        ctx.close()


def tab(p, sub):
    route(p, 'monitoring')
    route(p, 'monitoring', sub)
    return p.locator('#vm-monitoring-' + sub)


def reply(p, method, value=None, denied=False, index=0):
    wait(p, 'm=>sensor.pending(m)', arg=method)
    p.evaluate('x=>sensor.reply(x)', [method, value, denied, index])
    p.evaluate('()=>new Promise(resolve=>setTimeout(resolve,0))')  # include the app's promise/mutation-observer turns


def resume(p):
    # The normal visibility lifecycle immediately requests fresh readings on re-entry.
    p.evaluate('qa.visibility(true); qa.visibility(false)')


def visible_text(panel):
    return panel.inner_text().strip()


def process_initial(browser, root):
    translations = {
        'en': ('Loading…', 'No processes reported.', 'Couldn’t read the process list.'),
        'it': ('Caricamento…', 'Nessun processo segnalato.', 'Impossibile leggere l’elenco dei processi.'),
        'es': ('Cargando…', 'No se han detectado procesos.', 'No se pudo leer la lista de procesos.'),
        'zh': ('正在加载…', '未报告任何进程。', '无法读取进程列表。'),
    }
    translations['xx'] = translations['en']  # existing core-catalog fallback for an unsupported locale
    for lang, (loading, empty, error) in translations.items():
        with app(browser, root, lang=lang) as p:
            panel = tab(p, 'processes')
            state = panel.get_by_role('status')
            expect(state).to_have_text(loading)
            reply(p, PROCESS, [])
            expect(state).to_have_text(empty)
            resume(p)
            reply(p, PROCESS, denied=True)
            expect(state).to_have_text(error)


def process_throttled_error(browser, root):
    with app(browser, root) as p:
        p.evaluate('qa.profile(true)')
        panel = tab(p, 'processes')
        reply(p, PROCESS, denied=True)
        assert 'ouldn’t read' in visible_text(panel)
        before = p.evaluate("qa.calls.filter(c=>c[0]==='getTopProcesses').length")
        # A quick re-entry is inside the bridge's resource-policy cache interval.
        # No successful enumeration took place: its initial cache is not a confirmed empty list.
        resume(p)
        assert p.evaluate("qa.calls.filter(c=>c[0]==='getTopProcesses').length") == before
        assert 'ouldn’t read' in visible_text(panel), visible_text(panel)
    with app(browser, root) as p:
        p.evaluate('qa.profile(true)')
        panel = tab(p, 'processes')
        wait(p, 'sensor.pending("getTopProcesses")')
        p.wait_for_timeout(3050)  # real resource policy: minimum 3000 ms *from dispatch*, not from settlement
        reply(p, PROCESS, denied=True)
        before = p.evaluate("qa.calls.filter(c=>c[0]==='getTopProcesses').length")
        resume(p)
        assert p.evaluate("qa.calls.filter(c=>c[0]==='getTopProcesses').length") == before + 1
        reply(p, PROCESS, [])
        assert 'No processes reported.' in visible_text(panel)


def process_rows(browser, root):
    with app(browser, root) as p:
        panel = tab(p, 'processes')
        rows = [dict(name='Task ' + str(i % 3), pid=4200+i, instances=i+1, cpuPercent=32-i, ramMb=256*(i+1)) for i in range(8)]
        first = True
        for items in (rows, [rows[7]], [], [rows[6],rows[3]]):
            if not first:
                resume(p)
            reply(p, PROCESS, items)
            visible = panel.locator('.process-row:visible')
            assert visible.count() == len(items), (len(items), visible.count(), visible_text(panel))
            for i, item in enumerate(items):
                row = visible.nth(i)
                expect(row.locator('.process-rank')).to_have_text('#' + str(i+1))
                expect(row.locator('.process-name')).to_have_text(item['name'])
                expected_meta = (str(item['instances'])+'× · ' if item['instances']>1 else '') + 'PID ' + str(item['pid'])
                expect(row.locator('.process-meta')).to_have_text(expected_meta)
                expect(row.locator('.process-cpu .process-value')).to_have_text(f"{item['cpuPercent']:.1f}%")
            if items:
                expected_mb = items[0]['ramMb']
                ram = visible.first.locator('.process-ram .process-value')
                expect(ram).to_have_text(f'{expected_mb/1024:.1f} GB' if expected_mb >= 1024 else f'{expected_mb} MB')
                # The row itself contains paint: scrollWidth on the document cannot detect clipped RAM glyphs.
                spill = ram.evaluate("""e=>{const r=document.createRange();r.selectNodeContents(e);
                    const t=r.getBoundingClientRect();let overflow=0;
                    for(let n=e;n;n=n.parentElement){const s=getComputedStyle(n),b=n.getBoundingClientRect();
                        if(/paint|content|strict/.test(s.contain)||/hidden|clip|auto|scroll/.test(s.overflowX))
                            overflow=Math.max(overflow,b.left-t.left,t.right-b.right);}
                    return overflow;}""")
                assert spill <= 1, (expected_mb,spill)
            else:
                assert 'No processes reported.' in visible_text(panel), visible_text(panel)
            if first:
                p.evaluate("window.originalRows=[...document.querySelectorAll('#processes-list .process-row')]")
            assert p.evaluate("originalRows.length===8 && originalRows.every((e,i)=>e===document.querySelectorAll('#processes-list .process-row')[i])")
            assert panel.locator('.process-row.hidden').evaluate_all('rows=>rows.every(r=>r.getBoundingClientRect().height===0)')
            first = False
        resume(p)
        reply(p, PROCESS, denied=True)
        assert 'last process list' in visible_text(panel) and 'PID 4206' in visible_text(panel)
        resume(p)
        reply(p, PROCESS, [rows[6],rows[3]])
        expect(panel.get_by_role('status')).to_be_hidden()
        # Real data delivered again, in a different JS array. No writes in the process subtree.
        p.evaluate("""window.rowChanges=0;
            new MutationObserver(rs=>{rowChanges+=rs.length}).observe(document.getElementById('vm-monitoring-processes'),
              {subtree:true,attributes:true,childList:true,characterData:true})""")
        resume(p)
        reply(p, PROCESS, [rows[6],rows[3]])
        assert p.evaluate('rowChanges') == 0
        # Core language translation must reuse rows and must not schedule its own enumeration.
        before = p.evaluate("qa.calls.filter(x=>x[0]==='getTopProcesses').length")
        p.evaluate("qa.post('languageChanged',{language:'it'})")
        expect(panel.locator('.process-head-name')).to_have_text('Processo')
        assert p.evaluate("originalRows.every((e,i)=>e===document.querySelectorAll('#processes-list .process-row')[i])")
        assert p.evaluate("qa.calls.filter(x=>x[0]==='getTopProcesses').length") == before


def battery_transitions(browser, root):
    with app(browser, root) as p:
        panel = tab(p, 'battery')
        # A partial response that has no data is not evidence that *all three* sensors are empty.
        reply(p, HEALTH, {'available': True, 'healthPercent': None})
        reply(p, HISTORY, {'samples': [{'t':10,'pct':0}, {'t':20,'pct':None}]})
        assert 'Reading battery data' in visible_text(panel) and 'no readings' not in visible_text(panel), visible_text(panel)
        reply(p, FLOW, denied=True)
        assert 'Battery detected, but no readings' in visible_text(panel), visible_text(panel)
        assert panel.locator('section:visible').count() == 0
        flow = {'available':True,'onAc':False,'status':'discharging','batteryPercent':0,'powerWatts':0,'minutesRemaining':0,'timeKind':'toEmpty'}
        resume(p)
        reply(p, FLOW, flow)
        reply(p, HISTORY, {'samples':[{'t':10,'pct':0,'w':0,'ac':False},{'t':20,'pct':0,'w':0,'ac':False}]})
        expect(panel.locator('#power-flow-percent')).to_have_text('0%')
        expect(panel.locator('#power-flow-watts')).to_have_text('0.0 W')
        expect(panel.locator('#battery-history-current')).to_have_text('0%')
        expect(panel.get_by_role('status')).to_be_hidden()
        # A late rejection of 6h must not clear the confirmed 48h chart.
        for hours in (6, 48):
            panel.locator(f'.battery-history-range-btn[data-hours="{hours}"]').click()
        assert p.evaluate("qa.calls.filter(c=>c[0]==='getBatteryHistory').slice(-2).map(c=>c[1].hours)") == [6, 48]
        reply(p, HISTORY, {'samples':[{'t':10,'pct':76},{'t':20,'pct':75}]}, index=1)
        reply(p, HISTORY, denied=True)
        expect(panel.locator('#battery-history-current')).to_have_text('75%')
        expect(panel.locator('#battery-history-range')).to_contain_text('48h')
        route(p, 'overview')
        expect(p.locator('#ov-status-power')).to_have_text('Running on battery')
        expect(p.locator('#vm-top-battery-chip')).to_be_visible()
        panel = tab(p, 'battery')
        reply(p, FLOW, {'available':False})
        reply(p, HISTORY, denied=True)
        assert 'no readings' in visible_text(panel) and '0%' not in visible_text(panel), visible_text(panel)
        expect(p.locator('#vm-top-battery-chip')).to_be_hidden()
        route(p, 'overview')
        expect(p.locator('#ov-status-power')).to_have_text('Unavailable')
        panel = tab(p, 'battery')
        flow.update(onAc=True, status='charging', batteryPercent=54, powerWatts=6)
        reply(p, FLOW, flow)
        reply(p, HISTORY, {'samples':[]})
        expect(panel.locator('#power-flow-percent')).to_have_text('54%')
        expect(panel.get_by_role('status')).to_be_hidden()
        route(p, 'overview')
        expect(p.locator('#ov-status-power')).to_have_text('Connected to AC power')
        assert p.evaluate("qa.calls.filter(c=>c[0]==='getBatteryHealth').length") == 1


def battery_zero_health(browser, root):
    with app(browser, root, lang='it') as p:
        panel = tab(p, 'battery')
        reply(p, FLOW, {'available':False})
        reply(p, HISTORY, {'samples':[]})
        assert 'Lettura dei dati' in visible_text(panel), visible_text(panel)
        reply(p, HEALTH, {'available':True,'healthPercent':0,'wearPercent':100,'rating':'poor','designedCapacityMwh':1000,'fullChargedCapacityMwh':0})
        expect(panel.locator('#battery-health-pct')).to_have_text('0%')
        expect(panel.locator('#battery-health-section')).to_be_visible()
        expect(panel.get_by_role('status')).to_be_hidden()


def source_chronology(browser, root):
    with app(browser, root, initial_source={'enabled':True,'powerSourceKnown':True,'pluggedIn':False}) as p:
        source = p.locator('#ov-status-power')
        # No battery panel visit or firmware reply. The existing startup power-source snapshot is sufficient.
        expect(source).to_have_text('Running on battery')
        event = lambda ac: p.evaluate("ac=>qa.post('powerSourcePlanChanged',{enabled:true,powerSourceKnown:ac!==null,pluggedIn:ac===true})", ac)
        event(True)
        expect(source).to_have_text('Connected to AC power')
        event(None)
        expect(source).to_have_text('Unavailable')
        tab(p,'battery')
        reply(p,FLOW,{'available':True,'onAc':False,'status':'discharging','batteryPercent':55})
        route(p,'overview')
        expect(source).to_have_text('Running on battery')
        event(True)
        expect(source).to_have_text('Connected to AC power')
        p.evaluate("qa.post('languageChanged',{language:'it'})")
        expect(source).to_have_text('Collegato alla corrente')  # translation must not replay old DC as a fresh sensor reading
        event(None)
        expect(source).to_have_text('Non disponibile')
        event(False)
        expect(source).to_have_text('Alimentazione a batteria')
        p.evaluate("document.dispatchEvent(new CustomEvent('systeminfoloaded',{detail:{hasBattery:false}}))")
        expect(source).to_have_text('Non disponibile')


def capability(browser, root):
    for battery in (False,None):
        with app(browser, root, battery=battery) as p:
            panel = tab(p, 'hardware')
            if p.evaluate('sensor.pending("getBatteryHealth")'):
                reply(p, HEALTH, {'available':True,'healthPercent':88,'rating':'good'})
            t = p.locator('#vm-tab-monitoring-battery')
            expect(t).to_be_hidden()
            assert t.evaluate('e=>e.tabIndex') == -1
            expect(p.locator('#vm-top-battery-chip')).to_be_hidden()
            expect(p.locator('#battery-data-status')).to_be_hidden()
            assert not p.evaluate("qa.calls.some(c=>['getBatteryPower','getBatteryHistory'].includes(c[0]))")
            p.locator('#vm-tab-monitoring-hardware').press('End')
            expect(p.locator('#vm-tab-monitoring-processes')).to_be_focused()
            route(p, 'overview')
            expect(p.locator('#ov-status-power')).to_have_text('Unavailable')


CASES = {f.__name__: f for f in (process_initial,process_throttled_error,process_rows,battery_transitions,battery_zero_health,capability,source_chronology)}
if __name__ == '__main__':
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument('--root', type=Path, default=HERE.parents[1] / 'src/VoltManager/wwwroot')
    args.add_argument('--chromium')
    args.add_argument('--only', choices=CASES)
    options = args.parse_args()
    with sync_playwright() as pw, pw.chromium.launch(executable_path=options.chromium) as browser:
        print('Chromium', browser.version, flush=True)
        for name, run in CASES.items():
            if not options.only or name == options.only:
                run(browser, options.root.resolve())
                print(name, 'passed', flush=True)

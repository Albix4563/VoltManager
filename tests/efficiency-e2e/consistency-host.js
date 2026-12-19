// Extend the inert WebView2 boundary used by the shipped dashboard scenarios. The real
// Host, renderer, scheduler and router are unchanged. No filesystem, process or OS calls.
(() => {
    const power = window.createQaPowerFixture;
    window.createQaPowerFixture = env => {
        const api = power(env);
        const copy = structuredClone;
        const plans = [{guid:'plan-a',name:'Editing',isActive:true}, {guid:'plan-b',name:'Rendering',isActive:false}];
        const processRows = ['Compiler QA', 'Editor QA', 'Browser QA', 'Renderer QA', 'Terminal QA', 'Watcher QA'].map((name,i) =>
            ({name,pid:2200+i,instances:i?1:3,cpuPercent:[36,17,11,8,2,1][i],ramMb:[2341,1000,812,400,215,70][i]}));
        const apps = [ {id:'one',name:'Example Alpha',source:'Run',path:'C:\\QA\\Example-Alpha.exe',enabled:true,isManaged:true},
                       {id:'two',name:'Sample Beta',source:'Startup',path:'C:\\QA\\Sample-Beta.exe',enabled:false,isManaged:false} ];
        env.settings.appPowerProfiles = {enabled:true,rules:[{id:'p1',name:'Editing Studio',path:'C:\\QA\\Editing Studio.exe',targetPlan:'balanced',enabled:true,keepAwake:false},
            {id:'p2',name:'Render Studio',path:'C:\\QA\\Render Studio.exe',targetPlan:'performance',enabled:true,keepAwake:false}]};
        let count = 6, batteryData = false;
        const gates = [], blocked = new Map(), writes = new Map();
        const stamp = Date.UTC(2026,11,16,10);
        const widgetState = () => ({...env.settings.widgets,monitors:[{key:'primary',displayName:'Display',isPrimary:true}]});
        function parameters({planGuid='plan-a'}) {
            const other = planGuid === 'plan-b';
            const values = {processorMin:other?[31,24]:[17,10], processorMax:[95,75],processorEpp:[40,45],boostMode:[2,1],
                coreParkingMin:[15,21],pcieLinkState:[1,2],diskIdle:[600,1200],wakeTimers:[1,0]};
            const result = {planGuid,processorEppSupported:true,coreParkingSupported:true,diskIdleSupported:true,wakeTimersSupported:true};
            for (const [k,v] of Object.entries(values)) {
                const w = writes.get(planGuid+':'+k);result[k+'Ac']=w?.acValue??v[0];result[k+'Dc']=w?.dcValue??v[1];
            }
            return result;
        }
        const methods = {
            getTopProcesses:() => processRows.slice(0,count),
            listPowerPlans:()=>plans, getPlanParameters:parameters,
            getPlanTimeouts:({planGuid='plan-a'})=>({planGuid,displayTimeoutAc:300,displayTimeoutDc:120,
                sleepTimeoutAc:1800,sleepTimeoutDc:600,displayBrightnessAc:env.battery?70:null,displayBrightnessDc:env.battery?40:null}),
            setPlanParameter:p=>{ writes.set(p.planGuid+':'+p.settingKey,copy(p)); return {success:true}; },
            getBatteryPower:()=>batteryData && env.battery ? {available:true,status:'discharging',powerWatts:-14.8,batteryPercent:67,onAc:false,
                timeKind:'toEmpty',minutesRemaining:138,remainingCapacityMwh:34000,fullChargedCapacityMwh:50760,voltageVolts:13.6,sessionWh:2.4,estimateStable:true} : {available:false},
            getBatteryHealth:()=>batteryData && env.battery ? {available:true,rating:'good',healthPercent:94,wearPercent:6,designedCapacityMwh:54000,fullChargedCapacityMwh:50760} : {available:false},
            getBatteryHistory:()=>({samples:batteryData && env.battery ? [{t:stamp,pct:72,w:-13,ac:false},{t:stamp+60000,pct:71,w:-14.8,ac:false}] : []}),
            getStartupApps:()=>({enabled:apps.filter(x=>x.enabled),disabled:apps.filter(x=>!x.enabled)}),
            setStartupAppEnabled:({id,enabled})=>{apps.find(x=>x.id===id).enabled=enabled;return {success:true};},
            setStartWithWindows:({enabled})=>({success:true,enabled}), setStartMaximized:()=>({success:true}),setCloseToTray:()=>({success:true}),
            setWidgetEnabled:({type,enabled})=>{env.settings.widgets.items.find(i=>i.type===type).enabled=enabled;return widgetState();},
            setWidgetsMaster:({enabled})=>{env.settings.widgets.enabled=enabled;return widgetState();},getWidgetsState:widgetState,
        };
        window.consistencyHost = {
            processCount:n=>{count=n;}, battery:v=>{batteryData=v;},
            next:(method,mode)=>gates.push({method,mode}), held:method=>blocked.has(method),
            release:method=>{const f=blocked.get(method);if(!f)throw Error('No held '+method);blocked.delete(method);f();},
        };
        return {...api,handle(id,method,payload) {
            if (!Object.hasOwn(methods,method)) return api.handle(id,method,payload);
            const at=gates.findIndex(x=>x.method===method), mode=at<0?null:gates.splice(at,1)[0].mode;
            const snap=copy(mode==='deny'?null:methods[method](payload));
            const reply=()=>env.send(mode==='deny'?{id,ok:false,error:'QA_DENIED_'+method,code:'qa_denied'}:{id,ok:true,result:snap});
            if (mode==='hold') blocked.set(method,reply); else queueMicrotask(reply);
            return true;
        }};
    };
})();

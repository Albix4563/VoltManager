// Installs the native side of the WebView2 JSON-RPC boundary, never the application's Host or router.
// Loaded before the real app scripts by Playwright. No operating-system operations are performed.
({ battery, lang, animation }) => {
    const kinds = ['clock','calendar','usage','power','plans','launcher','apps','actions','brightness','processes','memory'];
    const appearance = { material: 'solid', tint: 'theme', gradient: 'vertical', intensity: 60 };
    const settings = { language: lang, themeColor: 'blue', font: 'inter', animationLevel: animation,
        rules: [], masterAutomationEnabled: true, welcomeCompleted: true, tourCompleted: true,
        autoUpdates: { enabled: false, updateChannel: 'stable' },
        widgets: { enabled: true, appearance, items: kinds.map(type => ({ type, enabled: true, size: 'medium' })) } };
    const info = { hasBattery: battery, cpuName: 'Fixture CPU', gpuName: 'Fixture GPU', appVersion:'1.0.516',
        ramTotalGb: 32, logicalCores: 8 };
    let used = 12, readings = 0, frames = 0, ticks = 0, scans = 0, statusScans = 0;
    let statusTimerTicks = 0, statusScansAtTick = 0;
    const checkpoints = [], calls = [], listeners = [], pending = [], intervals = new Map(), csp = [];
    let defer = false;
    const send = msg => listeners.forEach(fn => fn({ data: msg }));
    const answer = (id, result) => send({ id, result, ok: true });
    const post = (event, data) => send({ event, data });
    const profile = visible => post('resourceProfileChanged', { profile: 'full', uiVisible: visible,
        uiActive: visible, reducedEffects: !visible, allowProcessPolling: visible,
        metricsIntervalMs: visible ? 1000 : 0, processPollingIntervalMs: visible ? 3000 : 0 });
    const memory = () => ({ inUseGb: used, freeGb: 28 - used, standbyGb: 4, totalGb: 32,
        inUsePct: used * 100 / 32, standbyPct: 12.5 });
    const widgets = () => ({ ...settings.widgets, monitors:[{key:'primary',displayName:'Display',isPrimary:true}] });
    function result(m, p) {
        switch (m) {
            case 'getLanguage': return { language: lang, locale: lang };
            case 'getSettings': return { settings: structuredClone(settings), startWithWindows:false, resolvedLanguage:lang };
            case 'getSystemInfo': return info;
            case 'getWidgetsState': return widgets();
            case 'setWidgetAppearance': settings.widgets.appearance = p; return widgets();
            case 'getMemoryStatus': readings++; return memory();
            case 'getBatteryPower': return { available:battery, status:'discharging', batteryPercent:69, onAc:false };
            case 'getBatteryHealth': return { available:battery, healthPercent:98 };
            case 'getBatteryHistory': return { samples:[] };
            case 'getDisplayBrightness': return { supported:battery, percent:42 };
            case 'getEnergySuggestions': return { suggestions:[] };
            case 'getActivePlan': return { name:'Balanced', planId:'balanced', plan:'balanced' };
            case 'getActivePlanReason': return { source:'manual', detail:'QA plan' };
            case 'checkDefaultPlans': return { allPresent:true, missing:[] };
            case 'getPlanHistory': return { entries:[], revision:1 };
            case 'listPowerPlans': case 'getInstalledSoftware': case 'getLaunchers':
            case 'getStartupApps': case 'getGameProfiles': return [];
            case 'getTopProcesses': return [{ name:'Fixture process', cpuPercent:12, ramMb:96, instances:1 }];
            case 'getStorageDrives': return [{root:'C:/',label:'Fixture',format:'NTFS',totalBytes:1073741824,
                usedBytes:536870912,freeBytes:536870912,usedPercent:50}];
            case 'getStorageAnalysis': return { entries:[{name:'Test folder',bytes:4096}], skippedCount:0, partial:false };
            case 'getGamingMode': case 'getKeepAwakeState': case 'getAppPowerProfileStatus':
            case 'getScheduledPowerAction': return { enabled:false, active:false };
            case 'setManualOverride': return { success:true, active:true, plan:p.plan };
            case 'setWidgetTopmost': return { topmost:p.topmost };
            default: return {};
        }
    }
    const interval = window.setInterval.bind(window), cancel = window.clearInterval.bind(window);
    window.setInterval = (fn, ms, ...args) => {
        const statusTimer = location.pathname === '/index.html' && new Error().stack.includes('/js/ui-reorganization.status.js');
        const id = interval((...args) => {
            ++ticks;
            if (statusTimer) {
                ++statusTimerTicks;
                statusScansAtTick = statusScans;
            }
            return fn(...args);
        }, ms, ...args);
        intervals.set(id, ms); return id;
    };
    window.clearInterval = id => { intervals.delete(id); return cancel(id); };
    const raf = window.requestAnimationFrame.bind(window);
    window.requestAnimationFrame = fn => raf(ts => { ++frames; fn(ts); });
    const query = Document.prototype.querySelectorAll;
    Document.prototype.querySelectorAll = function(selector) {
        if (selector === '#plan-control [data-plan]' || selector.includes('[data-vm-action]')) {
            scans++;
            if (new Error().stack.includes('/js/ui-reorganization.status.js')) statusScans++;
        }
        return query.call(this, selector);
    };
    document.addEventListener('securitypolicyviolation', e => csp.push(e.violatedDirective + ' ' + e.blockedURI));
    localStorage.setItem('volt_lang', lang);
    const powerFixture = window.createQaPowerFixture?.({settings, send, post, battery});
    window.chrome = window.chrome || {};
    window.chrome.webview = { addEventListener(type, fn) { if (type === 'message') listeners.push(fn); },
        postMessage(message) {
            if (typeof message === 'string' && message.startsWith('volt:dashboard-route:')) {
                checkpoints.push(message.slice('volt:dashboard-route:'.length));
                return;
            }
            let {id,method,payload} = message;
            // WebView2 serializes by value; later UI changes cannot mutate a recorded request.
            payload = structuredClone(payload || {});
            calls.push([method,payload]);
            if (powerFixture?.handle(id, method, payload)) return;
            const value = result(method, payload || {});
            if (method === 'getMemoryStatus' && defer) pending.push(() => answer(id,value));
            else queueMicrotask(() => answer(id,value));
        } };
    window.qa = { calls, checkpoints, csp, profile, post, power: powerFixture,
        metric(v) { post('metrics',{cpu:v, gpu:v+2, ramPct:42, disk:8, ramUsedGb:13.4, ramTotalGb:32,
            cpuClock:3600, gpuAvailable:true, diskAvailable:true, ramClock:3200}); },
        setUsed(v) { used = v; }, hold(value) { defer = value; }, release() { pending.splice(0).forEach(f=>f()); },
        counts: () => ({ frames, ticks, scans, statusScans, statusTimerTicks, statusScansAtTick, readings,
            intervals:[...intervals.values()].sort((a,b)=>a-b) }),
        // Independent signals: the real host can hide its UI before document.hidden changes.
        visibility(hidden) { Object.defineProperty(document,'hidden',{ configurable:true, get:()=>hidden });
            document.dispatchEvent(new Event('visibilitychange')); }
    };
}

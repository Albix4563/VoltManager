// Sampling uses the original browser RAF, not the app-instrumented RAF. Read the
// rendered geometry/opacity on each displayed frame: durations alone prove nothing.
(() => {
    const frame = requestAnimationFrame.bind(window);
    const indicator = () => document.getElementById('nav-indicator');
    const activeRoutes = () => [...document.querySelectorAll('.vm-reorg-view:not(.hidden)')];
    let rec, armed, done = false;
    function heading() { return activeRoutes()[0]?.querySelector('.vm-view-heading > .vm-ui-group'); }
    function effectType(a) {
        const t=a.effect?.target;
        if (!t) return null;
        if (t===indicator()) return 'marker';
        if (t.matches('.vm-view-heading > .vm-ui-group')) return 'heading';
        if (t.matches('.vm-reorg-view')) return 'view';
        if (t.matches('#main-content,#app-main')) return 'main';
        if (t.matches('#view-overview')) return 'dashboard';
        return null;
    }
    const active = () => document.getAnimations().filter(a=>a.playState==='running'&&effectType(a)).map(effectType);
    const continuous = () => document.getAnimations().filter(a=>a.playState==='running'&&a.effect?.getTiming().iterations===Infinity)
        .map(a=>[a.animationName||a.id||'script',a.effect.target?.id||a.effect.target?.className||'']).sort();
    function sample() {
        const e=heading(),cs=e&&getComputedStyle(e),m=cs?.transform;
        return [performance.now(),indicator().getBoundingClientRect().top,cs ? +cs.opacity : 1,
            m && m!=='none' ? new DOMMatrixReadOnly(m).m42 : 0];
    }
    window.addEventListener('click',e=>{
        if (!armed || !e.target.closest('#nav-list [data-view]')) return;
        const cfg=armed;armed=null;
        // Native router consumes the capture event; sample after its synchronous commit.
        frame(()=>{
            rec.routeNow=activeRoutes()[0]?.dataset.vmView===cfg.view;
            rec.focusedNow=document.activeElement?.dataset.view===cfg.view;
            rec.oneRoute=activeRoutes().length===1;
            const start=performance.now();
            function collect() {
                rec.frames.push(sample());active().forEach(t=>rec.effectTargets.add(t));
                if (cfg.mode==='hideAfterStart'&&!rec.hid&&rec.frames.length>=2) {
                    rec.beforeHide=active().length;rec.hid=true;qa.visibility(true);
                } else if (rec.hid && rec.afterHide==null && rec.frames.length>=4) rec.afterHide=active().length;
                if (performance.now()-start<325 || rec.frames.length<4) frame(collect);else done=true;
            }
            collect();
        });
    },true);
    window.qaProbe = {
        active, continuous, settle:()=>new Promise(ok=>frame(()=>frame(ok))),
        arm(cfg) { armed=cfg;done=false;rec={before:sample(),frames:[],effectTargets:new Set()}; },
        get done() { return done; },
        result() {
            const last=rec.frames.at(-1),start=rec.before[1],end=last[1];
            const markerIntermediate=rec.frames.some(x=>x[1]>Math.min(start,end)+0.6 && x[1]<Math.max(start,end)-0.6);
            const headingIntermediate=rec.frames.some(x=>x[2]>rec.frames[0][2]+0.005 && x[2]<last[2]-0.005 ||
                Math.abs(x[3]-last[3])>0.08 && Math.abs(x[3]-rec.frames[0][3])>0.08);
            return {...rec, effectTargets:[...rec.effectTargets], markerIntermediate,headingIntermediate,
                frames:rec.frames.map(x=>x.map(n=>+n.toFixed(3)))};
        }
    };
})();

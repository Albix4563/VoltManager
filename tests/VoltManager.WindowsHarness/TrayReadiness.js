// Test assembly resource, installed only in the harness's owned document. Never shipped as an app asset.
window.__voltTrayEvidence ??= (() => {
    const owned = path => location.origin === 'https://app.local' && location.pathname === path && !document.hidden;
    const frames = () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    const read = method => Host.call(method, {}, {timeoutMs:8000});
    let prepared = false, input = null;

    async function prepare() {
        if (prepared) return 'ready';
        const settings = window.__voltSettings?.get();
        if (!owned('/index.html') || !window.Host?.available || settings?.welcomeCompleted !== true ||
            settings.tourCompleted !== true || !(window.VoltSetup?.ready instanceof Promise)) return 'bootstrap incomplete';
        // Never install, associate, dismiss or delete a plan on the runner. Wait for the app's original check,
        // not just for a second RPC: an unresolved startup request initially leaves the overlay hidden.
        const defaults = await read('checkDefaultPlans');
        if (defaults?.allPresent !== true || !Array.isArray(defaults.missing) || defaults.missing.length)
            return 'default power plans missing or unconfirmed; setup required';
        await VoltSetup.ready;
        if ((await read('findExtraPlans'))?.shouldPrompt !== false) return 'extra-plan prompt pending or unconfirmed';
        prepared = true;
        return 'ready';
    }

    function nav(route) {
        if (!owned('/index.html') || !['overview','monitoring','monitoring/hardware','automations/scheduled'].includes(route)) return null;
        const page = route.split('/')[0];
        return document.querySelector(`#nav-list a.nav-item[data-view="${page}"][href="#${page}"]`);
    }
    function visible(el) {
        return !!el && !el.closest('[hidden],[inert],[aria-hidden="true"],[aria-disabled="true"]') &&
            el.checkVisibility({checkOpacity:true,checkVisibilityCSS:true});
    }
    function point(el) {
        if (!visible(el)) return null;
        // Use the center of the visible intersection in CSS viewport pixels (including on scaled displays).
        const r = el.getBoundingClientRect(), l = Math.max(0,r.left), t = Math.max(0,r.top);
        const w = Math.min(innerWidth,r.right)-l, h = Math.min(innerHeight,r.bottom)-t;
        if (w <= 0 || h <= 0) return null;
        const x = l+w/2, y = t+h/2;
        return el.contains(document.elementFromPoint(x,y)) ? {x,y} : null;
    }
    // Independent read at the first visible viewport: do not wait for, fetch, click or repair the route.
    function firstHit(route) {
        const link = nav(route);
        if (!point(link) || !link.classList.contains('text-secondary-container')) return false;
        const [page,tab] = route.split('/');
        const section = document.querySelector(`.vm-reorg-view[data-vm-view="${page}"][aria-hidden="false"]`);
        if (!point(section)) return false;
        if (page === 'overview') return true;
        const active = section.querySelector('[role=tab][aria-selected="true"]');
        const panel = document.getElementById(active?.getAttribute('aria-controls'));
        if (!point(active) || (tab && active.id !== `vm-tab-${page}-${tab}`) || !point(panel) ||
            !section.contains(panel) || panel.getAttribute('aria-labelledby') !== active.id) return false;
        // Observe the idle editor's enabled state (never touch it), not just an empty scheduler panel.
        return tab !== 'scheduled' || panel.querySelector('#schedule-panel #btn-schedule-action')?.disabled === false;
    }
    const routeReady = route => prepared && firstHit(route);

    // Read only AFTER the passive screen verdict. These are geometric predictions, not proof of paint:
    // the external OS capture must find the real blue selection bar and the ink at both ends of this H2.
    function landmarks(route) {
        if (!routeReady(route) || !['overview','monitoring/hardware'].includes(route)) return null;
        const row = nav(route).getBoundingClientRect();
        const title = document.querySelector(`.vm-reorg-view[data-vm-view="${route.split('/')[0]}"][aria-hidden="false"] .vm-view-title`);
        if (!point(title) || !title.textContent.trim()) return null;
        const text = document.createRange();
        text.selectNodeContents(title);
        const ink = text.getBoundingClientRect();
        if (ink.width < 22 || ink.left < 0 || ink.right > innerWidth || ink.top < 0 || ink.bottom > innerHeight) return null;
        return {rowTop:row.top, rowBottom:row.bottom, titleLeft:ink.left, titleRight:ink.right};
    }


    // If layout changes between hit-test and dispatch, do not let an accidental press activate another control.
    function arm(route,keyboard=false) {
        if (!prepared || input) return null;
        const link = nav(route), p = point(link);
        if (!p) return null;
        if (keyboard) {
            link.focus({preventScroll:true});
            if (document.activeElement !== link) return null;
        }
        const gate = input = {abort:new AbortController(), down:false, up:false, click:null, rejected:false};
        function guard(event) {
            const onTarget = keyboard
                ? (event.type === 'click' || event.key === 'Enter') && document.activeElement === link && !!point(link)
                : link.contains(document.elementFromPoint(event.clientX,event.clientY));
            if (gate.rejected || !event.isTrusted || !link.contains(event.target) || !onTarget) {
                gate.rejected = true;
                event.preventDefault(); event.stopImmediatePropagation();
            } else if (event.type === (keyboard ? 'keydown' : 'mousedown')) gate.down = true;
            else if (event.type === (keyboard ? 'keyup' : 'mouseup')) gate.up = true;
            else if (event.type === 'click') gate.click = event;
        }
        for (const type of keyboard ? ['keydown','keypress','keyup','click'] : ['pointerdown','mousedown','pointerup','mouseup','click'])
            window.addEventListener(type,guard,{capture:true,passive:false,signal:gate.abort.signal});
        return p;
    }
    function finish() {
        const gate = input; input = null;
        gate?.abort.abort();
        // The dashboard router cancels the link default even on its current route. Unhandled clicks don't qualify.
        return !!(gate && !gate.rejected && gate.down && gate.up && gate.click?.defaultPrevented);
    }
    async function committed(route) {
        if (!routeReady(route)) return false;
        const state = await read('getKeepAwakeState');
        await frames();
        return typeof state?.enabled === 'boolean' && typeof state.applied === 'boolean' && routeReady(route);
    }

    // Installed before WM_CLOSE, observed only after the passive screen verdict. These listeners
    // have no timers and send no messages. An in-flight metric sampled before hiding is not a leak.
    let resident = null;
    function armResident(token) {
        if (!owned('/index.html') || !window.Host || !token) return false;
        if (!resident) {
            document.addEventListener('visibilitychange', () => {
                if (document.hidden) resident.hiddenSince = Date.now();
            });
            Host.on('metrics', m => {
                if (!Number.isFinite(m?.cpu) || !Number.isFinite(m?.ramPct)) return;
                const sampled = Date.parse(m.timestampUtc);
                if (Number.isFinite(sampled) && resident.samples.at(-1) !== sampled) {
                    if (resident.samples.length < 128) resident.samples.push(sampled);
                    else resident.overflow = true;
                }
                if (document.hidden) {
                    if (resident.hiddenSince && sampled > resident.hiddenSince + 750) resident.hiddenWork = true;
                } else if (Number.isFinite(sampled)) resident.sampled = sampled;
            });
            Host.on('automationStateChanged', data => {
                if (typeof data?.masterEnabled === 'boolean') resident.stateAt = Date.now();
            });
        }
        resident = {token, sampled: 0, stateAt: 0, hiddenSince: 0, hiddenWork: false, samples: [], overflow: false};
        return true;
    }
    function residentReady(token, openedAt, quietFrom = 0, latestBeforeOpen = 0) {
        return owned('/index.html') && resident?.token === token && resident.hiddenWork === false &&
            resident.sampled >= openedAt && resident.stateAt >= openedAt && !resident.overflow &&
            !resident.samples.some(t => t > quietFrom && t < latestBeforeOpen);
    }

    async function widgetFrame(token) {
        if (!owned('/widgets.html') || window.__voltTrayDocument !== token) return false;
        const cpu = document.querySelector('[data-widget-type=usage] #usage-cpu');
        const ram = document.querySelector('[data-widget-type=usage] #usage-ram');
        if (!point(cpu) || !point(ram)) return false;
        // These are the disposable widget's own labels. An identical cached percentage cannot satisfy the probe.
        cpu.textContent = ram.textContent = '[?]';
        const pct = n => Number.isFinite(n) ? Math.round(Math.max(0, Math.min(100,n))) + '%' : null;
        let off, expectedCpu, expectedRam;
        const matches = () => cpu.textContent === expectedCpu && ram.textContent === expectedRam;
        try {
            const fresh = await new Promise(resolve => { off = Host.on('metrics', m => {
                expectedCpu = pct(m.cpu); expectedRam = pct(m.ramPct);
                resolve(matches());
            }); });
            if (!fresh) return false;
            await frames();
            return owned('/widgets.html') && window.__voltTrayDocument === token && cpu.isConnected && ram.isConnected &&
                !!point(cpu) && !!point(ram) && matches();
        } finally { off?.(); }
    }
    return {prepare, firstHit, routeReady, landmarks, arm, armKeyboard:route=>!!arm(route,true), finish, committed, widgetFrame, armResident, residentReady};
})();

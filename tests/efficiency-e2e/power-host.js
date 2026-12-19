// Native boundary for the targeted interaction tests. No process access, timers that
// execute scheduled actions, external URLs, or real power commands. The app supplies
// every request; snapshots and delayed replies model the WebView2 serialization boundary.
window.createQaPowerFixture = function ({ settings, send, post, battery }) {
    const copy = structuredClone, stamp = () => new Date().toISOString();
    const steps = new Map(), pending = new Map(), files = [];
    let queuedEvents = null;
    const awake = { enabled: false, applied: false, automationRequested: false, autoDisableOnBattery: true,
        maxMinutes: 0, remainingSeconds: null, lastChangedUtc: null, lastAutoDisableReason: null, message: 'inactive' };
    const idle = { enabled: false, active: false, idleSeconds: 0, idleMinutes: 10, onlyOnBattery: true,
        onBattery: false, inputAvailable: true, savedPlan: null, targetPlan: 'powerSaver', message: 'disabled' };
    const heavy = { enabled: true, active: false, planSwitchActive: false, workloadActive: false,
        protectedWorkloadActive: false, explicitPriorityActive: false, gameActive: false, targetPlan: 'performance',
        detectedCount: 0, activeProcesses: [], lastScanUtc: stamp() };
    const gaming = { active: false, plan: null, override: null };
    const schedule = { enabled: false, expired: false, mode: 'daily', action: 'shutdown',
        dailyTime: null, executeAtUtc: null, delayMinutes: null, remainingSeconds: 0 };
    settings.keepAwake = { enabled: false, autoDisableOnBattery: true, maxMinutes: 0, lastChangedUtc: null };
    settings.idlePowerGuard = { enabled: false, idleMinutes: 10, onlyOnBattery: true, targetPlan: 'powerSaver' };
    settings.cpuAutomation = { sampleIntervalSeconds: 4 };
    settings.heavyAppDetection = { enabled: true, targetPlan: 'performance', useWindowsGpuPreferences: true,
        useGameInstallHeuristics: true, useResourceHeuristics: true, minWorkingSetMb: 1536,
        alwaysGamePaths: [], priorityApplicationPaths: [], neverGamePaths: [] };
    const states = { awake, idle, heavy, gaming, schedule };
    const events = { awake: 'keepAwakeChanged', idle: 'idlePowerGuardChanged', heavy: 'heavyAppActivityChanged',
        gaming: 'gamingModeChanged', schedule: 'scheduledPowerActionChanged' };
    function update(key, delta) {
        const s = Object.assign(states[key], copy(delta));
        if (key === 'awake') for (const k of Object.keys(settings.keepAwake)) settings.keepAwake[k] = s[k];
        if (key === 'idle') for (const k of Object.keys(settings.idlePowerGuard)) settings.idlePowerGuard[k] = s[k];
        if (queuedEvents) queuedEvents.push([events[key], copy(s)]);
        else post(events[key], copy(s));
        return copy(s);
    }
    function powerAction(p, allowed) {
        if (!allowed.includes(p.action)) throw Error('Unsupported power action: ' + p.action);
    }
    const methods = {
        getBatteryPower: () => ({available:battery, status:battery ? 'charging' : 'unknown', batteryPercent:battery ? 69 : null, onAc:true}),
        getKeepAwakeState: () => awake,
        setKeepAwake: p => update('awake', { enabled: p.enabled, applied: p.enabled || awake.automationRequested,
            lastChangedUtc: stamp(), message: p.enabled || awake.automationRequested ? 'active' : 'inactive' }),
        setKeepAwakeSafety: p => update('awake', { autoDisableOnBattery: p.autoDisableOnBattery ?? awake.autoDisableOnBattery, maxMinutes: p.maxMinutes ?? awake.maxMinutes }),
        getIdlePowerGuardState: () => idle,
        setIdlePowerGuardEnabled: p => update('idle', { enabled: p.enabled, active: false, message: p.enabled ? 'waiting' : 'disabled' }),
        setIdlePowerGuardSettings: p => update('idle', p),
        getGamingMode: () => gaming,
        setGamingMode: p => ({ success: true, state: update('gaming', { active: p.enabled,
            plan: p.enabled ? 'performance' : null, override: p.enabled ? { plan: 'performance' } : null }) }),
        getHeavyAppStatus: () => heavy,
        refreshHeavyAppDetection: () => update('heavy', { enabled: settings.heavyAppDetection.enabled, lastScanUtc: stamp() }),
        pickAppPowerProfileExecutable: () => ({ path: files.shift() || null }),
        getScheduledPowerAction: () => schedule,
        schedulePowerAction(p) {
            powerAction(p, ['shutdown', 'restart', 'sleep']);
            if (p.mode === 'daily' && /^([01]\d|2[0-3]):[0-5]\d$/.test(p.time)) return update('schedule', {
                enabled: true, mode: 'daily', action: p.action, dailyTime: p.time,
                delayMinutes: null, executeAtUtc: null, remainingSeconds: 0 });
            if (p.mode === 'relative' && Number.isInteger(p.delayMinutes) && p.delayMinutes >= 1 && p.delayMinutes <= 10080)
                return update('schedule', { enabled: true, mode: 'relative', action: p.action, dailyTime: null,
                    delayMinutes: p.delayMinutes, executeAtUtc: new Date(Date.now() + p.delayMinutes * 60000).toISOString(),
                    remainingSeconds: p.delayMinutes * 60 });
            throw Error('Invalid timer');
        },
        cancelScheduledPowerAction: () => update('schedule', { enabled: false, mode: 'daily', dailyTime: null,
            delayMinutes: null, executeAtUtc: null, remainingSeconds: 0 }),
        executePowerAction(p) { powerAction(p, ['shutdown', 'restart']); return {success:true}; },
        saveSettings(p) {
            // SettingsRpcHandler.PreserveRuntimeOwnedSettings protects these two fields, not KeepAwake.
            const { widgets, autoShutdown } = settings;
            Object.assign(settings, copy(p), { widgets, autoShutdown });
            Object.assign(awake, settings.keepAwake); Object.assign(idle, settings.idlePowerGuard);
            heavy.enabled = settings.heavyAppDetection.enabled;
            return { success: true };
        },
        setLanguage(p) { settings.language = p.language; return {success: true, language: p.language, locale: p.language}; },
    };
    function respond(id, fn) {
        try { send({ id, ok: true, result: copy(fn()) }); }
        catch (err) { send({ id, ok: false, error: err.message, code: 'qa_fault' }); }
    }
    return {
        update, state: key => copy(key === 'settings' ? settings : states[key]),
        pick: path => files.push(path),
        // A held reply is an old *snapshot*; a blocked/denied operation never mutates the host.
        next(method, action) {
            if (!steps.has(method)) steps.set(method, []);
            steps.get(method).push(action);
        },
        pending: method => pending.has(method),
        release(method) { if (!pending.has(method)) throw Error('No held ' + method); pending.get(method)(); pending.delete(method); },
        handle(id, method, payload) {
            if (!Object.hasOwn(methods, method)) return false;
            const action = steps.get(method)?.shift();
            const run = () => methods[method](payload);
            if (action === 'old-read' && !method.startsWith('get')) throw Error('Only reads can take an old snapshot');
            if (action === 'late-echo') {
                // Native mutation has committed but neither its event nor reply reached the UI yet.
                const events = queuedEvents = [];
                let snapshot;
                try { snapshot = copy(run()); } finally { queuedEvents = null; }
                pending.set(method, () => {
                    events.forEach(([name, data]) => post(name, data));
                    respond(id, () => snapshot);
                });
            } else if (action === 'old-read') {
                const snapshot = copy(run()); pending.set(method, () => respond(id, () => snapshot));
            } else if (action === 'deny') {
                pending.set(method, () => respond(id, () => { throw Error('QA_DENIED_' + method); }));
            } else if (action === 'hold') pending.set(method, () => respond(id, run));
            else queueMicrotask(() => respond(id, run));
            return true;
        }
    };
};

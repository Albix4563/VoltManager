/**
 * JSON-RPC bridge over WebView2 postMessage.
 * Host.call(method, payload) -> Promise
 * Host.on(eventName, handler) for C#-pushed events.
 */
import { getResourceProfile } from './state.js';
import { publish } from './host-globals.js';
import { I18n } from '../i18n/index.js';

const DEFAULT_RPC_TIMEOUT_MS = 120000;
const DEGRADED_TIMEOUT_THRESHOLD = 3;
const PROBE_TIMEOUT_MS = 2000;
const PROBE_DELAYS_MS = [1000, 2000, 5000, 10000];
const ERROR_FORWARD_LIMIT = 20;
const ERROR_FORWARD_WINDOW_MS = 60000;

const nativeErrorKeys = new Map([
    ['operationFailed', 'rpc_operationFailed'],
    ['operationTimedOut', 'rpc_operationTimedOut'],
    ['invalidRequest', 'rpc_invalidRequest'],
    ['unknownRequest', 'rpc_unknownRequest'],
    ['updateMissingUrl', 'rpc_updateMissingUrl'],
    ['updateOfferExpired', 'rpc_updateOfferExpired'],
    ['updateBusy', 'rpc_updateBusy'],
    ['missingUpdateVersion', 'rpc_missingUpdateVersion'],
    ['invalidLanguage', 'rpc_invalidLanguage'],
    ['invalidSettings', 'rpc_invalidSettings'],
    ['invalidBackupFile', 'rpc_invalidBackupFile'],
    ['importBackupNotSaved', 'rpc_importBackupNotSaved'],
    ['invalidPowerAction', 'rpc_invalidPowerAction'],
    ['invalidPowerTime', 'rpc_invalidPowerTime'],
    ['invalidScheduleMode', 'rpc_invalidScheduleMode'],
]);
const transportErrorKeys = new Map([
    ['timeout', 'rpc_timeout'], ['bridge_degraded', 'rpc_bridgeDegraded'],
    ['bridge_unavailable', 'rpc_bridgeUnavailable'], ['bridge_disconnected', 'rpc_bridgeDisconnected'],
]);

export function publicErrorText(error, fallback) {
    const code = error?.code;
    const key = nativeErrorKeys.get(code) ?? transportErrorKeys.get(code);
    if (key && code !== 'operationFailed') {
        const message = I18n?.t(key);
        if (message && message !== key) return message;
    }
    const message = I18n?.t('rpc_operationFailed');
    return fallback || (message && message !== 'rpc_operationFailed' ? message : 'The operation could not be completed. Try again.');
}

function bridgeError(code) {
    return Object.assign(new Error(publicErrorText({ code })), { code });
}

export let Host = null;

export function installBridge() {
    const pending = new Map();
    const listeners = new Map();

    const hasWebView = !!(window.chrome && window.chrome.webview);
    const sessionId = createSessionId();
    let nextId = 1;
    let consecutiveTimeouts = 0;
    let health = hasWebView ? 'healthy' : 'preview';
    let outage = null; // Owns both the backoff timer and any in-flight probe for this episode.

    let errorWindowStartedAt = 0;
    let errorForwarded = 0;
    let errorSummaryForwarded = false;

    // getTopProcesses is display-only elastic work. Keep its latest result so a
    // dashboard timer cannot force native process enumeration more often than the
    // host resource policy permits. Safety RPCs never pass this gate.
    let topProcessesCache = [];
    let topProcessesLastCallAt = 0;
    let topProcessesInFlight = null;

    function createSessionId() {
        try {
            if (window.crypto && typeof window.crypto.randomUUID === 'function')
                return window.crypto.randomUUID();
            if (window.crypto && typeof window.crypto.getRandomValues === 'function') {
                const values = new Uint32Array(4);
                window.crypto.getRandomValues(values);
                return Array.from(values, value => value.toString(16).padStart(8, '0')).join('');
            }
        } catch (_) {}
        return Date.now().toString(36) + '-' + Math.random().toString(36).slice(2);
    }

    function emit(name, data) {
        const handlers = listeners.get(name) || [];
        handlers.forEach(handler => {
            try { handler(data); } catch (err) { console.error(err); }
        });
        try { document.dispatchEvent(new CustomEvent(name, { detail: data })); } catch (_) {}
    }

    function emitReconnected() {
        const detail = { sessionId };
        emit('bridge:reconnected', detail);
        try { window.dispatchEvent(new CustomEvent('bridge:reconnected', { detail })); } catch (_) {}
        rawCall('bridge.requestFreshState', {}, 5000, { trackLiveness: false }).catch(() => {});
    }

    function setHealth(next) {
        if (health === next) return;
        health = next;
        emit('bridge:healthChanged', next);
    }

    function markHealthy() {
        consecutiveTimeouts = 0;
        const recovered = outage;
        outage = null;
        if (recovered) {
            clearTimeout(recovered.timer);
            // Another live reply proved connectivity. Retire only our own ping;
            // pending user actions, including open native pickers, keep their IDs.
            const probe = pending.get(recovered.id);
            if (probe) {
                pending.delete(recovered.id);
                clearTimeout(probe.timeout);
                probe.resolve();
            }
        }
        setHealth('healthy');
        if (recovered && !outage) emitReconnected();
    }

    function scheduleProbe(owner) {
        const delay = PROBE_DELAYS_MS[Math.min(owner.attempt++, PROBE_DELAYS_MS.length - 1)];
        owner.timer = setTimeout(() => {
            if (outage !== owner) return;
            rawCall('bridge.ping', {}, PROBE_TIMEOUT_MS, { probe: owner, trackLiveness: false })
                .catch(() => { if (outage === owner) scheduleProbe(owner); });
        }, delay);
    }

    function noteOutage(state) {
        if (!outage) {
            outage = { attempt: 0, timer: null, id: null };
            scheduleProbe(outage);
        }
        setHealth(state);
    }

    function noteTimeout() {
        if (outage) return;
        if (++consecutiveTimeouts < DEGRADED_TIMEOUT_THRESHOLD) setHealth('unresponsive');
        else noteOutage('degraded');
    }

    function shouldFailFast(method, options) {
        if (!outage || method === 'bridge.ping') return false;
        return method === 'getTopProcesses' || !!(options && options.background === true);
    }

    function degradedError() {
        return bridgeError('bridge_degraded');
    }

    if (hasWebView) {
        window.chrome.webview.addEventListener('message', (e) => {
            const msg = e.data;
            if (!msg || typeof msg !== 'object') return;
            if (msg.event) {
                // These are renderer observations, never native push events.
                if (msg.event === 'bridge:healthChanged' || msg.event === 'bridge:reconnected') return;
                emit(msg.event, msg.data);
                return;
            }
            if (typeof msg.ok !== 'boolean' || !pending.has(msg.id)) return;

            const entry = pending.get(msg.id);
            pending.delete(msg.id);
            clearTimeout(entry.timeout);
            if (entry.trackLiveness || (entry.probe && entry.probe === outage)) markHealthy();
            if (msg.ok) entry.resolve(msg.result);
            else entry.reject(bridgeError(nativeErrorKeys.has(msg.code) ? msg.code : 'operationFailed'));
        });
    }

    function rawCall(method, payload, timeoutMs, meta) {
        if (!hasWebView)
            return Promise.reject(bridgeError('bridge_unavailable'));

        const metadata = meta || {};
        return new Promise((resolve, reject) => {
            const id = 'rpc-' + sessionId + '-' + (nextId++);
            // La conferma nativa può restare aperta: zero attende la risposta senza scadenza.
            const timeout = timeoutMs === 0 ? null : setTimeout(() => {
                if (!pending.has(id)) return;
                pending.delete(id);
                if (metadata.trackLiveness !== false) noteTimeout();
                reject(bridgeError('timeout'));
            }, timeoutMs > 0 ? timeoutMs : DEFAULT_RPC_TIMEOUT_MS);
            if (metadata.probe) metadata.probe.id = id;
            pending.set(id, { resolve, reject, timeout, trackLiveness: metadata.trackLiveness !== false, probe: metadata.probe });
            try {
                window.chrome.webview.postMessage({ id, method, payload: payload || {} });
            } catch {
                pending.delete(id);
                clearTimeout(timeout);
                if (metadata.trackLiveness !== false) noteOutage('disconnected');
                reject(bridgeError('bridge_disconnected'));
            }
        });
    }

    function topProcessPolicy() {
        const state = getResourceProfile();
        if (!state) return { allowed: true, intervalMs: 0 };
        if (state.allowProcessPolling === false) return { allowed: false, intervalMs: 0 };
        const intervalMs = Number(state.processPollingIntervalMs);
        return {
            allowed: true,
            intervalMs: Number.isFinite(intervalMs) && intervalMs > 0 ? intervalMs : 0,
        };
    }

    function callTopProcesses(payload, options) {
        const policy = topProcessPolicy();
        if (!policy.allowed) return Promise.resolve(topProcessesCache);
        if (shouldFailFast('getTopProcesses', options))
            return Promise.reject(degradedError());

        const now = Date.now();
        if (topProcessesInFlight) return topProcessesInFlight;
        if (policy.intervalMs > 0 && topProcessesLastCallAt > 0 &&
            now - topProcessesLastCallAt < policy.intervalMs) {
            return Promise.resolve(topProcessesCache);
        }

        topProcessesLastCallAt = now;
        topProcessesInFlight = rawCall('getTopProcesses', payload, options && options.timeoutMs)
            .then(result => {
                if (Array.isArray(result)) topProcessesCache = result;
                return result;
            })
            .finally(() => { topProcessesInFlight = null; });
        return topProcessesInFlight;
    }

    const host = {
        available: hasWebView,
        get health() { return health; },
        call(method, payload, options) {
            if (method === 'getTopProcesses') return callTopProcesses(payload, options);
            if (shouldFailFast(method, options)) return Promise.reject(degradedError());
            return rawCall(method, payload, options && options.timeoutMs);
        },
        on(eventName, handler) {
            if (!listeners.has(eventName)) listeners.set(eventName, []);
            const handlers = listeners.get(eventName);
            handlers.push(handler);
            return () => {
                const current = listeners.get(eventName);
                if (!current) return;
                const index = current.indexOf(handler);
                if (index >= 0) current.splice(index, 1);
                if (!current.length) listeners.delete(eventName);
            };
        },
        /**
         * Surfaces a user-initiated host failure on an existing status hook.
         * show(msg, isError) may be a function, or omitted (console only).
         * Returns the message string for callers that also need it.
         */
        fail(err, show) {
            const msg = publicErrorText(err);
            try {
                if (typeof show === 'function') show(msg, true);
            } catch (_) { /* status UI must not mask the original error */ }
            try { console.error(msg); } catch (_) {}
            return msg;
        },
    };

    function forwardError(message) {
        try {
            rawCall('logError', { message }, 5000, { trackLiveness: false }).catch(() => {});
        } catch (_) {}
    }

    // Only structural details: native error logs must not inherit UI text,
    // paths, URLs, or arbitrary contents from a rejected promise.
    const jsErrorNames = new Set(['Error', 'TypeError', 'ReferenceError', 'RangeError', 'SyntaxError', 'URIError']);
    function jsErrorType(error) {
        return jsErrorNames.has(error?.name) ? error.name : 'unclassified';
    }

    // A broken render loop must not become an unbounded host-message/log loop.
    function reportToHost(message) {
        if (!hasWebView) return;
        const now = Date.now();
        if (errorWindowStartedAt === 0 || now - errorWindowStartedAt >= ERROR_FORWARD_WINDOW_MS) {
            errorWindowStartedAt = now;
            errorForwarded = 0;
            errorSummaryForwarded = false;
        }

        if (errorForwarded < ERROR_FORWARD_LIMIT) {
            errorForwarded++;
            forwardError(message);
            return;
        }

        if (!errorSummaryForwarded) {
            errorSummaryForwarded = true;
            forwardError('JS error log rate limit reached; suppressing further errors for 60 seconds.');
        }
    }

    window.addEventListener('error', (e) => {
        const location = Number.isSafeInteger(e.lineno) && e.lineno > 0
            ? ' at line ' + e.lineno + ':' + (Number.isSafeInteger(e.colno) && e.colno > 0 ? e.colno : 0)
            : '';
        reportToHost('JS runtime error: ' + jsErrorType(e.error) + location);
    });
    window.addEventListener('unhandledrejection', (e) => {
        reportToHost('Unhandled JS rejection: ' + jsErrorType(e.reason));
    });

    Host = host;
    publish('Host', host);
}

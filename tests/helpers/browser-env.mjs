import { createDocumentHarness } from './dom-harness.mjs';

const SAVED_KEYS = [
  'window',
  'document',
  'CustomEvent',
  'localStorage',
  'setTimeout',
  'clearTimeout',
  'setInterval',
  'clearInterval',
  'Date',
];

function createStorage(initial = {}) {
  const map = new Map(Object.entries(initial));
  return {
    getItem: key => (map.has(key) ? map.get(key) : null),
    setItem: (key, value) => map.set(key, String(value)),
    removeItem: key => map.delete(key),
    clear: () => map.clear(),
  };
}

export function installBrowser({
  url = 'https://app.local/index.html',
  hasWebView = true,
  sessionId = 'test-session',
  readyState = 'complete',
  now = 1000,
  storage = {},
  timers: fakeTimers = true,
} = {}) {
  const previous = new Map();
  for (const key of SAVED_KEYS) {
    previous.set(key, Object.getOwnPropertyDescriptor(globalThis, key));
  }

  let currentNow = now;
  let nextTimer = 1;
  let messageHandler = null;
  const timers = new Map();
  const realTimers = [];
  const sent = [];
  const windowListeners = new Map();
  const documentEvents = [];

  class FakeCustomEvent {
    constructor(type, options) {
      this.type = type;
      this.detail = options?.detail;
    }
  }

  const RealDate = globalThis.Date;
  class FakeDate extends RealDate {
    static now() { return currentNow; }
  }

  const document = createDocumentHarness({ readyState });
  document.baseURI = url;
  const baseDispatch = document.dispatchEvent.bind(document);
  document.dispatchEvent = (event) => {
    documentEvents.push(event);
    return baseDispatch(event);
  };

  const localStorage = createStorage(storage);

  const window = globalThis;
  const savedWindowProps = new Map();
  for (const key of [
    'chrome', 'location', 'crypto', 'localStorage',
    'addEventListener', 'removeEventListener', 'dispatchEvent',
    'Host', 'I18n', 'VoltUiReorg', 'VoltSetup', 'VoltSystemInfo',
    '__voltSettings', '__voltThemeCatalog', '__voltThemeState',
    '__voltUiReorganizationLoaded', 'VoltTheme',
  ]) {
    savedWindowProps.set(key, Object.getOwnPropertyDescriptor(globalThis, key));
  }

  const setTimeoutFn = (handler, delay) => {
    const id = nextTimer++;
    timers.set(id, { handler, delay });
    return id;
  };
  const clearTimeoutFn = (id) => { timers.delete(id); };
  const setIntervalFn = (handler, delay) => {
    const id = nextTimer++;
    timers.set(id, { handler, delay, interval: true });
    return id;
  };
  const clearIntervalFn = (id) => { timers.delete(id); };

  const chrome = hasWebView ? {
    webview: {
      addEventListener(name, handler) {
        if (name === 'message') messageHandler = handler;
      },
      postMessage(message) {
        sent.push(message);
      },
    },
  } : undefined;

  const define = (target, key, value) => {
    Object.defineProperty(target, key, { value, writable: true, configurable: true });
  };

  define(globalThis, 'window', window);
  define(globalThis, 'document', document);
  define(globalThis, 'CustomEvent', FakeCustomEvent);
  define(globalThis, 'localStorage', localStorage);
  define(globalThis, 'location', new URL(url));
  define(globalThis, 'crypto', { randomUUID: () => sessionId });
  define(globalThis, 'chrome', chrome);
  define(globalThis, 'Date', FakeDate);
  if (fakeTimers) {
    define(globalThis, 'setTimeout', setTimeoutFn);
    define(globalThis, 'clearTimeout', clearTimeoutFn);
    define(globalThis, 'setInterval', setIntervalFn);
    define(globalThis, 'clearInterval', clearIntervalFn);
  } else {
    // Real timers, cancelled by restore(): an unanswered RPC would keep the process alive for its 120 s timeout.
    for (const name of ['setTimeout', 'setInterval']) {
      const start = globalThis[name];
      define(globalThis, name, (...args) => {
        const handle = start(...args);
        realTimers.push(handle);
        return handle;
      });
    }
  }
  define(globalThis, 'addEventListener', (name, handler) => {
    if (!windowListeners.has(name)) windowListeners.set(name, []);
    windowListeners.get(name).push(handler);
  });
  define(globalThis, 'removeEventListener', (name, handler) => {
    const list = windowListeners.get(name);
    if (!list) return;
    const index = list.indexOf(handler);
    if (index >= 0) list.splice(index, 1);
  });
  define(globalThis, 'dispatchEvent', (event) => {
    for (const handler of windowListeners.get(event.type) || []) handler(event);
    return true;
  });

  // Reset per-test Volt globals so tests start clean.
  for (const key of [
    'Host', 'I18n', 'VoltUiReorg', 'VoltSetup', 'VoltSystemInfo',
    '__voltSettings', '__voltThemeCatalog', '__voltThemeState',
    '__voltUiReorganizationLoaded', 'VoltTheme',
  ]) {
    delete globalThis[key];
  }

  function respond(data) {
    if (!messageHandler) throw new Error('WebView message handler not registered');
    messageHandler({ data });
  }

  function fireTimer(id) {
    const timer = timers.get(id);
    if (!timer) throw new Error(`Missing timer ${id}`);
    if (!timer.interval) timers.delete(id);
    timer.handler();
  }

  function fireFirstDelay(delay) {
    const entry = [...timers.entries()].find(([, timer]) => timer.delay === delay);
    if (!entry) throw new Error(`Missing timer with delay ${delay}`);
    fireTimer(entry[0]);
  }

  function emitWindow(name, event = {}) {
    for (const handler of windowListeners.get(name) || []) handler(event);
  }

  function restore() {
    realTimers.forEach(clearTimeout); // clears intervals too
    for (const [key, desc] of savedWindowProps) {
      if (desc) Object.defineProperty(globalThis, key, desc);
      else delete globalThis[key];
    }
    for (const [key, desc] of previous) {
      if (desc) Object.defineProperty(globalThis, key, desc);
      else delete globalThis[key];
    }
  }

  return {
    window,
    document,
    localStorage,
    sent,
    timers,
    documentEvents,
    CustomEvent: FakeCustomEvent,
    respond,
    fireTimer,
    fireFirstDelay,
    emitWindow,
    setNow(value) { currentNow = value; },
    restore,
  };
}

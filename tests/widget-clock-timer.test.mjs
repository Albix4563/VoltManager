import assert from 'node:assert/strict';
import test from 'node:test';
import { startWidgetRuntime } from '../src/VoltManager/wwwroot/js/widgets-runtime/main.js';

async function loadWidget(type = 'clock', initialTime = new Date(2026, 8, 5, 12, 34, 17).getTime()) {
  const handlers = new Map();
  const docEvents = new Map();
  const timers = new Map();
  const elements = new Map();
  const calls = [];
  const powerReplies = [];
  let nextTimer = 1;
  let now = initialTime;
  let locale = 'it-IT';

  class ClockDate extends Date {
    constructor(...args) { super(...(args.length ? args : [now])); }
    static now() { return now; }
  }

  const document = {
    hidden: false,
    documentElement: { dataset: {} },
    getElementById(id) {
      if (id === 'widget-keep-awake' && type !== 'plans') return null;
      if (!elements.has(id)) {
        elements.set(id, {
          innerHTML: '',
          textContent: '',
          dataset: {},
          style: { setProperty() {} },
          addEventListener() {},
          setAttribute() {},
          classList: { toggle() {} },
        });
      }
      return elements.get(id);
    },
    querySelectorAll() { return []; },
    querySelector() { return null; },
    addEventListener(name, handler) {
      if (!docEvents.has(name)) docEvents.set(name, []);
      docEvents.get(name).push(handler);
    },
  };

  const Host = {
    available: false,
    call(name) {
      calls.push(name);
      if (name === 'getBatteryPower') return new Promise((resolve) => powerReplies.push(resolve));
      return Promise.resolve({});
    },
    on(name, handler) {
      if (!handlers.has(name)) handlers.set(name, []);
      handlers.get(name).push(handler);
    },
  };

  const win = {
    location: { search: `?w=${type}&s=mini` },
    I18n: {
      getLocale: () => locale,
      t: (k) => k,
      apply: () => {},
    },
  };

  const timerApi = {
    setInterval(handler, delay) {
      const id = nextTimer++;
      timers.set(id, { handler, delay });
      return id;
    },
    clearInterval(id) { timers.delete(id); },
    setTimeout(handler, delay) {
      const id = nextTimer++;
      timers.set(id, { handler, delay, once: true });
      return id;
    },
    clearTimeout(id) { timers.delete(id); },
  };

  const runtime = await startWidgetRuntime({
    win,
    doc: document,
    Host,
    timers: timerApi,
    DateCtor: ClockDate,
    IntlObj: Intl,
    installPlanOverride: async () => {},
  });

  return {
    runtime,
    timers,
    elements,
    calls,
    handlers,
    fireTimer() {
      const [id, timer] = timers.entries().next().value;
      if (timer.once) timers.delete(id);
      timer.handler();
    },
    setNow(value) { now = value; },
    setHidden(value) {
      document.hidden = value;
      for (const handler of docEvents.get('visibilitychange') || []) handler();
    },
    profile(profile) {
      for (const handler of handlers.get('resourceProfileChanged') || []) handler({ profile });
    },
    async finishPowerRead() {
      powerReplies.shift()({ available: false });
      await new Promise(setImmediate);
    },
    languageChanged(data) {
      if (data?.locale) locale = data.locale;
      for (const handler of docEvents.get('langchanged') || []) handler(data);
    },
  };
}

test('clock widget keeps one timer across language changes', async () => {
  const widget = await loadWidget();

  for (const locale of ['en-US', 'es-ES', 'it-IT']) {
    widget.languageChanged({ language: locale.slice(0, 2), locale });
  }

  assert.equal(widget.timers.size, 1);
  assert.deepEqual([...widget.timers.values()].map((timer) => timer.delay), [43000]);
});

test('clock wakes at the minute boundary and refreshes immediately after being hidden', async () => {
  const widget = await loadWidget();
  widget.setNow(new Date(2026, 8, 5, 12, 35).getTime());
  widget.fireTimer();
  assert.match(widget.elements.get('clock-time').textContent, /12:35/);
  assert.equal([...widget.timers.values()][0].delay, 60000);
  widget.setHidden(true);
  assert.equal(widget.timers.size, 0);
  widget.setNow(new Date(2026, 8, 5, 14, 1, 12).getTime());
  widget.setHidden(false);
  assert.match(widget.elements.get('clock-time').textContent, /14:01/);
  assert.equal([...widget.timers.values()][0].delay, 48000);
});

test('calendar rolls over at local midnight without reopening the widget', async () => {
  const widget = await loadWidget('calendar', new Date(2026, 8, 5, 23, 59, 55).getTime());
  assert.equal([...widget.timers.values()][0].delay, 5000);
  widget.setNow(new Date(2026, 8, 6).getTime());
  widget.fireTimer();
  assert.equal(widget.elements.get('calendar-mini-day').textContent, '06');
  assert.equal(widget.timers.size, 1);
});

test('power widget adapts its timer, prevents overlapping reads, and parks while hidden', async () => {
  const widget = await loadWidget('power');
  assert.equal([...widget.timers.values()][0].delay, 5000);
  for (let i = 0; i < 10; i++) widget.fireTimer();
  widget.profile('gaming');
  assert.equal([...widget.timers.values()][0].delay, 10000);
  assert.equal(widget.calls.filter((name) => name === 'getBatteryPower').length, 1);
  await widget.finishPowerRead();
  widget.fireTimer();
  assert.equal(widget.calls.filter((name) => name === 'getBatteryPower').length, 2);
  widget.profile('critical');
  assert.equal([...widget.timers.values()][0].delay, 15000);
  widget.setHidden(true);
  assert.equal(widget.timers.size, 0);
  widget.setHidden(false);
  assert.equal(widget.timers.size, 1);
});

test('language changes never accumulate power-plan event listeners', async () => {
  const widget = await loadWidget('plans');
  for (const locale of ['en-US', 'es-ES', 'it-IT']) {
    widget.languageChanged({ language: locale.slice(0, 2), locale });
  }
  assert.equal(widget.handlers.get('activePlanChanged').length, 1);
  assert.equal(widget.timers.size, 0);
});

test('widget fire-and-forget async calls handle Host.call rejections and throttle pointerenter reads', async () => {
  const elements = new Map();
  const calls = [];
  let now = 5000;
  class MockDate extends Date {
    static now() { return now; }
  }
  const document = {
    hidden: false,
    documentElement: { dataset: {} },
    getElementById(id) {
      if (!elements.has(id)) {
        elements.set(id, {
          innerHTML: '',
          textContent: '',
          value: '42',
          dataset: {},
          style: { setProperty() {} },
          addEventListener(name, handler) { (this.listeners ??= new Map()).set(name, handler); },
          setAttribute() {},
          classList: { toggle() {} },
        });
      }
      return elements.get(id);
    },
    querySelectorAll() { return []; },
    querySelector() { return null; },
    addEventListener() {},
  };

  await startWidgetRuntime({
    win: { location: { search: '?w=brightness&s=mini' } },
    doc: document,
    Host: {
      available: true,
      call: async (name) => {
        calls.push(name);
        throw new Error('host_down');
      },
      on() {},
    },
    timers: { setInterval: () => 1, clearInterval() {}, setTimeout: () => 1, clearTimeout() {} },
    DateCtor: MockDate,
  });

  await new Promise(setImmediate);
  elements.get('brightness-control').listeners.get('pointerenter')();
  now += 1500;
  elements.get('brightness-control').listeners.get('pointerenter')();
  await new Promise(setImmediate);
  elements.get('brightness-slider').listeners.get('change')();
  await new Promise(setImmediate);

  assert.deepEqual(
    calls.filter((name) => name === 'setDisplayBrightness' || name === 'getDisplayBrightness'),
    ['getDisplayBrightness', 'getDisplayBrightness', 'setDisplayBrightness', 'getDisplayBrightness']
  );
});

for (const type of ['temps', 'cpuTemp']) {
  test(`retired widget link ${type} uses the clock fallback without subscribing to metrics`, async () => {
    const widget = await loadWidget(type);
    assert.match(widget.elements.get('widget-root').innerHTML, /data-widget-type="clock"/);
    assert.equal(widget.handlers.has('metrics'), false);
  });
}

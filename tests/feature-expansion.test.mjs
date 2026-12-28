import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

function source(path) {
  return readFileSync(new URL('../' + path, import.meta.url), 'utf8');
}

const html = source('src/VoltManager/wwwroot/index.html');
const dashboard = source('src/VoltManager/wwwroot/js/sections/monitoring/battery.js') + '\n' +
  source('src/VoltManager/wwwroot/js/sections/power-plans/active-plan.js');
const power = source('src/VoltManager/wwwroot/js/sections/automations/rules.js');
const appProfiles = source('src/VoltManager/wwwroot/js/sections/automations/app-profiles.js');
const settings = [
  source('src/VoltManager/wwwroot/js/sections/widgets/launcher.js'),
  source('src/VoltManager/wwwroot/js/sections/settings/appearance-settings.js'),
  source('src/VoltManager/wwwroot/js/sections/settings/hotkeys.js'),
  source('src/VoltManager/wwwroot/js/sections/settings/updates-section.js'),
].join('\n');
const app = source('src/VoltManager/wwwroot/js/sections/system-tools/startup.js') + '\n' +
  source('src/VoltManager/wwwroot/js/sections/automations/scheduled.js');
const hostBridge = source('src/VoltManager/WebView/HostBridge.cs');
const energyRpcHandler = source('src/VoltManager/Features/Power/ScheduledPowerRpcHandler.cs');
const bridgeHandlerFactory = source('src/VoltManager/WebView/BridgeHandlerFactory.Services.cs');

test('advanced battery history exposes range, metrics and CSV export', () => {
  assert.match(html, /data-hours="6"/);
  assert.match(html, /data-hours="24"/);
  assert.match(html, /data-hours="48"/);
  assert.match(html, /battery-history-watt-line/);
  assert.doesNotMatch(html, /battery-history-temp-line/);
  assert.match(html, /battery-history-source-strip/);
  assert.match(dashboard, /Host\.call\('getBatteryHistory', \{ hours \}\)/);
  assert.match(dashboard, /Host\.call\('exportBatteryHistory'\)/);
});

test('power-plan reason and low-battery threshold are wired end to end in the UI', () => {
  assert.match(html, /id="active-plan-reason-text"/);
  assert.match(html, /id="low-battery-threshold-input"[^>]*min="5"[^>]*max="50"/);
  assert.match(dashboard, /Host\.call\('getActivePlanReason'\)/);
  assert.match(dashboard, /Host\.on\('activePlanReasonChanged'/);
  assert.match(dashboard, /lowBatteryThresholdPercent = value/);
});

test('app profiles can request Keep Awake without adding another subsystem', () => {
  assert.match(appProfiles, /rule\.keepAwake = rule\.keepAwake === true/);
  assert.match(appProfiles, /app-profile-keep-awake/);
  assert.match(appProfiles, /keepAwake: false/);
});

test('global shortcut UI captures and persists native hotkey gestures', () => {
  assert.match(settings, /globalHotkeys/);
  assert.match(settings, /data-hotkey-field/);
  assert.match(settings, /Ctrl\+Alt\+1/);
  assert.match(settings, /window\.__voltSettings\.(?:save\?\.\(\)|save\(\))/);
});

test('power action presets select a delay without scheduling immediately', () => {
  const buttons = new Map(), writes = [];
  function element(id) {
    if (!buttons.has(id)) buttons.set(id, {
      handlers: {}, value: id === 'scheduled-power-action' ? 'shutdown' : '',
      addEventListener(name, fn) { this.handlers[name] = fn; },
      querySelectorAll: () => [],
    });
    return buttons.get(id);
  }
  const context = {
    id: element, renderSchedule() {}, focusEl() {}, setFeedback() {}, changeSchedule: p => writes.push({ ...p }),
    validDailyTime: v => /^([01]\d|2[0-3]):[0-5]\d$/.test(v || ''), isHostAvailable: () => true,
    window: { Host: { available: true } }, document: { addEventListener() {} },
    pending: false, known: true, editing: false, wired: false, currentState: { enabled: false },
    preset: '30', mode: 'relative', draftActions: { relative: 'shutdown', daily: 'shutdown' },
  };
  const scheduled = source('src/VoltManager/wwwroot/js/sections/automations/scheduled.js');
  const payload = scheduled.slice(scheduled.indexOf('    const clearValidation ='), scheduled.indexOf('    function seedDraft(')) +
    scheduled.slice(scheduled.indexOf('    function validDelay('), scheduled.indexOf('    async function changeSchedule('));
  const wire = scheduled.slice(scheduled.indexOf('    function wireUi()'), scheduled.indexOf('    function mount()'));
  vm.runInNewContext(payload + wire + 'wireUi();', context);
  for (const n of ['30','45','60','120','240','custom','60']) {
    const button = { dataset: {minutes:n} };
    element('schedule-panel').handlers.click({ target:{ closest: () => button } });
    assert.equal(context.preset, n);
    assert.deepEqual(writes, [], 'selecting a delay must not call the power service');
  }
  element('schedule-editor').handlers.submit({ preventDefault() {} });
  assert.deepEqual(writes, [{mode:'relative', action:'shutdown', delayMinutes:60}]);
});

test('startup applications expose a client-side search filter', () => {
  assert.match(html, /id="startup-search" type="search"/);
  assert.match(app, /function filterStartupApps\(query\)/);
  assert.match(app, /card\.hidden = normalized !== ''/);
});

test('immediate shutdown and restart are confirmed and delegated to the host', () => {
  assert.match(html, /data-power-action="shutdown"/);
  assert.match(html, /data-power-action="restart"/);
  assert.match(app, /window\.confirm\(t\(/);
  assert.match(app, /Host\.call\('executePowerAction', \{ action: btn\.dataset\.powerAction \}\)/);
  assert.doesNotMatch(hostBridge, /case "executePowerAction":/);
  assert.match(energyRpcHandler, /case "executePowerAction":/);
  assert.match(energyRpcHandler, /action is not \(ScheduledPowerActionType\.Shutdown or ScheduledPowerActionType\.Restart\)/);
  assert.match(energyRpcHandler, /_actions\.ExecutePowerAction\(action\)/);
  assert.match(bridgeHandlerFactory, /app\.ScheduledPowerActions\.ExecuteNow/);
});

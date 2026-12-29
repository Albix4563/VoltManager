import { initRules } from '../../src/VoltManager/wwwroot/js/sections/automations/rules.js';
import { readSchedule } from '../../src/VoltManager/wwwroot/js/sections/automations/scheduled.js';
import { loadSettings } from '../../src/VoltManager/wwwroot/js/sections/overview/settings-store.js';

const settings = {
  welcomeCompleted:true, tourCompleted:true, masterAutomationEnabled:true,
  rules: ['saver','balanced','performance'].map(id=>({id,thresholdPct:20,durationMinutes:2,enabled:true})),
  appPowerProfiles:{enabled:true,rules:[]},
};
const defer = new Set(['getScheduledPowerAction','refreshHeavyAppDetection']);
const responses = {
  getSettings:{settings,resolvedLanguage:'en'},
  getHeavyAppStatus:{active:false,detectedApps:[]},
  getAppPowerProfileStatus:{active:false,detectedCount:0,activeProfiles:[]},
};
const calls = [];
const pending = new Map();
// Never connect to a real native bridge. Unexpected calls stay local and do not write anything.
if (window.Host.available) throw Error('Fixture requires a browser without WebView');
Object.assign(window.Host,{available:true,call(method,args) {
  calls.push({method,args});
  if (defer.has(method)) return new Promise((resolve,reject)=>pending.set(method,{resolve,reject}));
  return Promise.resolve(responses[method] ?? null);
}});
initRules();
await loadSettings();
window.automationFixture = {settings, calls, pending, readSchedule};

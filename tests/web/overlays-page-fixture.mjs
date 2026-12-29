import { initRules } from '../../src/VoltManager/wwwroot/js/sections/automations/rules.js';
import { loadSettings } from '../../src/VoltManager/wwwroot/js/sections/overview/settings-store.js';
import { openOverrideModal } from '../../src/VoltManager/wwwroot/js/sections/power-plans/active-plan.js';
import { showRiskConfirm } from '../../src/VoltManager/wwwroot/js/sections/settings/core.js';
import { initUpdatesModal, openUpdateModal, openUpdateModalAfterWelcome } from '../../src/VoltManager/wwwroot/js/sections/settings/updates-modal.js';
import { initUpdatesSection } from '../../src/VoltManager/wwwroot/js/sections/settings/updates-section.js';
import { initChangelog } from '../../src/VoltManager/wwwroot/js/core/overlays/changelog.js';
import { initSetup } from '../../src/VoltManager/wwwroot/js/core/overlays/setup.js';
import { initSetupExtraPlans, openExtraPlansCleanup } from '../../src/VoltManager/wwwroot/js/core/overlays/setup-extra-plans.js';
import { initWelcome, openWelcome, closeWelcome } from '../../src/VoltManager/wwwroot/js/core/overlays/welcome.js';

if (window.Host.available) throw Error('Fixture requires a browser without WebView');
const settings = { language:'en',welcomeCompleted:true,tourCompleted:true,masterAutomationEnabled:true,rules:[] };
const plans = Array.from({length:18},(_,i)=>({guid:'synthetic-'+(i+1),name:'Synthetic long power plan '+(i+1)+' '.repeat(i%2+1)+'example',isDuplicate:true,duplicateOf:'Balanced'}));
const longCopy = Array.from({length:55},(_,i)=>'Synthetic line '+(i+1)+' • Sample text for testing accessible scrolling.').join('\n');
const data = {
  getSettings:{settings,resolvedLanguage:'en'},
  getSystemInfo:{hasBattery:false,appVersion:'1.0.0'},
  checkDefaultPlans:{allPresent:true,missing:[]},
  findExtraPlans:{shouldPrompt:false,extras:plans,keep:[{planId:'Balanced',name:'Synthetic original'}]},
  getReleaseHistory:{status:'ok',releases:[{version:'1.2.3',name:'Synthetic release',notes:longCopy,date:'2026-01-02T00:00:00Z',isCurrent:true,prerelease:true,htmlUrl:'https://example.invalid/release'}]},
  getScheduledPowerAction:{enabled:false},
};
const calls = [];
let downloadFailure = null;
const events = new Map();
// Never forward even an unexpected call to native code.
Object.assign(window.Host,{available:true,call(method,args) {
  calls.push({method,args});
  if(method==='downloadUpdate') return new Promise((resolve,reject)=>{ downloadFailure=reject; });
  const result = data[method];
  return result instanceof Error ? Promise.reject(result) : Promise.resolve(result ?? null);
},on(event,handler) {
  if(!events.has(event)) events.set(event,new Set());
  events.get(event).add(handler);
  return ()=>events.get(event)?.delete(handler);
}});
const emit = (event,data)=>events.get(event)?.forEach(handler=>handler(data));
initRules(); initSetup(); initSetupExtraPlans(); initWelcome(); initUpdatesModal(); initUpdatesSection(); initChangelog();
await loadSettings();
window.overlaysFixture = {data, calls, emit, longCopy, failDownload(reason) { downloadFailure?.(new Error(reason)); downloadFailure=null; }, openWelcome, closeWelcome, openUpdateModal, openUpdateModalAfterWelcome, openOverrideModal, showRiskConfirm, openExtraPlansCleanup};

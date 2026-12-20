import fs from 'node:fs';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { pathToFileURL } from 'node:url';

const slots=[1,2,3,4,5,6];
const orderOf=n=>n<=3?'control-first':'gated-first';
const number=(n,max=65536)=>Number.isFinite(n)&&n>=0&&n<=max?n:null;
const integer=n=>Number.isSafeInteger(n)?number(n):null;
const boolean=v=>typeof v==='boolean'?v:null;
const oneOf=(v,values)=>values.includes(v)?v:null;
const read=p=>{try {return JSON.parse(fs.readFileSync(p,'utf8'));} catch {return null;}};
const outcomes=['pass','blank-unready','blank-ready','other-mismatch','other-failure','ineligible','incomplete'];
const eligible=o=>['pass','blank-unready','blank-ready','other-mismatch'].includes(o);
const screenVerbs=['match','eligible-mismatch','not-reached','not-verified','sampling','interrupted'];
const gates=['already-ready','control-not-ready','waited-then-ready','timeout','retired','not-reached'];

// Nullable flags summarize TrayFaultEvidence and the app's signed Int32 exit, not the harness exit.
function dispatcherFault(fault) {
  if(fault===null) return false;
  return typeof fault?.Type==='string'&&fault.Type.length>0&&typeof fault.HResult==='string'&&Array.isArray(fault.Frames)?true:null;
}
const nonzeroAppExit=code=>Number.isInteger(code)&&code>=-2147483648&&code<=2147483647?code!==0:null;

function snapshot(s) {
  if(!s) return null;
  const [current,visible,owner,loaded,measure,arrange,ready]=['Current','OwnerVisible','SourceIsOwner','Loaded','MeasureValid','ArrangeValid','Ready'].map(k=>boolean(s[k]));
  const [w,h]=[number(s.WidthDip),number(s.HeightDip)];
  if([current,visible,owner,loaded,measure,arrange,ready,w,h].includes(null) ||
     ready !== (current&&visible&&owner&&loaded&&measure&&arrange&&w>0&&h>0)) return null;
  return {current,visible,owner,loaded,measure,arrange,w,h,ready};
}
function screen(s) {
  return {verdict:oneOf(s?.Verdict,screenVerbs),stable:boolean(s?.Stable),consecutive:integer(s?.ConsecutiveMatches),
    samples:integer(s?.EligibleSamples),zeros:integer(s?.BothZero),sidebarMax:integer(s?.SidebarMax),contentMax:integer(s?.ContentMax)};
}
const match=s=>s.verdict==='match'&&s.stable===true&&s.consecutive>=4&&s.samples>=s.consecutive&&s.sidebarMax>0&&s.contentMax>0;

export function describe(arm,launch,r) {
  const v=r?.visualEvidence, l=r?.layoutProbe;
  const observed=Object.fromEntries(['Startup','Reopened','Hardware','Returned'].map(k=>[k,screen(v?.[k])]));
  const a={outcome:'incomplete', process:oneOf(launch?.state,['exited','deadline','not-run','process-error'])??'not-recorded',
    clean:boolean(launch?.clean), exit:launch?.exitCode===0?'zero':launch?.exitCode===1?'one':Number.isInteger(launch?.exitCode)?'other':'unavailable', raw:oneOf(r?.status,['passed','failed','not_verified']), fresh:boolean(l?.FreshProfile),
    dispatcherFault:dispatcherFault(r?.firstDispatcherException), nonzeroAppExit:nonzeroAppExit(r?.appExitCode),
    scope:l?.Scope==='eligible'?'eligible':(typeof l?.Scope==='string'&&l.Scope.startsWith('ineligible:'))?'ineligible':'unknown',
    gate:oneOf(l?.GateOutcome,gates), gateMs:number(l?.GateWaitMs), waited:boolean(l?.WaitedForLayout),
    startupCount:integer(l?.StartupEnsureCount), reopenCount:integer(l?.ReopenEnsureCount),
    startup:snapshot(l?.StartupPreEnsure), atGate:snapshot(l?.ReopenAtGate), before:snapshot(l?.ReopenPreEnsure),
    observed};
  // Every copied field is an enum, bounded number, or boolean. No stack, arbitrary message, PID, path or image.
  if(a.process!=='exited'||a.clean!==true||r?.scenario!=='diag-layout-'+arm||r?.diagnosticOnly!==true||
     !a.raw||launch.exitCode!==(a.raw==='passed'?0:1)) return a;
  // An app can fault before its first Ensure; layout eligibility is independent of that observation.
  if(a.dispatcherFault===true||a.nonzeroAppExit===true) return {...a,outcome:'other-failure'};
  if(a.raw==='not_verified'||a.scope==='ineligible') return {...a,outcome:'ineligible'};
  const gateMode=arm==='control'
    ? a.waited===false && a.gate===(a.before?.ready?'already-ready':'control-not-ready')
    : (a.gate==='waited-then-ready'&&a.waited===true || a.gate==='already-ready'&&a.waited===false) && a.before?.ready===true;
  if(l?.Arm!==arm||!a.fresh||a.scope!=='eligible'||a.startup?.current!==true||!a.atGate||a.before?.current!==true||!gateMode||a.gateMs===null||
     a.startupCount!==1||a.reopenCount!==1||r.rendererRequested!=='production-default'||r.rendererFallbackRequested!==false||
     a.dispatcherFault!==false||a.nonzeroAppExit!==false||v?.SyntheticControlsPassed!==true||
     v.TrayEventsSent!==1||v.NativeOpenRequests!==1||v.NativeAttachments!==1||v.NativeReadyEvents!==1||
     v.LifecycleOrdered!==true||v.OwnerVisibleAtAttachment!==true||v.RequestedRoute!=='overview'||v.ReadyRoute!=='overview'||
     !match(observed.Startup)) return {...a,outcome:a.raw==='failed'?'other-failure':'incomplete'};
  if(a.raw==='passed') return {...a,outcome:v.Stage==='completed'&&Object.values(observed).every(match)?'pass':'incomplete'};
  const x=observed.Reopened;
  if(v.Stage!=='passive reopened Overview'||x.verdict!=='eligible-mismatch'||x.stable!==false||
     observed.Hardware.verdict!=='not-reached'||observed.Returned.verdict!=='not-reached') return {...a,outcome:'other-failure'};
  // A fixed 15 s stock window; all *eligible* reads must be 0/0. No claim about unsampled pixels/intervals.
  const blank=x.samples>=20&&x.zeros===x.samples&&x.sidebarMax===0&&x.contentMax===0;
  return {...a,outcome:blank?(a.before.ready?'blank-ready':'blank-unready'):'other-mismatch'};
}

// Never count a repeated slot, a different payload, or a start-ready treatment as an independent exposure.
export function score(pairs) {
  const rows=slots.map(n=>{
    const candidates=pairs.filter(p=>p?.slot===n);
    return candidates.length===1&&candidates[0].order===orderOf(n)?candidates[0]:null;
  });
  const comparable=rows.every(p=>/^[0-9a-f]{64}$/.test(p?.build??'')&&/^win[\w.-]{1,32}:[\d.]{3,30}$/i.test(p?.image??'')) &&
    new Set(rows.map(p=>p?.build)).size===1&&new Set(rows.map(p=>p?.image)).size===1;
  const sound=rows.filter(p=>eligible(p?.control?.outcome)&&eligible(p?.gated?.outcome));
  const green=rows.filter(p=>p?.gated?.outcome==='pass').length;
  const readyBlank=rows.filter(p=>[p?.control?.outcome,p?.gated?.outcome].includes('blank-ready')).length;
  const exposed=sound.filter(p=>p.control.outcome==='blank-unready'&&p.gated.outcome==='pass'&&p.gated.waited===true&&
    p.gated.atGate?.ready===false&&p.gated.before?.ready===true&&p.gated.gate==='waited-then-ready');
  const orders=new Set(exposed.map(p=>p.order)).size;
  const verdict=readyBlank?'readiness-not-sufficient':
    comparable&&sound.length===6&&green===6&&exposed.length>=5&&orders===2?'supports-mitigation':'inconclusive';
  return {verdict,comparable,eligible:sound.length,gatedGreen:green,exposed:exposed.length,orders,readyBlank};
}

export function fingerprint(root) {
  // Compare deployed code, dependencies, configuration and assets, not PDBs or archive timestamps.
  try {
    const files=[];
    const visit=dir=>{for(const entry of fs.readdirSync(path.join(root,dir),{withFileTypes:true})){
      const name=path.posix.join(dir,entry.name); if(entry.isDirectory()) visit(name);
      else if(entry.isFile()&&!name.endsWith('.pdb')) files.push(name);
    }};
    visit('');
    if(!['VoltManager.WindowsHarness.exe','VoltManager.WindowsHarness.dll','VoltManager.dll','wwwroot/index.html'].every(n=>files.includes(n))) return null;
    const hash=createHash('sha256'); for(const name of files.sort()){
      hash.update(name+'\0'+createHash('sha256').update(fs.readFileSync(path.join(root,name))).digest('hex')+'\n');
    } return hash.digest('hex');
  } catch {return null;}
}
const env=process.env;
const provenance=()=>({run:env.GITHUB_RUN_ID,attempt:env.GITHUB_RUN_ATTEMPT,commit:env.GITHUB_SHA});
function makePair(n) {
  if(!slots.includes(n)||!/^\d+$/.test(env.GITHUB_RUN_ID)||env.GITHUB_RUN_ATTEMPT!=='1'||!/^[0-9a-f]{40}$/.test(env.GITHUB_SHA)) throw Error('Invalid original run.');
  const root=path.join(env.RUNNER_TEMP,`volt-layout-${env.GITHUB_RUN_ID}-${n}`);
  const image=/^win[\w.-]{1,32}$/i.test(env.ImageOS??'')&&/^[\d.]{3,30}$/.test(env.ImageVersion??'')?env.ImageOS+':'+env.ImageVersion:null;
  const result={slot:n,order:orderOf(n),...provenance(),image,build:fingerprint('tests/VoltManager.WindowsHarness/bin/Release/net8.0-windows/win-x64')};
  const arms=n<=3?['control','gated']:['gated','control'];
  for(const [i,arm] of arms.entries()) {
    const dir=path.join(root,arm), launch=read(path.join(dir,'launch.json'));
    result[arm]=describe(arm,launch?.position===i+1?launch:null,read(path.join(dir,'observed','tray-lifecycle.json')));
  }
  const out=path.join(env.RUNNER_TEMP,'volt-layout-share');
  fs.mkdirSync(out,{recursive:true}); fs.writeFileSync(path.join(out,`pair-${n}.json`),JSON.stringify(result,null,2),{flag:'wx'});
  console.log(`Pair ${n} (${result.order}): A ${result.control.outcome}; B ${result.gated.outcome}.`);
}
async function summarize() {
  const run=provenance(), pairs=slots.map(n=>{
    const p=read(path.join(env.RUNNER_TEMP,'volt-layout-download',`pair-${n}.json`)); return p?.slot===n?p:null;
  })
    .filter(p=>p&&p.run===run.run&&p.attempt==='1'&&p.commit===run.commit);
  const overall=score(pairs), ids=new Map();
  // Optional public, read-only log pointers. Never expose a machine ID or elevate the caller's permissions.
  const isGitHub=env.GITHUB_SERVER_URL==='https://github.com'&&/^[\w.-]+\/[\w.-]+$/.test(env.GITHUB_REPOSITORY??'')&&/^\d+$/.test(run.run);
  const url=isGitHub?`https://github.com/${env.GITHUB_REPOSITORY}/actions/runs/${run.run}`:null;
  if(url) try {
    const response=await fetch(`https://api.github.com/repos/${env.GITHUB_REPOSITORY}/actions/runs/${run.run}/attempts/1/jobs?per_page=100`,{signal:AbortSignal.timeout(6000)});
    if(response.ok) for(const j of (await response.json()).jobs){
      const m=/(?:^| \/ )Layout pair ([1-6]) \((?:control|gated)-first\)$/.exec(j.name);
      if(Number.isSafeInteger(j.id)&&m) ids.set(+m[1],j.id);
      if(Number.isSafeInteger(j.id)&&/(?:^| \/ )build-and-test$/.test(j.name)) ids.set(0,j.id);
    }
  } catch { /* The numerical run and six named jobs still identify the first attempt. */ }
  const job=(n,label)=>ids.has(n)?`[${label} · job ${ids.get(n)}](${url}/job/${ids.get(n)})`:label;
  const label=a=>{
    const verdict=oneOf(a?.outcome,outcomes)??'missing';
    if(verdict==='other-failure') {
      const faults=[a.dispatcherFault===true&&'dispatcher fault',a.nonzeroAppExit===true&&'nonzero app exit'].filter(Boolean);
      if(faults.length) return `${verdict} (${faults.join(', ')}${a.scope==='ineligible'?', layout ineligible':''})`;
    }
    if(verdict!=='incomplete') return verdict;
    if(a?.clean===false) return 'incomplete (cleanup unverified)';
    const state=oneOf(a?.process,['deadline','process-error','not-run','not-recorded']);
    return state?`incomplete (${state})`:`incomplete (raw: ${oneOf(a?.raw,['passed','failed','not_verified'])??'missing'})`;
  };
  const timing=a=>a?.before?.ready===true?'ready':a?.before?.ready===false?'unready':'unknown';
  const lines=['## Tray layout: original six paired Windows guests',
    `**${overall.verdict}** · ${overall.eligible}/6 eligible pairs; ${overall.gatedGreen}/6 gated passes; ${overall.exposed}/6 supporting discordances across ${overall.orders}/2 orders; matching build and hosted image: ${overall.comparable?'yes':'no / unknown'}.`,
    '', 'Guest | Order | A: ordinary / pre-Ensure | B: gated / observed gate','---|---|---|---'];
  for(const n of slots) {
    const p=pairs.find(x=>x.slot===n&&x.order===orderOf(n));
    lines.push(`${job(n,'Pair '+n)} | ${orderOf(n)} | ${label(p?.control)} / ${timing(p?.control)} | ${label(p?.gated)} / ${oneOf(p?.gated?.gate,gates)??'unknown'}`);
  }
  const required=oneOf(env.REQUIRED_CI,['success','failure','cancelled','skipped'])??'unknown';
  lines.push('',`Required CI: ${job(0,required)}. No reruns or release decision. An eligible ready/blank shows readiness alone is not sufficient. A missing or ineligible observation never counts as a pass.`);
  if(url) lines.push(`[First attempt · run ${run.run}](${url}/attempts/1), commit \`${run.commit}\`.`);
  const md=lines.join('\n')+'\n'; console.log(md);
  if(env.GITHUB_STEP_SUMMARY) fs.appendFileSync(env.GITHUB_STEP_SUMMARY,md);
}
if(process.argv[1]&&pathToFileURL(path.resolve(process.argv[1])).href===import.meta.url) {
  if(process.argv[2]==='pair') makePair(Number(process.argv[3]));
  else if(process.argv[2]==='summary') await summarize(); else throw Error('Expected pair or summary.');
}

import fs from 'node:fs';
import path from 'node:path';
import {createHash} from 'node:crypto';

export const marker='[diagnostics-only] [restore-ab] ';
export const slots=[1,2,3,4,5,6];
export const armOf=n=>slots.includes(n)?(n%2?'modern':'legacy'):null;
const hex40=v=>typeof v==='string' && /^[a-f0-9]{40}$/.test(v);
const hex64=v=>typeof v==='string' && /^[a-f0-9]{64}$/.test(v);
const pick=(v,allowed)=>allowed.includes(v)?v:null;
const integer=(v,min=0,max=65536)=>Number.isSafeInteger(v)&&v>=min&&v<=max?v:null;
const ms=(v,max)=>integer(v,0,max)!==null&&v%100===0?v:null;
export function requested(event,sha,attempt) {
  return attempt==='1' && hex40(sha) && event?.ref==='refs/heads/Dev' && event.after===sha && event.head_commit?.id===sha &&
    typeof event.head_commit.message==='string' && event.head_commit.message.startsWith(marker);
}
function token(ctx,kind,value) {
  if(!hex40(ctx.sha)||ctx.attempt!=='1'||typeof ctx.run!=='string'||!/^\d{1,25}$/.test(ctx.run)) throw Error('Invalid diagnostic provenance.');
  // Equality within this run only. Never hash a path, device/session/process ID, account or arbitrary log text.
  return createHash('sha256').update(JSON.stringify(['restore-ab',ctx.run,ctx.attempt,ctx.sha,kind,value])).digest('hex');
}
// Match Math.Round(dips * dpiScale): midpoint goes to the even physical pixel.
function physical(dips,dpi) {
  const p=dips*(dpi/96), low=Math.floor(p);return p-low===0.5&&low%2===0?low:Math.round(p);
}
function keys(ctx,build,image,p) {
  const g=p?.Geometry, geo=[g?.ClientWidth,g?.ClientHeight,g?.DpiX,g?.DpiY];
  const [w,h,dx,dy]=geo;
  const validGeometry=integer(w,1,4096)!==null&&integer(h,1,4096)!==null&&integer(dx,96,384)!==null&&integer(dy,96,384)!==null &&
    w>=physical(540,dx)&&h>=physical(275,dy);
  const engine=p?.RuntimeVersion, os=image?.os, ver=image?.version;
  return {payload:hex64(build)?token(ctx,'payload',build):null,
    image:typeof os==='string'&&/^win[a-z0-9.-]{1,32}$/i.test(os)&&typeof ver==='string'&&/^\d{1,8}(\.\d{1,8}){1,4}$/.test(ver)?token(ctx,'image',[os,ver]):null,
    engine:typeof engine==='string'&&/^\d{1,5}(\.\d{1,5}){3}$/.test(engine)&&engine.split('.').every(n=>Number(n)<=65535)?token(ctx,'engine',engine):null,
    geometry:validGeometry?token(ctx,'geometry',geo):null};
}
const outcomes=['not-started','ineligible','wrong-owner','wrong-route','timeout','app-error','passive-zero','partial-mismatch','live-failed','live-match'];
const states=['passed','failed','not_verified'];
function screen(s) {
  let kind='unverified';
  const n=integer(s?.EligibleSamples), zeros=integer(s?.BothZero,0,n??-1), consecutive=integer(s?.ConsecutiveMatches,0,n??-1);
  const maxima=[integer(s?.SidebarMax,0,288),integer(s?.ContentMax,0,288)]; // Two 24×12-cell landmarks.
  const validRange=k=>integer(s?.[k+'Min'],0,288)!==null&&integer(s?.[k+'Max'],s[k+'Min'],288)!==null&&integer(s?.[k+'Cells'],s[k+'Min'],s[k+'Max'])!==null;
  if(n===0 && zeros===0 && consecutive===0 && s?.Verdict==='not-reached' && s.Stable===false && ['Sidebar','Content'].every(k=>s[k+'Min']===null&&s[k+'Max']===null&&s[k+'Cells']===0)) kind='not-reached';
  else if(n!==null && n>0 && zeros!==null && consecutive!==null && ['Sidebar','Content'].every(validRange) && (zeros===0||s.SidebarMin===0&&s.ContentMin===0)) {
    if(s.Verdict==='match' && s.Stable===true && consecutive>=4 && zeros<=n-consecutive && s.SidebarCells>=7 && s.ContentCells>=7 &&
       (consecutive<n || s.SidebarMin>=7 && s.ContentMin>=7)) kind='match';
    if(s.Verdict==='eligible-mismatch' && s.Stable===false && n>=4) kind=n>=20&&zeros===n&&consecutive===0&&maxima.every(x=>x===0)?'all-zero':'mismatch';
  }
  return {kind,eligible:n,zeros,sidebarMax:maxima[0],contentMax:maxima[1]};
}
function fault(r) {
  const f=r.firstDispatcherException, e=integer(r.appExitCode,-2147483648,2147483647);
  if(r.restoreProbe?.Outcome==='app-error'||(e!==null&&e!==0)||typeof f?.Type==='string'&&f.Type.length>0&&typeof f.HResult==='string'&&/^0x[0-9a-f]{8}$/i.test(f.HResult)&&Array.isArray(f.Frames)) return true;
  return e===0 && f===null ? false:null;
}
const clean=p=>p?.state==='exited'&&p.clean===true&&(p.exitCode===0||p.exitCode===1);
export function normalize(ctx,n,launch,r,build,image) {
  const arm=armOf(n), p=r?.restoreProbe, v=r?.visualEvidence;
  if(!arm||!clean(launch)||r?.scenario!=='diag-restore-'+arm||r.diagnosticOnly!==true||!states.includes(r.status)||launch.exitCode!==(r.status==='passed'?0:1)) throw Error('Missing or inconsistent original.');
  const consistentFailure=r.status==='passed' ? r.failure===null : typeof r.failure==='string' && r.failure.length>0;
  const neutral=consistentFailure && p?.Arm===arm && p.SelectedPath===arm && ['Started','FreshProfile','StartupProfileVerified','ReplacementProfileVerified','HardClosed','Disposed','SingleMappedEntry','OneOwnedReplacement','CurrentOverview','Ordered','Eligible','AppClean'].every(k=>p[k]===true) &&
    r.dashboardControlsLoaded===2 && r.rendererRequested==='production-default' && r.rendererFallbackRequested===false && v?.SyntheticControlsPassed===true && v.TrayEventsSent===1 && v.LifecycleOrdered===true;
  return {slot:n,arm,scope:token(ctx,'slot',n),keys:keys(ctx,build,image,p),harness:r.status,fault:fault(r),neutral,probe:pick(p?.Outcome,outcomes),
    stage:pick(v?.Stage,['completed','passive reopened Overview']),eligibilityMs:ms(p?.EligibilityMs,30000),passiveMs:ms(p?.PassiveMs,115000),
    startup:screen(v?.Startup).kind,reopened:screen(v?.Reopened),hardware:screen(v?.Hardware).kind,returned:screen(v?.Returned).kind};
}
function original(r) {
  if(!r) return 'missing';
  if(r.fault===true) return 'app-fault';
  if(r.harness==='not_verified') return 'not-verified';
  if(r.fault!==false||r.neutral!==true||r.startup!=='match'||ms(r.eligibilityMs,30000)===null||ms(r.passiveMs,115000)===null) return 'incomplete';
  const x=r.reopened, n=integer(x?.eligible), z=integer(x?.zeros,0,n??-1);
  if(r.harness==='failed' && r.probe==='passive-zero' && r.stage==='passive reopened Overview' && x?.kind==='all-zero' && n>=20 && z===n &&
     x.sidebarMax===0&&x.contentMax===0 && r.passiveMs>=15000 && r.hardware==='not-reached' && r.returned==='not-reached') return 'passive-zero';
  if(r.harness==='passed' && r.probe==='live-match' && r.stage==='completed' && r.passiveMs>=900 && x?.kind==='match' && n>=4 && z!==null && z<=n-4 &&
     integer(x.sidebarMax,7,288)!==null&&integer(x.contentMax,7,288)!==null && r.hardware==='match' && r.returned==='match') return 'live-match';
  return r.harness==='failed'&&['partial-mismatch','live-failed'].includes(r.probe)?r.probe:'incomplete';
}
export function decide(ctx,reports) {
  const rows=slots.map(n=>{
    const candidates=reports.filter(r=>r?.slot===n), r=candidates.length===1?candidates[0]:null;
    return r?.arm===armOf(n)&&r.scope===token(ctx,'slot',n)?r:null;
  });
  const comparable=Object.fromEntries(['payload','image','engine','geometry'].map(k=>{
    const values=rows.map(r=>r?.keys?.[k]);return [k,values.every(hex64)?new Set(values).size===1:null];
  }));
  const publicRows=rows.map((r,i)=>({slot:slots[i],arm:armOf(slots[i]),original:original(r),harness:pick(r?.harness,states),eligible:integer(r?.reopened?.eligible),zeros:integer(r?.reopened?.zeros)}));
  const supports=reports.length===6 && Object.values(comparable).every(v=>v===true) && publicRows.every(r=>r.original===(r.arm==='modern'?'passive-zero':'live-match'));
  return {outcome:supports?'candidate-for-review':'inconclusive',comparable,rows:publicRows};
}
export function readJson(file) {
  try {const s=fs.lstatSync(file);if(s.isFile()&&s.size>=2&&s.size<=1048576)return JSON.parse(fs.readFileSync(file,'utf8'));} catch { /* missing original */ }
  return null;
}
export const writeNew=(file,obj)=>fs.writeFileSync(file,JSON.stringify(obj,null,2)+'\n',{flag:'wx',mode:0o600});
export function runOnce(root,fingerprint,invoke) {
  fs.mkdirSync(root); // Exclusive, including on concurrent or repeated invocation. Never adopt an older result.
  const work=path.join(root,'private');fs.mkdirSync(work);
  const before=fingerprint(); if(!hex64(before)) throw Error('Unverified payload.');
  const launch=invoke(work,path.join(work,'observed')); // Exactly once, including when a timeout or valid red is returned.
  if(!clean(launch)||fingerprint()!==before) throw Error('Incomplete launch or changed payload.');
  writeNew(path.join(work,'launch.json'),{state:'exited',clean:true,exitCode:launch.exitCode,build:before});
}

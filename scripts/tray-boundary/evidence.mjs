import fs from 'node:fs';
import path from 'node:path';

export const marker = '[diagnostics-only] [preview-boundary] ';
export function requested(event, sha, attempt) {
  return attempt === '1' && typeof sha === 'string' && /^[a-f0-9]{40}$/.test(sha) &&
    event?.ref === 'refs/heads/Dev' && event.after === sha && event.head_commit?.id === sha &&
    typeof event.head_commit.message === 'string' && event.head_commit.message.startsWith(marker);
}

const pick = (v, allowed) => allowed.includes(v) ? v : null;
const flag = v => typeof v === 'boolean' ? v : null;
const int = (v, lo=0, hi=65536) => Number.isSafeInteger(v) && v >= lo && v <= hi ? v : null;
const pixels = v => pick(v, ['not-sampled','unavailable','zero','match','partial','other']);
const signedExit = v => int(v,-2147483648,2147483647);
const appFault = f => f === null ? false : typeof f?.Type === 'string' && f.Type.length > 0 &&
  typeof f.HResult === 'string' && /^0x[0-9a-f]{8}$/i.test(f.HResult) && Array.isArray(f.Frames) ? true : null;
const sample = s => int(s?.EligibleSamples);
// DashboardPixelPattern: 24×12 cells per region; every structured (therefore every matching) region has at least seven.
const maxCells = 24 * 12, structuredMin = 7;
const matched = s => s?.Verdict === 'match' && s.Stable === true && int(s.ConsecutiveMatches,4) !== null &&
  sample(s) >= s.ConsecutiveMatches && int(s.BothZero,0,sample(s)-s.ConsecutiveMatches) !== null && int(s.SidebarMax,structuredMin,maxCells) !== null && int(s.ContentMax,structuredMin,maxCells) !== null;
const untouched = s => s?.Verdict === 'not-reached' && s.Stable === false && sample(s) === 0;
const mismatch = s => s?.Verdict === 'eligible-mismatch' && s.Stable === false && sample(s) >= 4;
const allZero = s => mismatch(s) && sample(s) >= 20 && s.BothZero === sample(s) && s.SidebarMax === 0 && s.ContentMax === 0 && s.ConsecutiveMatches === 0;
const fourVersion = v => typeof v === 'string' && /^\d{1,5}(\.\d{1,5}){3}$/.test(v) && v.split('.').every(x=>Number(x)<=65535) ? v : null;

// Cross-check the decoded category against fields emitted by the *same* capture. Keep this proof in memory only.
function captureProof(b) {
  if (b?.CaptureState === 'not-attempted' && b.CaptureAttempts === 0 && b.NativeCompletion === 'not-started' &&
      b.Preview === 'not-sampled' && b.EncodedBytes === null && b.PreviewSidebarCells === null && b.PreviewContentCells === null) return 'untaken';
  if (b?.CaptureState !== 'completed' || b.CaptureAttempts !== 1 || b.NativeCompletion !== 'completed' ||
      int(b.EncodedBytes,58,8*1024*1024) === null) return null; // Signature + IHDR + nonempty IDAT + IEND, up to PreviewBuffer.Limit.
  const l = int(b.PreviewSidebarCells,0,maxCells), r = int(b.PreviewContentCells,0,maxCells);
  if (l === null || r === null) return null;
  // Counts alone cannot prove a weighted match; they can disprove a claimed BoundaryRules.Classify result.
  let possible;
  switch (b.Preview) {
    case 'match': possible = l >= structuredMin && r >= structuredMin; break;
    case 'zero': possible = l === 0 && r === 0; break;
    case 'partial': possible = (l === 0) !== (r === 0) || (l > 0 && r > 0 && Math.max(l,r) >= structuredMin); break;
    case 'other': possible = l > 0 && r > 0; break;
    default: return null;
  }
  return possible ? 'scored' : null;
}

// Positive DIPs -> physical pixels, matching .NET Math.Round (midpoints to even).
function physical(dip, dpi) {
  const p = dip * (dpi/96), low = Math.floor(p);
  return p-low === 0.5 && low%2 === 0 ? low : Math.round(p);
}

// Compare mapped coordinates only inside this process. Neither origins nor the runtime version leave the guest.
function geometry(g) {
  if (!g) return null;
  const {ClientWidth:w, ClientHeight:h, ViewX:x, ViewY:y, ViewWidth:vw, ViewHeight:vh, DpiX:dx, DpiY:dy, ZoomMilli:z} = g;
  if ([int(w,1,4096),int(h,1,4096),int(x),int(y),int(vw,1,4096),int(vh,1,4096),int(dx,96,384),int(dy,96,384)].includes(null) ||
      x+vw>w || y+vh>h || vw*vh>4000000 || z!==1000) return null;
  // OwnedDashboardPixels and BoundaryGeometry.TryMap: equality across processes cannot fix a viewport that clips either ROI.
  const wide = w/(dx/96) > 900;
  if (w < physical(540,dx) || h < physical(275,dy) || x > physical(1,dx) || y > physical(62,dy) ||
      x+vw < physical(wide ? 560 : 344,dx) || y+vh < physical(wide ? 245 : 215,dy)) return null;
  return [w,h,x,y,vw,vh,dx,dy,z];
}

export function observe(role, launch, raw) {
  const r = raw?.scenario === 'diag-boundary-'+role && raw.diagnosticOnly === true ? raw : null;
  const b = r?.boundaryProbe?.Role === role ? r.boundaryProbe : null;
  const proof = captureProof(b);
  const v = r?.visualEvidence, x = v?.Reopened;
  const process = pick(launch?.state,['exited','deadline','not-run','process-error']) ?? 'not-recorded';
  const code = signedExit(launch?.exitCode), app = signedExit(r?.appExitCode);
  const a = {
    process, clean:flag(launch?.clean), exit:code===null?'unavailable':code===0?'zero':code===1?'one':'other',
    raw:pick(r?.status,['failed','passed','not_verified']), dispatcherFault:appFault(r?.firstDispatcherException),
    nonzeroAppExit:app===null?null:app!==0,
    original:'incomplete', startupStable:flag(v?.Startup?.Stable), passive:pick(x?.Verdict,['not-reached','not-verified','eligible-mismatch','match','sampling','interrupted']),
    eligibleSamples:sample(x), zeroSamples:int(x?.BothZero), sidebarMax:int(x?.SidebarMax), contentMax:int(x?.ContentMax),
    trigger:pick(b?.Trigger,['not-reached','startup-reference','passive-match','mixed-mismatch','latched-zero']),
    attempts:int(b?.CaptureAttempts,0,1), capture:pick(b?.CaptureState,['not-attempted','completed','timeout','fault','limit','invalid-image','ineligible','stale']),
    before:pixels(b?.Before), preview:pixels(b?.Preview), after:pixels(b?.After), guards:flag(b?.GuardsVerified)
  };
  const cleanExit = process === 'exited' && a.clean === true;
  const envelope = cleanExit && a.raw !== null && code === (a.raw === 'passed' ? 0 : 1);
  const fault = a.dispatcherFault === true || a.nonzeroAppExit === true;
  // A real dispatcher/nonzero app exit remains visible even if the app faulted before it created the probe.
  if (cleanExit && r && fault) a.original = 'app-fault';
  else if (envelope && a.raw === 'not_verified') a.original = 'not-verified';
  else if (envelope && a.dispatcherFault === false && a.nonzeroAppExit === false && b?.FreshProfile === true &&
      b.StartupProfileVerified === true && r.rendererRequested === 'production-default' && r.rendererFallbackRequested === false &&
      v?.SyntheticControlsPassed === true && matched(v.Startup) && untouched(v.Hardware) && untouched(v.Returned)) {
    const events = [v.TrayEventsSent,v.NativeOpenRequests,v.NativeAttachments,v.NativeReadyEvents];
    if (role === 'reopen' && b.ReplacementProfileVerified === true && events.every(n=>n===1) && v.LifecycleOrdered === true &&
        v.OwnerVisibleAtAttachment === true && v.RequestedRoute === 'overview' && v.ReadyRoute === 'overview') {
      if (v.Stage === 'passive reopened Overview' && a.raw === 'failed' && a.trigger === 'latched-zero' && allZero(x)) a.original='original-blank';
      else if (v.Stage === 'passive reopened Overview' && a.raw === 'failed' && a.trigger === 'mixed-mismatch' && mismatch(x) && !allZero(x)) a.original='mixed-mismatch';
      else if (v.Stage === 'completed' && a.raw === 'passed' && a.trigger === 'passive-match' && matched(x) && proof==='untaken' && [a.before,a.preview,a.after].every(p=>p==='not-sampled')) a.original='passive-match';
    } else if (role === 'calibration' && v.Stage === 'completed' && b.ReplacementProfileVerified === false && a.raw === 'passed' &&
        a.trigger === 'startup-reference' && events.every(n=>n===0) && untouched(x) && a.guards === true &&
        proof==='scored' && [a.before,a.preview,a.after].every(p=>p==='match')) a.original='positive-control';
  }
  return {a, captureProof:proof, sealed:envelope && (!!b || fault), geometry:geometry(b?.Geometry), runtime:fourVersion(b?.RuntimeVersion)};
}

export function decide(first, second, sameBuild) {
  const a=first.a, b=second.a;
  const sameGeometry=first.geometry && second.geometry ? first.geometry.every((n,i)=>n===second.geometry[i]) : null;
  const sameRuntime=first.runtime && second.runtime ? first.runtime===second.runtime : null;
  let outcome='original-unavailable';
  if(a.original==='app-fault'||b.original==='app-fault') outcome='app-fault';
  else if(a.original==='passive-match') outcome='no-first-slot-reproduction';
  else if(a.original==='mixed-mismatch') outcome='original-mixed-mismatch';
  else if(a.original==='original-blank') {
    // All boundary interpretations require an independently positive startup and the registered coordinate/runtime match.
    if(sameBuild===false) outcome='calibration-mismatch';
    else if(b.original!=='positive-control') outcome='calibration-unavailable';
    else if(sameBuild!==true||sameGeometry!==true||sameRuntime!==true) outcome='calibration-mismatch';
    else if(a.guards!==true) outcome='probe-unverified';
    else if(a.before==='match' && first.captureProof==='untaken' && a.after==='not-sampled') outcome='screen-changed';
    else if(a.before!=='zero' || first.captureProof!=='scored') outcome='probe-unverified';
    else if(a.after==='match') outcome='screen-changed';
    else if(a.after!=='zero') outcome='probe-unverified';
    else if(a.preview==='match') outcome='preview-present-screen-absent';
    else if(a.preview==='zero') outcome='both-landmarks-absent';
    else outcome='other-frame';
  }
  return {outcome, payloadMatched:flag(sameBuild), geometryMatched:sameGeometry, runtimeMatched:sameRuntime, reopen:a, calibration:b};
}

function readRaw(file) {
  try {
    const stat=fs.lstatSync(file);
    if(!stat.isFile() || stat.size<2 || stat.size>1048576) return null;
    return JSON.parse(fs.readFileSync(file,'utf8'));
  } catch { return null; }
}
const exclusive=(file,value)=>fs.writeFileSync(file,JSON.stringify(value,null,2)+'\n',{flag:'wx',mode:0o600});

export function runOriginal(root, fingerprint, launch) {
  fs.mkdirSync(root); // Exclusive even on concurrent invocation. Never adopt an existing observation.
  const build=fingerprint();
  if(typeof build!=='string' || !/^[0-9a-f]{64}$/.test(build)) throw Error('Unavailable diagnostic build.');
  const run=role=>{
    const dir=path.join(root,role);
    fs.mkdirSync(dir); fs.mkdirSync(path.join(dir,'private'));
    let process;
    try { process=launch(role,dir); } catch { process={state:'process-error',clean:false}; }
    const report=observe(role,process,readRaw(path.join(dir,'observed','tray-lifecycle.json')));
    // "wx" commits this first observation before any later process; decisions use this in-memory copy, never reread the raw file.
    exclusive(path.join(dir,'sealed.json'),report.a);
    return report;
  };
  const first=run('reopen');
  let sameBuild=null, second=observe('calibration',{state:'not-run'},null);
  if(first.sealed && (sameBuild=fingerprint()===build)) {
    second=run('calibration');
    sameBuild=fingerprint()===build;
  }
  const result=decide(first,second,sameBuild);
  exclusive(path.join(root,'result.json'),result);
  return result;
}

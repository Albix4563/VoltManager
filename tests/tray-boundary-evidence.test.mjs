import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import * as api from '../scripts/tray-boundary/evidence.mjs';
const sha = '1'.repeat(40), hash = 'a'.repeat(64);
const geometry = {ClientWidth:960,ClientHeight:640,ViewX:0,ViewY:32,ViewWidth:960,ViewHeight:608,DpiX:96,DpiY:96,ZoomMilli:1000};
const idle = () => ({Verdict:'not-reached',Stable:false,ConsecutiveMatches:0,EligibleSamples:0,BothZero:0,SidebarMax:null,ContentMax:null});
const good = () => ({Verdict:'match',Stable:true,ConsecutiveMatches:5,EligibleSamples:5,BothZero:0,SidebarMax:8,ContentMax:9});
const blank = () => ({Verdict:'eligible-mismatch',Stable:false,ConsecutiveMatches:0,EligibleSamples:51,BothZero:51,SidebarMax:0,ContentMax:0});
function raw(role) {
  const a=role==='reopen';
  return {scenario:'diag-boundary-'+role,diagnosticOnly:true,status:a?'failed':'passed',appExitCode:0,firstDispatcherException:null,
    rendererRequested:'production-default',rendererFallbackRequested:false, failure:'NEVER_SHARE_PRIVATE',
    visualEvidence:{Stage:a?'passive reopened Overview':'completed',SyntheticControlsPassed:true,
      TrayEventsSent:+a,NativeOpenRequests:+a,NativeAttachments:+a,NativeReadyEvents:+a,LifecycleOrdered:a,OwnerVisibleAtAttachment:a,
      RequestedRoute:a?'overview':null,ReadyRoute:a?'overview':null,Startup:good(),Reopened:a?blank():idle(),Hardware:idle(),Returned:idle()},
    boundaryProbe:{Role:role,FreshProfile:true,StartupProfileVerified:true,ReplacementProfileVerified:a,
      Trigger:a?'latched-zero':'startup-reference',Before:a?'zero':'match',After:a?'zero':'match',Preview:'match',CaptureAttempts:1,
      CaptureState:'completed',NativeCompletion:'completed',EncodedBytes:83452,PreviewSidebarCells:8,PreviewContentCells:9,
      Geometry:{...geometry},RuntimeVersion:'132.0.2999.77',GuardsVerified:true,Private:'NEVER_SHARE_PRIVATE'}};
}
const notAttempted={CaptureAttempts:0,CaptureState:'not-attempted',NativeCompletion:'not-started',
  EncodedBytes:null,PreviewSidebarCells:null,PreviewContentCells:null,Preview:'not-sampled',After:'not-sampled'};
const late=r=>Object.assign(r.boundaryProbe,notAttempted,{Before:'match'});
const started=(role,r=raw(role))=>api.observe(role,{state:'exited',clean:true,exitCode:r.status==='passed'?0:1},r);
function result(editA=()=>{},editB=()=>{},sameBuild=true) {
  const a=raw('reopen'), b=raw('calibration'); editA(a); editB(b); return api.decide(started('reopen',a),started('calibration',b),sameBuild);
}
test('only the literal Dev marker, matching pushed HEAD, and original attempt qualify',()=>{
  assert.equal(typeof api.requested,'function','the case-sensitive admission check is missing');
  const evt={ref:'refs/heads/Dev',after:sha,head_commit:{id:sha,message:'[diagnostics-only] [preview-boundary] original\nmore'}};
  assert.equal(api.requested(evt,sha,'1'),true);
  for (const [e,h,n] of [[evt,sha,'2'],[evt,'2'.repeat(40),'1'],[{...evt,ref:'refs/heads/main'},sha,'1'],
    [{...evt,head_commit:{...evt.head_commit,message:'[diagnostics-only] [Preview-boundary] original'}},sha,'1'],
    [{...evt,head_commit:{...evt.head_commit,message:'[diagnostics-only] [preview-boundary]'}},sha,'1'],
    [{...evt,head_commit:{...evt.head_commit,id:'2'.repeat(40)}},sha,'1']]) assert.equal(api.requested(e,h,n),false);
});
test('preserves the original red and distinguishes a split, two blank reads, a changed screen and mixed content',()=>{
  assert.equal(typeof api.decide,'function','the calibrated original-result interpreter is missing');
  const split=result();
  assert.equal(split.outcome,'preview-present-screen-absent'); assert.equal(split.reopen.raw,'failed'); assert.equal(split.reopen.zeroSamples,51);
  assert.equal(result(r=>Object.assign(r.boundaryProbe,{Preview:'zero',PreviewSidebarCells:0,PreviewContentCells:0})).outcome,'both-landmarks-absent');
  assert.equal(result(r=>r.boundaryProbe.After='match').outcome,'screen-changed');
  assert.equal(result(r=>Object.assign(r.boundaryProbe,{Preview:'partial',PreviewSidebarCells:0})).outcome,'other-frame');
  assert.equal(result(late).outcome,'screen-changed');
  assert.equal(result(r=>{late(r);r.boundaryProbe.GuardsVerified=false;}).outcome,'probe-unverified');
  assert.equal(split.calibration.raw,'passed');
  assert.doesNotMatch(JSON.stringify(split),/NEVER_SHARE_PRIVATE|132\.0\.2999\.77|"ViewX"|Geometry"|RuntimeVersion|nativeCompletion|encodedBytes|previewSidebarCells|previewContentCells|captureProof/i);
});
test('neither arm can certify a split from missing, timed-out or contradictory native scoring evidence',()=>{
  const invalid=[
    {NativeCompletion:'pending-at-deadline',EncodedBytes:0,PreviewSidebarCells:0,PreviewContentCells:0},
    ...['not-started','pending-at-deadline','faulted','cancelled','success',null].map(NativeCompletion=>({NativeCompletion})),
    {CaptureState:'timeout',NativeCompletion:'completed'},{CaptureState:'fault',NativeCompletion:'faulted'},
    ...[-1,0,17,8*1024*1024+1,174.5,'100',null].map(EncodedBytes=>({EncodedBytes})),
    ...[0,6,-1,289,7.5,'8',null].flatMap(n=>[{PreviewSidebarCells:n},{PreviewContentCells:n}]),
    ...['NativeCompletion','EncodedBytes','PreviewSidebarCells','PreviewContentCells'].map(key=>({[key]:undefined})),
  ];
  for (const overrides of invalid) {
    const mutate=r=>Object.assign(r.boundaryProbe,overrides);
    const primary=result(mutate), calibration=result(undefined,mutate);
    assert.equal(primary.outcome,'probe-unverified',JSON.stringify(overrides));
    assert.equal(calibration.outcome,'calibration-unavailable',JSON.stringify(overrides));
    for (const observed of [primary,calibration]) {
      assert.equal(observed.reopen.original,'original-blank'); assert.equal(observed.reopen.raw,'failed');
    }
    assert.equal(result(r=>{r.boundaryProbe.After='match';mutate(r);}).outcome,'probe-unverified');
    assert.equal(result(late,mutate).outcome,'calibration-unavailable');
  }
  const limits=r=>Object.assign(r.boundaryProbe,{EncodedBytes:8*1024*1024,PreviewSidebarCells:7,PreviewContentCells:288});
  assert.equal(result(limits,limits).outcome,'preview-present-screen-absent');
});
test('only possible decoded landmark counts support each reported preview category',()=>{
  for (const [preview,left,right,want] of [
    ['zero',0,0,'both-landmarks-absent'],['zero',0,1,'probe-unverified'],['zero',2,0,'probe-unverified'],
    ['match',0,0,'probe-unverified'],['match',6,8,'probe-unverified'],
    ['partial',0,4,'other-frame'],['partial',3,0,'other-frame'],['partial',4,8,'other-frame'],
    ['partial',0,0,'probe-unverified'],['partial',2,4,'probe-unverified'],
    ['other',2,4,'other-frame'],['other',8,9,'other-frame'],['other',0,4,'probe-unverified'],['other',0,0,'probe-unverified'],
  ]) assert.equal(result(r=>Object.assign(r.boundaryProbe,{Preview:preview,PreviewSidebarCells:left,PreviewContentCells:right})).outcome,want);
  for(const overrides of [{NativeCompletion:'completed'},{NativeCompletion:undefined},{EncodedBytes:8192},{PreviewSidebarCells:0},{PreviewContentCells:0}]) {
    const observed=result(r=>{late(r);Object.assign(r.boundaryProbe,overrides);});
    assert.equal(observed.outcome,'probe-unverified'); assert.equal(observed.reopen.original,'original-blank');
  }
});
test('identical geometry must still register both scored regions, including midpoint-to-even DPI mapping',()=>{
  const check=(g,want)=>{
    const edit=r=>Object.assign(r.boundaryProbe.Geometry,g);
    assert.equal(result(edit,edit).outcome,want,JSON.stringify(g));
    if(want==='calibration-mismatch') assert.equal(result(r=>{late(r);edit(r);},edit).outcome,want);
  };
  check({ClientWidth:539,ViewWidth:539},'calibration-mismatch');
  check({ClientHeight:274,ViewHeight:242},'calibration-mismatch');
  check({ClientWidth:4097},'calibration-mismatch');
  check({ViewX:2,ViewWidth:958},'calibration-mismatch'); // Sidebar begins at physical x=1.
  check({ViewY:63,ViewHeight:577},'calibration-mismatch'); // Title begins at physical y=62.
  check({ViewWidth:559},'calibration-mismatch'); // Last physical title column lies beyond viewport.
  check({ViewHeight:212},'calibration-mismatch'); // 32+212 falls one row short of the wide nav bottom.
  check({ClientWidth:900,ViewWidth:344,ViewHeight:183},'preview-present-screen-absent');
  check({ClientWidth:901,ViewWidth:344,ViewHeight:183},'calibration-mismatch');
  check({ClientWidth:1600,ClientHeight:800,ViewX:2,ViewY:78,ViewWidth:1550,ViewHeight:700,DpiX:240,DpiY:120},'preview-present-screen-absent');
  check({ClientWidth:1600,ClientHeight:800,ViewX:3,ViewY:78,ViewWidth:1550,ViewHeight:700,DpiX:240,DpiY:120},'calibration-mismatch');
});
test('never infers the boundary from an incomplete original, dirty launch, unsafe capture or mismatched startup control',()=>{
  assert.equal(typeof api.observe,'function','the original-result allowlist is missing');
  const editsA=[r=>r.visualEvidence.Startup.SidebarMax=6,r=>r.visualEvidence.Startup.ContentMax=289,r=>r.visualEvidence.Stage='single routed tray entry and native readiness',r=>r.status='passed',r=>r.visualEvidence.Reopened.BothZero--,r=>r.visualEvidence.Reopened.SidebarMax=2,
    r=>Object.assign(r.visualEvidence.Reopened,{EligibleSamples:19,BothZero:19}),r=>r.visualEvidence.NativeOpenRequests=2,
    r=>r.visualEvidence.Startup.Stable=false,r=>r.rendererFallbackRequested=true,r=>r.boundaryProbe.ReplacementProfileVerified=false,
    r=>r.boundaryProbe.GuardsVerified=false,r=>r.boundaryProbe.CaptureAttempts=2,r=>r.boundaryProbe.CaptureState='timeout',
    r=>r.boundaryProbe.Geometry.ViewWidth=0,r=>r.boundaryProbe.Geometry=null,r=>r.boundaryProbe.RuntimeVersion=null,r=>r.boundaryProbe.Role='calibration'];
  const positive=['preview-present-screen-absent','both-landmarks-absent','screen-changed'];
  for(const edit of editsA) assert.ok(!positive.includes(result(edit).outcome));
  const editsB=[r=>r.visualEvidence.Startup.ContentMax=6,r=>r.visualEvidence.Startup.SidebarMax=289,r=>r.visualEvidence.Stage='startup calibration',r=>r.visualEvidence.Startup.BothZero=5,r=>r.visualEvidence.TrayEventsSent=1,r=>r.visualEvidence.Reopened=good(),r=>r.boundaryProbe.CaptureState='fault',
    r=>r.boundaryProbe.Before='zero',r=>r.boundaryProbe.Preview='zero',r=>r.boundaryProbe.After='zero',r=>r.boundaryProbe.FreshProfile=false,
    r=>r.boundaryProbe.Geometry.DpiX=144,r=>r.boundaryProbe.Geometry.ViewY++,r=>r.boundaryProbe.Geometry.ZoomMilli=1200,
    r=>r.boundaryProbe.RuntimeVersion='133.0.2999.77',r=>r.boundaryProbe.RuntimeVersion='NEVER_SHARE_PRIVATE'];
  for(const edit of editsB) assert.ok(!positive.includes(result(undefined,edit).outcome));
  assert.ok(!positive.includes(result(undefined,undefined,false).outcome));
  for (const [state,clean,code] of [['deadline',true,null],['exited',false,1],['exited',true,0]]) {
    const a=api.observe('reopen',{state,clean,exitCode:code},raw('reopen'));
    assert.ok(!positive.includes(api.decide(a,started('calibration'),true).outcome));
  }
});
test('no first-slot repro is not a pass and faults before obtaining a capture are not reclassified as missing pixels',()=>{
  assert.equal(typeof api.decide,'function','the original diagnostic is not reported');
  const no=result(r=>{r.status='passed';r.visualEvidence.Stage='completed';r.visualEvidence.Reopened=good();Object.assign(r.boundaryProbe,
    {...notAttempted,Trigger:'passive-match',Before:'not-sampled',GuardsVerified:false});});
  assert.equal(no.outcome,'no-first-slot-reproduction'); assert.equal(no.reopen.attempts,0);
  const a=raw('reopen'); Object.assign(a,{status:'not_verified',visualEvidence:null,boundaryProbe:null,
    appExitCode:-17333,firstDispatcherException:{Type:'NEVER_SHARE_PRIVATE',HResult:'0x80131509',Frames:['NEVER_SHARE_PRIVATE']}});
  const fault=api.decide(started('reopen',a),started('calibration'),true);
  assert.equal(fault.outcome,'app-fault'); assert.equal(fault.reopen.dispatcherFault,true);assert.equal(fault.reopen.nonzeroAppExit,true);
  assert.doesNotMatch(JSON.stringify(fault),/NEVER_SHARE_PRIVATE|80131509|17333/);
  const missing=api.decide(api.observe('reopen',{state:'exited',clean:true,exitCode:1},null),started('calibration'),true);
  assert.equal(missing.reopen.raw,null); assert.equal(missing.reopen.dispatcherFault,null);
});
test('seals original evidence before starting the startup-only process; refuses reused roots and never rereads a replaced original',t=>{
  assert.equal(typeof api.runOriginal,'function','the serial first-slot runner is missing');
  const tmp=fs.mkdtempSync(path.join(os.tmpdir(),'volt-boundary-')); t.after(()=>fs.rmSync(tmp,{recursive:true,force:true}));
  const root=path.join(tmp,'one'), calls=[];
  const launch=(role,dir)=>{
    calls.push(role);
    if(role==='calibration') {
      assert.ok(fs.existsSync(path.join(root,'reopen','sealed.json')));
      fs.writeFileSync(path.join(root,'reopen','observed','tray-lifecycle.json'),JSON.stringify({...raw('reopen'),status:'passed'}));
    }
    fs.mkdirSync(path.join(dir,'observed'));fs.writeFileSync(path.join(dir,'observed','tray-lifecycle.json'),JSON.stringify(raw(role)));
    return {state:'exited',clean:true,exitCode:role==='reopen'?1:0};
  };
  assert.equal(api.runOriginal(root,()=>hash,launch).outcome,'preview-present-screen-absent');
  assert.deepEqual(calls,['reopen','calibration']);
  assert.throws(()=>api.runOriginal(root,()=>hash,launch));assert.equal(calls.length,2);
});
test('no second process after unverified cleanup, deadline, missing original report or changed payload',t=>{
  assert.equal(typeof api.runOriginal,'function','cannot fence the calibration');
  const tmp=fs.mkdtempSync(path.join(os.tmpdir(),'volt-boundary-')); t.after(()=>fs.rmSync(tmp,{recursive:true,force:true}));
  for (const mode of ['unclean','deadline','missing','changed']) {
    const root=path.join(tmp,mode), calls=[]; let reads=0;
    const result=api.runOriginal(root,()=>mode==='changed'&&reads++>0?'b'.repeat(64):hash,(role,dir)=>{
      calls.push(role); fs.mkdirSync(path.join(dir,'observed'));if(mode!=='missing')fs.writeFileSync(path.join(dir,'observed','tray-lifecycle.json'),JSON.stringify(raw(role)));
      return {state:mode==='deadline'?'deadline':'exited',clean:mode!=='unclean',exitCode:mode==='deadline'?null:1};
    });
    assert.deepEqual(calls,['reopen']);assert.equal(result.calibration.process,'not-run');
    assert.notEqual(result.outcome,'preview-present-screen-absent');
    if(mode==='changed') assert.equal(result.outcome,'calibration-mismatch');
  }
});

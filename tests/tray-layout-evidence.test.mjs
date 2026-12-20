import test from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, score } from '../scripts/tray-layout/evidence.mjs';
const snap = ready => ({ Current:true, OwnerVisible:true, SourceIsOwner:true, Loaded:true, MeasureValid:ready, ArrangeValid:ready,
  WidthDip:ready ? 800 : 0, HeightDip:ready ? 600 : 0, Ready:ready });
const match = () => ({ Verdict:'match', Stable:true, ConsecutiveMatches:5, EligibleSamples:5,
  BothZero:0, SidebarMax:12, ContentMax:16 });
function report(arm, status='passed', ready=arm==='gated') {
  const visualEvidence = { Stage:status==='failed'?'passive reopened Overview':'completed', SyntheticControlsPassed:true, TrayEventsSent:1, NativeOpenRequests:1,
    NativeAttachments:1, NativeReadyEvents:1, LifecycleOrdered:true, OwnerVisibleAtAttachment:true,
    RequestedRoute:'overview', ReadyRoute:'overview', Startup:match(), Reopened:match(),
    Hardware:match(), Returned:match() };
  if (status === 'failed') Object.assign(visualEvidence.Reopened, {Verdict:'eligible-mismatch',
    Stable:false, ConsecutiveMatches:0, EligibleSamples:42, BothZero:42, SidebarMax:0, ContentMax:0});
  if(status==='failed') for(const phase of ['Hardware','Returned']) visualEvidence[phase]={Verdict:'not-reached',Stable:false,ConsecutiveMatches:0,EligibleSamples:0};
  return { scenario:'diag-layout-'+arm, diagnosticOnly:true, status, appExitCode:0,
    firstDispatcherException:null, rendererRequested:'production-default', rendererFallbackRequested:false,
    layoutProbe:{Arm:arm, Scope:'eligible', FreshProfile:true, StartupEnsureCount:1,
      ReopenEnsureCount:1, WaitedForLayout:arm==='gated', GateOutcome:arm==='gated'?'waited-then-ready':ready?'already-ready':'control-not-ready', GateWaitMs:1, StartupPreEnsure:snap(true),
      ReopenAtGate:snap(false), ReopenPreEnsure:snap(ready)}, visualEvidence };
}
const describeAs = (arm, r, state='exited', exit=r?.status === 'passed' ? 0 : 1) =>
  describe(arm, {state, exitCode:exit, clean:true}, r);
const pair = slot => ({ slot, order:slot<=3?'control-first':'gated-first', build:'a'.repeat(64), image:'win25:20261201.1.0',
  control:describeAs('control',report('control','failed')), gated:describeAs('gated',report('gated')) });
function beforeEnsure(status, firstDispatcherException, appExitCode) {
  const r=report('gated',status);
  Object.assign(r.layoutProbe,{Scope:'ineligible: missing fresh profile or unique pre-Ensure evidence',
    GateOutcome:'not-reached',GateWaitMs:null,WaitedForLayout:false,StartupEnsureCount:0,ReopenEnsureCount:0,
    StartupPreEnsure:null,ReopenAtGate:null,ReopenPreEnsure:null});
  return {...r,firstDispatcherException,appExitCode,visualEvidence:null};
}
const dispatcherRecord={Type:'REDACT_ME',HResult:'0x80131509',Frames:['REDACT_ME.Frame']};
for(const [name,status,exception,code,wantDispatcher,wantNonzero] of [
  ['dispatcher exception','failed',dispatcherRecord,null,true,null],
  ['nonzero exit','failed',null,-123456789,false,true],
  ['nonzero exit with not_verified raw status','not_verified',null,-123456789,false,true],
  ['both app faults','failed',dispatcherRecord,-123456789,true,true]
]) test(`an ineligible pre-Ensure probe does not hide ${name}`, () => {
  const a=describeAs('gated',beforeEnsure(status,exception,code));
  assert.equal(a.outcome,'other-failure');
  assert.deepEqual([a.scope,a.dispatcherFault,a.nonzeroAppExit],['ineligible',wantDispatcher,wantNonzero]);
  assert.doesNotMatch(JSON.stringify(a),/REDACT_ME|80131509|123456789/);
});
test('no desktop is ineligible, not an app fault; a missing raw report is still incomplete', () => {
  const r=beforeEnsure('not_verified',null,null); r.layoutProbe.FreshProfile=false;
  const a=describeAs('gated',r), missing=describeAs('gated',null);
  assert.deepEqual([a.outcome,a.scope,a.dispatcherFault,a.nonzeroAppExit],['ineligible','ineligible',false,null]);
  assert.deepEqual([missing.outcome,missing.scope,missing.dispatcherFault,missing.nonzeroAppExit],['incomplete','unknown',null,null]);
});
test('malformed fault records and out-of-contract exit values are not proof of an app failure', () => {
  for(const [exception,code] of [[{},'1'],['REDACT_ME',4294967296]]) {
    const a=describeAs('gated',beforeEnsure('not_verified',exception,code));
    assert.deepEqual([a.outcome,a.dispatcherFault,a.nonzeroAppExit],['ineligible',null,null]);
  }
});
test('the published pair and job summary identify pre-Ensure app faults without their raw details', t => {
  const tmp=fs.mkdtempSync(path.join(os.tmpdir(),'volt-layout-report-')); t.after(()=>fs.rmSync(tmp,{recursive:true,force:true}));
  const env={...process.env,RUNNER_TEMP:tmp,GITHUB_RUN_ID:'717',GITHUB_RUN_ATTEMPT:'1',GITHUB_SHA:'a'.repeat(40),
    GITHUB_SERVER_URL:'',GITHUB_STEP_SUMMARY:'',ImageOS:'win25',ImageVersion:'20261201.1.0'};
  const cli=fileURLToPath(new URL('../scripts/tray-layout/evidence.mjs',import.meta.url));
  const run=(...args)=>execFileSync(process.execPath,[cli,...args],{cwd:tmp,env,encoding:'utf8'});
  const arm=path.join(tmp,'volt-layout-717-1','gated');
  fs.mkdirSync(path.join(arm,'observed'),{recursive:true});
  fs.writeFileSync(path.join(arm,'launch.json'),JSON.stringify({position:2,state:'exited',exitCode:1,clean:true}));
  fs.writeFileSync(path.join(arm,'observed','tray-lifecycle.json'),JSON.stringify(beforeEnsure('failed',dispatcherRecord,-123456789)));
  assert.match(run('pair','1'),/A incomplete; B other-failure/);
  const artifact=fs.readFileSync(path.join(tmp,'volt-layout-share','pair-1.json'),'utf8');
  fs.renameSync(path.join(tmp,'volt-layout-share'),path.join(tmp,'volt-layout-download'));
  const summary=run('summary'), row=summary.split('\n').find(line=>line.startsWith('Pair 1 |'));
  assert.match(row,/dispatcher fault/); assert.match(row,/nonzero app exit/); assert.match(row,/layout ineligible/);
  assert.match(summary,/0\/6 eligible pairs; 0\/6 gated passes/);
  assert.doesNotMatch(artifact+summary,/REDACT_ME|80131509|123456789/);
});
test('only an ordered, eligible zero/zero passive landmark failure with full-sample zero coverage is a reproduced blank', () => {
  assert.equal(typeof describe,'function','missing diagnostic classifier');
  assert.equal(describeAs('control',report('control','failed')).outcome,'blank-unready');
  assert.equal(describeAs('control',report('control','failed',true)).outcome,'blank-ready');
  for (const change of [r=>r.visualEvidence.Reopened.BothZero--, r=>r.visualEvidence.Reopened.ContentMax=1,
    r=>Object.assign(r.visualEvidence.Reopened,{EligibleSamples:19,BothZero:19}),
    r=>r.visualEvidence.NativeOpenRequests=2, r=>r.firstDispatcherException={Kind:'REDACT_ME'},
    r=>r.layoutProbe.Scope='ineligible: REDACT_ME', r=>r.layoutProbe.ReopenPreEnsure=null,
    r=>r.layoutProbe.ReopenPreEnsure.Ready=true, r=>r.scenario='wrong-arm',
    r=>r.visualEvidence.Startup.Stable=false]) {
    const r=report('control','failed'); change(r);
    const description=describeAs('control',r);
    assert.ok(!description.outcome.startsWith('blank')); assert.ok(!JSON.stringify(description).includes('REDACT_ME'));
  }
});
test('a process exit, missing gate or ready DOM is not a green gated arm; raw harness data never escapes', () => {
  assert.equal(typeof describe,'function','missing diagnostic classifier');
  const r=report('gated'); r.failure='REDACT_ME'; r.visualEvidence.secret='REDACT_ME';
  assert.equal(describeAs('gated',r).outcome,'pass');
  assert.ok(!JSON.stringify(describeAs('gated',r)).includes('REDACT_ME'));
  for(const change of [r=>r.layoutProbe.ReopenPreEnsure=snap(false), r=>r.layoutProbe.ReopenEnsureCount=0,
    r=>r.layoutProbe.FreshProfile=false,r=>r.rendererFallbackRequested=true,
    r=>r.visualEvidence.Hardware.ConsecutiveMatches=1,r=>r.visualEvidence.Returned.Stable=false]) {
    const q=structuredClone(r); change(q); assert.notEqual(describeAs('gated',q).outcome,'pass');
  }
  for(const state of ['deadline','cleanup-unverified','not-run']) assert.notEqual(describeAs('gated',r,state).outcome,'pass');
  assert.notEqual(describeAs('gated',r,'exited',1).outcome,'pass');
  assert.notEqual(describeAs('gated',null).outcome,'pass');
});
test('six original matched guests, both orders, five actually exposed discordances and all six gated passes are necessary', () => {
  assert.equal(typeof score,'function','missing preregistered matrix aggregation');
  const pairs=[1,2,3,4,5,6].map(pair);
  pairs[2].control=describeAs('control',report('control'));
  assert.equal(score(pairs).verdict,'supports-mitigation');
  // Both probes may straddle a natural ready transition without any awaited intervention.
  const instant=report('gated'); instant.layoutProbe.GateOutcome='already-ready'; instant.layoutProbe.WaitedForLayout=false;
  assert.equal(describeAs('gated',instant).outcome,'pass');
  const variants=[
    p=>p.splice(3,1), p=>p[4]=p[0], p=>p[5].build='b'.repeat(64), p=>p[4].order='control-first', p=>p[1].image='win25:20261202.2.0',
    p=>p[0].control=p[2].control, p=>p[0].gated.waited=false, p=>p[0].gated=describeAs('gated',report('gated'),'deadline')
  ];
  for(const change of variants) {const p=structuredClone(pairs); change(p); assert.notEqual(score(p).verdict,'supports-mitigation');}
  pairs[2].control=describeAs('control',report('control','failed',true));
  assert.equal(score(pairs).verdict,'readiness-not-sufficient');
  const allGreen=pairs.map((p,i)=>({...p,control:describeAs('control',report('control'))}));
  assert.equal(score(allGreen).verdict,'inconclusive');
});

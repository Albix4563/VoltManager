import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {spawnSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';
import * as api from '../scripts/tray-restore/evidence.mjs';
const sha = 'a'.repeat(40), run = '12345';
const marker = '[diagnostics-only] [restore-ab] ';
const push = {ref:'refs/heads/Dev', after:sha, head_commit:{id:sha,message:marker+'original\nbody'}};
test('admits only a literal marked Dev push of this HEAD at attempt one',()=>{
  assert.equal(typeof api.requested,'function','missing admission control');
  assert.equal(api.requested(push,sha,'1'),true);
  for(const [event,h,a] of [[push,sha,'2'],[push,'b'.repeat(40),'1'],[{...push,ref:'refs/heads/dev'},sha,'1'],[{...push,after:'b'.repeat(40)},sha,'1'],
    [{...push,head_commit:{...push.head_commit,id:'b'.repeat(40)}},sha,'1'], ...[marker.toUpperCase(),marker.trim(),'x\n'+marker,16,null].map(m=>[{...push,head_commit:{id:sha,message:m}},sha,'1'])])
    assert.equal(api.requested(event,h,a),false);
});
const base = {run,attempt:'1',sha}, build='f'.repeat(64), image={os:'win25',version:'20261214.120.1'};
const proof={Started:true,FreshProfile:true,StartupProfileVerified:true,ReplacementProfileVerified:true,HardClosed:true,Disposed:true,SingleMappedEntry:true,OneOwnedReplacement:true,CurrentOverview:true,Ordered:true,Eligible:true,AppClean:true,EligibilityMs:700,RuntimeVersion:'141.0.3240.12',Geometry:{ClientWidth:960,ClientHeight:640,DpiX:96,DpiY:96}};
const screen=(Verdict,Stable,ConsecutiveMatches,EligibleSamples,BothZero,s,c)=>({Verdict,Stable,ConsecutiveMatches,EligibleSamples,BothZero,SidebarCells:s??0,ContentCells:c??0,SidebarMin:s,ContentMin:c,SidebarMax:s,ContentMax:c});
const match=()=>screen('match',true,4,4,0,9,13), zero=()=>screen('eligible-mismatch',false,0,51,51,0,0), idle=()=>screen('not-reached',false,0,0,0,null,null);
function raw(arm,outcome=arm==='modern'?'passive-zero':'live-match') {
  const pos=outcome==='live-match';
  return {scenario:'diag-restore-'+arm,diagnosticOnly:true,status:pos?'passed':'failed',appExitCode:0,firstDispatcherException:null,
    dashboardControlsLoaded:2,rendererRequested:'production-default',rendererFallbackRequested:false,failure:pos?null:'DO_NOT_SHARE',
    restoreProbe:{...structuredClone(proof),Arm:arm,SelectedPath:arm,Outcome:outcome,PassiveMs:pos?1000:15100,Private:'DO_NOT_SHARE'},
    visualEvidence:{Stage:pos?'completed':'passive reopened Overview',SyntheticControlsPassed:true,TrayEventsSent:1,LifecycleOrdered:true,
      Startup:match(),Reopened:pos?match():zero(),Hardware:pos?match():idle(),Returned:pos?match():idle()}};
}
const arm=n=>n%2?'modern':'legacy';
function row(n,edit=()=>{},ctx=base,fp=build,im=image) {const r=raw(arm(n));edit(r);return api.normalize(ctx,n,{state:'exited',clean:true,exitCode:r.status==='passed'?0:1},r,fp,im);}
const six=()=>[1,2,3,4,5,6].map(n=>row(n));
test('requires all six unique scoped first slots and all four comparisons; preserves original failed harness status',()=>{
  assert.equal(typeof api.decide,'function','missing first-slot combiner');
  const rows=six(); const good=api.decide(base,rows); assert.equal(good.outcome,'candidate-for-review'); assert.deepEqual(good.rows.map(x=>x.original),['passive-zero','live-match','passive-zero','live-match','passive-zero','live-match']);
  assert.equal(rows[0].harness,'failed'); assert.equal(rows[1].harness,'passed');
  assert.deepEqual(good.comparable,{payload:true,image:true,engine:true,geometry:true});
  for(const candidate of [rows.slice(0,5),[...rows,rows[0]],[rows[0],...rows.slice(0,5)],rows.map((r,i)=>i===0?{...r,arm:'legacy'}:r),
    rows.map((r,i)=>i===0?row(1,()=>{},{...base,sha:'b'.repeat(40)}):r),rows.map((r,i)=>i===0?row(1,()=>{},{...base,run:'1111'}):r)])
    assert.equal(api.decide(base,candidate).outcome,'inconclusive');
  for (const [k,diff] of [['payload',row(1,()=>{},base,'b'.repeat(64))],['image',row(1,()=>{},base,build,{...image,version:'20261215.120.1'})],
    ['engine',row(1,r=>r.restoreProbe.RuntimeVersion='141.0.3240.13')],['geometry',row(1,r=>r.restoreProbe.Geometry.ClientWidth++)]]) {
    const x=api.decide(base,[diff,...rows.slice(1)]); assert.equal(x.outcome,'inconclusive');assert.equal(x.comparable[k],false);
  }
  assert.doesNotMatch(JSON.stringify(rows),/DO_NOT_SHARE|141\.0\.3240|20261214\.120|ffffffffff|aaaaaaaaaa|ClientWidth|private|HResult|Frames/i);
});
test('no-repro, both blank, mixed, any missing neutral proof, absent geometry, faults or skip never promote a repair',()=>{
  assert.equal(typeof api.normalize,'function','missing allowlisted evidence interpreter');
  const invalid=[...['Started','FreshProfile','StartupProfileVerified','ReplacementProfileVerified','HardClosed','Disposed','SingleMappedEntry','OneOwnedReplacement','CurrentOverview','Ordered','Eligible','AppClean'].map(k=>r=>delete r.restoreProbe[k]),
    r=>r.status='not_verified',r=>r.visualEvidence.TrayEventsSent=2,r=>r.restoreProbe.SelectedPath='not-selected',r=>r.dashboardControlsLoaded=3,r=>r.rendererFallbackRequested=true,
    r=>r.visualEvidence.SyntheticControlsPassed=false,r=>r.visualEvidence.Startup.Stable=false,r=>r.restoreProbe.EligibilityMs=30100,r=>r.restoreProbe.PassiveMs=14900,r=>r.restoreProbe.Outcome='partial-mismatch',r=>r.restoreProbe.RuntimeVersion='unknown',r=>r.restoreProbe.Geometry.DpiY=0,
    r=>r.appExitCode=-0x4242,r=>r.firstDispatcherException={Type:'DO_NOT_SHARE',HResult:'0x01231457',Frames:['DO_NOT_SHARE']},r=>delete r.firstDispatcherException,
    r=>r.visualEvidence.Reopened.BothZero--,r=>Object.assign(r.visualEvidence.Reopened,{EligibleSamples:19,BothZero:19}),r=>r.visualEvidence.Reopened.ContentMax=1,r=>r.visualEvidence.Hardware=match(),r=>r.restoreProbe.Outcome='live-match'];
  const remainder=six().slice(1);
  for(const edit of invalid) assert.equal(api.decide(base,[row(1,edit),...remainder]).outcome,'inconclusive',String(edit));
  for(const n of [1,2]){const rows=six();rows[n-1]=row(n,r=>Object.assign(r,raw(arm(n),n===1?'live-match':'passive-zero')));assert.equal(api.decide(base,rows).outcome,'inconclusive');}
  for(const stage of ['Startup','Reopened','Hardware','Returned']) {const rows=six();rows[1]=row(2,r=>r.visualEvidence[stage].ContentCells=0);assert.equal(api.decide(base,rows).outcome,'inconclusive');}
  const withFault=row(1,r=>r.firstDispatcherException={Type:'DO_NOT_SHARE',HResult:'0x01231457',Frames:['DO_NOT_SHARE']});
  assert.equal(api.decide(base,[withFault,...remainder]).rows[0].original,'app-fault'); assert.doesNotMatch(JSON.stringify(withFault),/DO_NOT_SHARE|01231457/);
});
function classify(n,outcome,edit=()=>{}) {
  const observation=row(n,r=>{Object.assign(r,raw(arm(n),outcome));edit(r);});
  return api.decide(base,[observation]).rows[n-1].original;
}
test('either arm needs the full 900ms passive window for a live match',()=>{
  for(const n of [1,2]) assert.deepEqual([0,800,900].map(ms=>
    classify(n,'live-match',r=>r.restoreProbe.PassiveMs=ms)),['incomplete','incomplete','live-match'],arm(n));
});
test('either arm needs ordered visual evidence as well as an ordered probe',()=>{
  for(const n of [1,2]) for(const edit of [r=>r.visualEvidence.LifecycleOrdered=false,r=>delete r.visualEvidence.LifecycleOrdered]) {
    assert.equal(classify(n,undefined,edit),'incomplete',arm(n));
  }
});
test('a passed original has null failure; a failed original has nonempty failure text',()=>{
  for(const n of [1,2]) {
    for(const edit of [r=>r.failure='DO_NOT_SHARE',r=>delete r.failure])
      assert.equal(classify(n,'live-match',edit),'incomplete',arm(n));
    for(const edit of [r=>r.failure=null,r=>r.failure='',r=>delete r.failure])
      assert.equal(classify(n,'passive-zero',edit),'incomplete',arm(n));
    assert.equal(classify(n,'passive-zero',r=>r.status='not_verified'),'not-verified');
    assert.equal(classify(n,'partial-mismatch',r=>r.visualEvidence.Reopened=screen('eligible-mismatch',false,0,51,0,3,2)),'partial-mismatch');
  }
});
test('matched screens require both landmark minima to qualify only if every eligible sample matched',()=>{
  for(const n of [1,2]) for(const stage of ['Startup','Reopened','Hardware','Returned']) {
    for(const key of ['SidebarMin','ContentMin']) {
      const setMin=v=>r=>r.visualEvidence[stage][key]=v;
      assert.equal(classify(n,'live-match',setMin(6)),'incomplete',arm(n)+' '+stage+' '+key);
      assert.equal(classify(n,'live-match',setMin(7)),'live-match');
    }
    assert.equal(classify(n,'live-match',r=>Object.assign(r.visualEvidence[stage],
      {EligibleSamples:5,BothZero:1,SidebarMin:0,ContentMin:0})),'live-match'); // One earlier blank, four final matches.
  }
});
test('launcher refuses reused work areas, fingerprints both sides and does not retry rejected/unclean launches',t=>{
  assert.equal(typeof api.runOnce,'function','single-launch fence missing');
  const tmp=fs.mkdtempSync(path.join(os.tmpdir(),'volt-restore-')); t.after(()=>fs.rmSync(tmp,{recursive:true,force:true}));
  let calls=0; const invoke=()=>{calls++;return {state:'exited',exitCode:1,clean:true};};
  const root=path.join(tmp,'one'); api.runOnce(root,()=>build,invoke); assert.throws(()=>api.runOnce(root,()=>build,invoke));assert.equal(calls,1);
  for(const result of [{state:'deadline',clean:true},{state:'exited',clean:false,exitCode:1},{state:'exited',clean:true,exitCode:97}]) {
    let n=0; assert.throws(()=>api.runOnce(path.join(tmp,'bad-'+calls++),()=>build,()=>{n++;return result;}));assert.equal(n,1);
  }
  let reads=0,n=0; assert.throws(()=>api.runOnce(path.join(tmp,'changed'),()=>reads++?'b'.repeat(64):build,()=>{n++;return invoke();})); assert.equal(n,1);
  assert.throws(()=>api.normalize(base,1,{state:'exited',clean:true,exitCode:0},raw('modern'),build,image));
});

test('geometry uses the same physical-pixel rounding as the owned GDI sampler',()=>{
  const rows=[1,2,3,4,5,6].map(n=>row(n,r=>Object.assign(r.restoreProbe.Geometry,{ClientHeight:412,DpiY:144})));
  assert.equal(api.decide(base,rows).outcome,'candidate-for-review'); // 275 DIPs ×1.5 = 412.5 → 412 in .NET.
  const clipped=[1,2,3,4,5,6].map(n=>row(n,r=>Object.assign(r.restoreProbe.Geometry,{ClientHeight:411,DpiY:144})));
  assert.equal(api.decide(base,clipped).outcome,'inconclusive');
});

test('actual report entry point reads only per-slot sealed artifacts; a failed/partial download cannot reuse earlier successes',t=>{
  const tmp=fs.mkdtempSync(path.join(os.tmpdir(),'volt-report-')); t.after(()=>fs.rmSync(tmp,{recursive:true,force:true}));
  const exec=(cmd,args,opts={})=>{const p=spawnSync(cmd,args,{cwd:tmp,encoding:'utf8',timeout:15000,...opts});assert.equal(p.status,0,p.stderr);return p.stdout;};
  const git=(...args)=>exec('git',['-c','user.name=Synthetic','-c','user.email=synthetic@invalid.test','-c','commit.gpgsign=false','-c',`core.hooksPath=${path.join(tmp,'no-hooks')}`,...args]);
  git('init','-q','-b','Dev');git('commit','--allow-empty','-qm',marker+'synthetic');const head=git('rev-parse','HEAD').trim(),ctx={...base,sha:head};
  const event=path.join(tmp,'event.json'), summary=path.join(tmp,'summary.md'), downloads=path.join(tmp,`volt-restore-report-${run}-1`);fs.mkdirSync(downloads);
  fs.writeFileSync(event,JSON.stringify({...push,after:head,head_commit:{id:head,message:marker+'synthetic'}}));
  const env={...process.env,GITHUB_ACTIONS:'true',RUNNER_ENVIRONMENT:'github-hosted',GITHUB_EVENT_NAME:'push',GITHUB_REF:push.ref,GITHUB_SHA:head,GITHUB_RUN_ID:run,GITHUB_RUN_ATTEMPT:'1',RUNNER_TEMP:tmp,GITHUB_EVENT_PATH:event,GITHUB_STEP_SUMMARY:summary};
  const script=fileURLToPath(new URL('../scripts/tray-restore/workflow.mjs',import.meta.url));
  const runReport=outcome=>{fs.writeFileSync(summary,'');exec(process.execPath,[script,'summary'],{env:{...env,DOWNLOAD_OUTCOME:outcome}});return fs.readFileSync(summary,'utf8');};
  for(const n of [1,2,3,4,5,6]){const dir=path.join(downloads,`restore-slot-${run}-1-${n}`);fs.mkdirSync(dir);fs.writeFileSync(path.join(dir,'observation.json'),JSON.stringify(row(n,()=>{},ctx)));}
  assert.match(runReport('success'),/Candidate for a separately reviewed fix/);
  const absent=runReport('failure');assert.match(absent,/Inconclusive/);assert.equal(absent.match(/\| missing \| missing/g)?.length,6);
  fs.mkdirSync(path.join(downloads,'unexpected'));assert.match(runReport('success'),/Inconclusive/);
});

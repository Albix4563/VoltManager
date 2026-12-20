import fs from 'node:fs';
import path from 'node:path';
import {spawnSync} from 'node:child_process';
import {fingerprint} from '../tray-layout/evidence.mjs';
import {armOf,decide,marker,normalize,readJson,requested,runOnce,slots,writeNew} from './evidence.mjs';

const env=process.env, ctx={run:env.GITHUB_RUN_ID,attempt:env.GITHUB_RUN_ATTEMPT,sha:env.GITHUB_SHA};
try {
  if(env.GITHUB_ACTIONS!=='true'||env.RUNNER_ENVIRONMENT!=='github-hosted'||env.GITHUB_EVENT_NAME!=='push'||env.GITHUB_REF!=='refs/heads/Dev'||
    !/^\d{1,25}$/.test(ctx.run??'')||!env.RUNNER_TEMP||!requested(readJson(env.GITHUB_EVENT_PATH),ctx.sha,ctx.attempt)) throw Error('Wrong diagnostic context.');
  const git=(...args)=>{const p=spawnSync('git',args,{encoding:'utf8',timeout:5000,windowsHide:true});if(p.status!==0)throw Error('Missing checkout.');return p.stdout;};
  if(git('rev-parse','HEAD').trimEnd()!==ctx.sha||!git('log','-1','--format=%B').startsWith(marker))throw Error('Mismatched checkout.');
  const command=process.argv[2], prefix=`restore-slot-${ctx.run}-${ctx.attempt}-`;
  if(command==='summary') {
    const dir=path.join(env.RUNNER_TEMP,`volt-restore-report-${ctx.run}-${ctx.attempt}`);
    let rows=[];
    if(env.DOWNLOAD_OUTCOME==='success'&&fs.existsSync(dir)) {
      rows=fs.readdirSync(dir,{withFileTypes:true}).map(d=>{
        const n=slots.find(n=>d.name===prefix+n); // No merged or ambiguous filenames; never read unknown artifacts.
        const r=n&&d.isDirectory()?readJson(path.join(dir,d.name,'observation.json')):null;
        return r?.slot===n?r:null;
      });
    }
    const d=decide(ctx,rows), label=v=>v===true?'yes':v===false?'no':'unavailable';
    const lines=['## Original first-slot tray restore A/B',d.outcome==='candidate-for-review'
      ? '**Candidate for a separately reviewed fix.** All three modern originals were sustained 0/0; all three legacy originals visibly reopened and changed to Hardware and back. This compares two complete paths; it does not identify a specific message or release a fix.'
      : '**Inconclusive. Stop here.** Missing, mixed, unverified or non-reproducing originals do not authorize a fix.',
      '',`Same deployed payload / hosted image / engine / client geometry: ${Object.values(d.comparable).map(label).join(' / ')}.`,
      '', 'First slot | Original | Harness | Both-zero / eligible reopen samples','---|---|---|---'];
    for(const r of d.rows)lines.push(`${r.slot} (${r.arm}) | ${r.original} | ${r.harness??'missing'} | ${r.zeros??'?'} / ${r.eligible??'?'}`);
    lines.push('','No retry, repair, package or release. The five mandatory tray checks run independently in Release → verify.');
    const summary=lines.join('\n')+'\n';fs.appendFileSync(env.GITHUB_STEP_SUMMARY,summary);console.log(summary);
  } else {
    const n=Number(env.RESTORE_SLOT), arm=armOf(n);
    if(process.platform!=='win32'||env.RUNNER_OS!=='Windows'||String(n)!==env.RESTORE_SLOT||!arm||env.RESTORE_ARM!==arm)throw Error('Refusing unregistered launch.');
    const root=path.join(env.RUNNER_TEMP,`volt-restore-${ctx.run}-${ctx.attempt}-${n}`);
    if(command==='launch') {
      const build=path.resolve('tests/VoltManager.WindowsHarness/bin/Release/net8.0-windows/win-x64');
      runOnce(root,()=>fingerprint(build),(work,observed)=>{
        const p=spawnSync('pwsh',['-NoLogo','-NoProfile','-NonInteractive','-File',path.resolve('scripts/tray-restore/Run-Original.ps1'),
          '-Arm',arm,'-Exe',path.join(build,'VoltManager.WindowsHarness.exe'),'-OutputPath',observed],{
          env:{...env,RUNNER_TEMP:work},encoding:'utf8',timeout:135000,maxBuffer:16384,windowsHide:true});
        if(p.status!==0) throw Error('Bounded launch failed.');
        return JSON.parse(p.stdout); // No child streams or error text are copied to shared logs.
      });
    } else if(command==='normalize') {
      const work=path.join(root,'private'), launch=readJson(path.join(work,'launch.json'));
      const row=normalize(ctx,n,launch,readJson(path.join(work,'observed','tray-lifecycle.json')),launch?.build,{os:env.ImageOS,version:env.ImageVersion});
      writeNew(path.join(root,'observation.json'),row);
    } else throw Error('Unknown command.');
  }
} catch {console.error('Original diagnostic unavailable. No retry or release evidence.');process.exitCode=1;}

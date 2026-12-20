import fs from 'node:fs';
import path from 'node:path';
import {spawnSync} from 'node:child_process';
import {fingerprint} from '../tray-layout/evidence.mjs';
import {marker, requested, runOriginal} from './evidence.mjs';

const env=process.env;
try {
  if(process.platform!=='win32' || env.GITHUB_ACTIONS!=='true' || env.RUNNER_OS!=='Windows' || env.RUNNER_ENVIRONMENT!=='github-hosted' ||
      env.GITHUB_EVENT_NAME!=='push' || env.GITHUB_REF!=='refs/heads/Dev' || !/^\d{1,25}$/.test(env.GITHUB_RUN_ID??'') ||
      !env.RUNNER_TEMP || !env.GITHUB_STEP_SUMMARY || !requested(JSON.parse(fs.readFileSync(env.GITHUB_EVENT_PATH,'utf8')),env.GITHUB_SHA,env.GITHUB_RUN_ATTEMPT)) {
    throw Error('Not the original marked hosted Dev push.');
  }
  const git=(...args)=>{
    const p=spawnSync('git',args,{encoding:'utf8',timeout:5000,windowsHide:true});
    if(p.status!==0) throw Error('Cannot verify checkout.');
    return p.stdout;
  };
  if(git('rev-parse','HEAD').trimEnd()!==env.GITHUB_SHA || !git('log','-1','--format=%B').startsWith(marker)) throw Error('Wrong diagnostic checkout.');
  const build=path.resolve('tests/VoltManager.WindowsHarness/bin/Release/net8.0-windows/win-x64');
  const root=path.join(env.RUNNER_TEMP,'volt-boundary-'+env.GITHUB_RUN_ID+'-1');
  const result=runOriginal(root,()=>fingerprint(build),(role,dir)=>{
    const ps=spawnSync('pwsh',['-NoLogo','-NoProfile','-NonInteractive','-File',path.resolve('scripts/tray-boundary/Run-Case.ps1'),'-Role',role,
      '-Exe',path.join(build,'VoltManager.WindowsHarness.exe'),'-OutputPath',path.join(dir,'observed')],{
      env:{...env,RUNNER_TEMP:path.join(dir,'private')},encoding:'utf8',timeout:135000,maxBuffer:16384,windowsHide:true});
    // Native child console handles are not inherited. Keep even helper/PowerShell errors out of shared logs.
    if(ps.status!==0) return {state:'process-error',clean:false};
    return JSON.parse(ps.stdout);
  });
  const a=result.reopen,b=result.calibration;
  const lines=[
    '## First-slot WebView preview boundary (diagnostic only)',
    '**'+result.outcome+'**. Original reopen: '+a.original+' (harness: '+(a.raw??'missing')+'); calibration: '+b.original+' (harness: '+(b.raw??'missing')+').',
    'Reopened 0/0 samples: '+(a.zeroSamples??'unknown')+'/'+(a.eligibleSamples??'unknown')+'. Screen before / preview / screen after: '+[a.before,a.preview,a.after].map(x=>x??'unavailable').join(' / ')+'.',
    'Matching payload / geometry / runtime: '+[result.payloadMatched,result.geometryMatched,result.runtimeMatched].map(x=>x===true?'yes':x===false?'no':'unknown').join(' / ')+'.',
    'No retry, repair, release or change to the original passive verdict. Required Release → verify checks run separately.'
  ];
  fs.appendFileSync(env.GITHUB_STEP_SUMMARY,lines.join('\n\n')+'\n');
  console.log(lines.slice(1).join('\n'));
} catch {
  // Especially on stale output or interrupted setup, never upload or summarize a file from an earlier invocation.
  console.error('First-slot diagnostic was not recorded. No retry or release evidence.');
  process.exitCode=1;
}

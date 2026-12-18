import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, writeFileSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { spawnSync } from 'node:child_process';
import {
  classifyResourceValidationProcess,
  persistResourceValidationFailure,
  selectResourceValidationShell,
} from './helpers/resource-validation-process.mjs';

const failureArtifactRoot = resolve('TestResults', 'resource-validation-process-failures');

// Exercise the complete report/exit-code path with deterministic measurements,
// without launching VoltManager or requiring GPU hardware.
test('resource benchmark rejects regressions and short protocols', { skip: process.platform !== 'win32' && !process.env.VOLT_RESOURCE_VALIDATION_SHELL }, () => {
  const shell = selectResourceValidationShell(
    process.platform,
    process.env.VOLT_RESOURCE_VALIDATION_SHELL,
  );
  const shellInfo = { executable: shell };
  const root = mkdtempSync(join(tmpdir(), 'volt-validation-'));
  const harness = join(root, 'measure.ps1');
  writeFileSync(harness, `
# Accept the executable-style argument vector.
$values = @{}
for ($i = 0; $i -lt $args.Count - 1; $i += 2) { $values[$args[$i]] = $args[$i + 1] }
$mode = $values['--mode']; $output = $values['--output']
$renderer = $values['--renderer']; $scenario = $values['--scenario']
$cpu = 1.0; $draws = 100.0
if ($mode -eq 'graphics-benchmark' -and $renderer -eq 'hardware') {
  $cpu = 0.8; $draws = 110.0
  if ($env:VOLT_TEST_CASE -eq 'cpu-regression') { $cpu = 2.0 }
  if ($env:VOLT_TEST_CASE -eq 'throughput-regression') { $draws = 80.0 }
  if ($env:VOLT_TEST_CASE -eq 'unstable') { $draws = 80 + 30 * [int]$values['--iteration'] }
}
if ($mode -eq 'app-benchmark' -and $values['--label'] -eq 'candidate' -and $env:VOLT_TEST_CASE -eq 'app-regression') { $cpu = 2.0 }
$run = @{
  Label=$values['--label']; Scenario=$scenario; Iteration=[int]$values['--iteration']; Renderer=$renderer
  Commit='test'; SupervisorCommit='test'; CpuAveragePercent=$cpu; CpuP95Percent=$cpu
  PrivateBytesAverage=104857600; PrivateBytesMax=104857600; WorkingSetAverage=104857600
  PrivateWorkingSetAverage=104857600; SampleCount=120; MaxProcessCount=4
  CpuSampleCount=120; PrivateBytesSampleCount=120; WorkingSetSampleCount=120; PrivateWorkingSetSampleCount=120
  LiveTargetSampleCount=120; RootProcessId=17; AppProcessId=19; SampledProcessIds=@(17,19,21,23)
  MemoryValuesBeforeMeasurement=@('4.0 GB','2.0 GB','2.0 GB','8.0 GB')
  MemoryValuesAfterRestore=@('4.1 GB','1.9 GB','2.0 GB','8.0 GB')
  ReplayedTabChanges=if ($scenario -eq 'dashboard-navigation') { 120 } else { 0 }
  SettledSeconds=[int]$values['--settle-seconds']; MeasuredSeconds=[int]$values['--measure-seconds']
  SyntheticOperationsPerSecond=100; FreshDataLatencyMs=500; ProtectedWorkloadObserved=$true
  DrawsPerSecond=$draws; Status='passed'; VramStatus='measured'; VramBytesMax=33554432
  GpuAveragePercent=$null; GpuSampleCount=0; GpuMeasurementStatus='not_verified'
  GroupVramBytesAverage=$null; GroupVramSampleCount=0; GroupVramMeasurementStatus='not_verified'
  HardwareAdapterVerified=($renderer -eq 'hardware'); ProviderActivity=@{}; Machine='fixture'; Os='fixture'; Runtime='fixture'; WebViewRuntime='fixture'
}
if ($env:VOLT_TEST_CASE -eq 'missing-vram-value' -and $renderer -eq 'hardware' -and $mode -eq 'graphics-benchmark' -and $run.Iteration -eq 1) {
  $run.VramBytesMax=$null
}
if ($env:VOLT_TEST_CASE -eq 'partial-vram' -and $renderer -eq 'hardware' -and $mode -eq 'graphics-benchmark') {
  $run.VramStatus='partial'
}
if ($env:VOLT_TEST_CASE -eq 'slow-restore' -and $scenario -eq 'restore' -and $values['--label'] -eq 'candidate') {
  $run.RestoreVisibleMarkerLatencyMs=2501
}
if ($env:VOLT_TEST_CASE -eq 'unqualified-adapter' -and $renderer -eq 'hardware') {
  $run.HardwareAdapterVerified=$false
}
if ($env:VOLT_TEST_CASE -eq 'legacy-missing' -and $run.Iteration -eq 1 -and $scenario -eq 'dashboard-active' -and $run.Label -eq 'candidate') {
  $run.CpuAveragePercent=$null; $run.PrivateBytesAverage=$null
}
if ($env:VOLT_TEST_CASE -like 'dashboard-*' -and $mode -eq 'app-benchmark') {
  $run.GpuAveragePercent=0; $run.GpuP95Percent=0; $run.GpuSampleCount=120; $run.GpuMeasurementStatus='observed_instances'
  $run.GroupVramBytesAverage=0; $run.GroupVramBytesMax=0; $run.GroupVramSampleCount=120; $run.GroupVramMeasurementStatus='observed_instances'
  if ($env:VOLT_TEST_CASE -eq 'dashboard-complete' -and $scenario -eq 'dashboard-navigation' -and $run.Label -eq 'candidate') {
    $run.CpuAveragePercent=0; $run.CpuP95Percent=0; $run.PrivateBytesAverage=0; $run.PrivateBytesMax=0
  }
  if ($env:VOLT_TEST_CASE -eq 'dashboard-legacy-regression' -and $scenario -eq 'dashboard-active' -and $run.Label -eq 'candidate') { $run.CpuAveragePercent=3.0 }
  if ($env:VOLT_TEST_CASE -eq 'dashboard-gaps') {
    if ($scenario -eq 'dashboard-navigation' -and $run.Label -eq 'candidate') {
      $run.SampleCount=0; $run.MaxProcessCount=0; $run.ReplayedTabChanges=0
      $run.CpuAveragePercent=$null; $run.PrivateBytesAverage=$null
    }
    if ($scenario -eq 'tray-warm-memory' -and $run.Label -eq 'baseline') {
      $run.PrivateWorkingSetSampleCount=119; $run.LiveTargetSampleCount=119; $run.GpuSampleCount=0; $run.GpuAveragePercent=$null
    }
    if ($scenario -eq 'tray-warm-memory' -and $run.Label -eq 'candidate') {
      $run.MemoryValuesAfterRestore=@()
      $run.GroupVramMeasurementStatus='not_verified'
    }
  }
  if ($env:VOLT_TEST_CASE -eq 'dashboard-dose' -and $scenario -eq 'dashboard-navigation' -and $run.Label -eq 'candidate') {
    $run.ReplayedTabChanges=119; $run.SampleCount=119
    if ($run.Iteration -eq 1) { $run.ReplayedTabChanges=1; $run.SampleCount=1 }
    if ($run.Iteration -eq 2) { $run.SampleCount=120 }
    foreach ($n in @('CpuSampleCount','PrivateBytesSampleCount','WorkingSetSampleCount','PrivateWorkingSetSampleCount','GpuSampleCount','GroupVramSampleCount','LiveTargetSampleCount')) { $run[$n]=$run.SampleCount }
  }
}
$name = if ($mode -eq 'app-benchmark') { 'benchmark-run.json' } else { 'graphics-benchmark.json' }
$run | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $output $name)
$global:LASTEXITCODE = 0
`);
  const script = resolve('scripts/Run-ResourceValidation.ps1');
  try {
    for (const [scenario, short, exitCode, decision, status] of [
      ['missing-vram-value', false, 0, 'keep_swiftshader', 'passed'],
      ['dashboard-gaps', false, 2, 'keep_swiftshader', 'not_evaluated'],
      ['dashboard-dose', false, 2, 'keep_swiftshader', 'not_evaluated'],
      ['dashboard-complete', false, 2, 'keep_swiftshader', 'not_evaluated'],
      ['dashboard-legacy-regression', false, 1, 'keep_swiftshader', 'failed'],
      ['unqualified-adapter', false, 0, 'keep_swiftshader', 'passed'],
      ['legacy-missing', false, 2, 'keep_swiftshader', 'inconclusive'],
      ['ok', false, 0, 'use_hardware', 'passed'],
      ['cpu-regression', false, 0, 'keep_swiftshader', 'passed'],
      ['throughput-regression', false, 0, 'keep_swiftshader', 'passed'],
      ['app-regression', false, 1, 'keep_swiftshader', 'failed'],
      ['partial-vram', false, 0, 'keep_swiftshader', 'passed'],
      ['slow-restore', false, 1, 'keep_swiftshader', 'failed'],
      ['unstable', false, 2, 'keep_swiftshader', 'inconclusive'],
      ['ok', true, 2, 'keep_swiftshader', 'not_evaluated'],
    ]) {
      const dashboard = short || scenario.startsWith('dashboard-');
      const output = join(root, `${scenario}-${short}`);
      const result = spawnSync(shell, ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', script,
        '-BaselineApp', process.execPath, '-CandidateApp', process.execPath,
        '-Supervisor', process.execPath, '-Harness', harness, '-Output', output,
        '-StabilizationSeconds', short ? '1' : '30', '-MeasurementSeconds', short ? '1' : '120',
        '-Repetitions', short ? '1' : '5', '-UnstableExtraRepetitions', '0',
        ...(dashboard ? ['-AppRenderer', 'hardware', '-DashboardScenarios'] : [])],
        { encoding: 'utf8', timeout: 60000, env: { ...process.env, VOLT_TEST_CASE: scenario } });
      const classification = classifyResourceValidationProcess(result, exitCode);
      if (classification.kind !== 'benchmark' || !classification.matchesExpectedExit) {
        const diagnosticDir = persistResourceValidationFailure({
          artifactRoot: failureArtifactRoot,
          scenario,
          short,
          expectedExitCode: exitCode,
          classification,
          result,
          shellInfo,
          output,
        });
        assert.fail(
          scenario + ': support process ' + classification.kind +
          ' (expected exit ' + exitCode + ', actual ' + String(result.status) +
          '). Diagnostics: ' + diagnosticDir,
        );
      }
      assert.equal(result.status, exitCode, `${scenario}: ${result.stderr}\n${result.stdout}`);
      const summary = JSON.parse(readFileSync(join(output, 'benchmark-summary.json'), 'utf8').replace(/^\uFEFF/, ''));
      assert.equal(summary.status, status, scenario);
      assert.equal(summary.renderer.decision, decision, scenario);
      const md = readFileSync(join(output,'benchmark-summary.md'),'utf8');
      if (dashboard) {
        assert.equal(summary.dashboardInference, 'not_evaluated');
        assert.equal(summary.protocol.qualifiesForAcceptance, false);
        assert.doesNotMatch(md, /\| PASS \|/);
        const nav = summary.comparisons.find(row => row.Scenario === 'dashboard-navigation');
        const warm = summary.comparisons.find(row => row.Scenario === 'tray-warm-memory');
        if (scenario === 'dashboard-gaps') {
          assert.equal(nav.CandidateCpuAvg, null);
          assert.equal(nav.CandidatePrivateBytes, null);
          assert.equal(nav.CpuDelta, null);
          assert.equal(nav.MemoryRegression, null);
          assert.equal(nav.MetricEvidence.CpuAveragePercent.Candidate.CompleteRuns, 0);
          assert.equal(nav.MetricEvidence.CpuAveragePercent.Baseline.CompleteRuns, 5);
          assert.equal(warm.MetricEvidence.PrivateWorkingSetAverage.Baseline.CompleteRuns, 0);
          assert.equal(warm.MetricEvidence.PrivateWorkingSetAverage.Baseline.ValidSamples, 119*5);
          assert.equal(warm.MetricEvidence.GpuAveragePercent.Baseline.ValidSamples, 0);
          assert.equal(warm.MetricEvidence.GpuAveragePercent.Candidate.CompleteRuns, 5);
          assert.equal(warm.MetricEvidence.GpuAveragePercent.Candidate.Mean, 0);
          assert.equal(warm.MetricEvidence.GroupVramBytesAverage.Candidate.Mean, null);
          assert.equal(nav.WorkloadEvidence.MatchedPairs, 0);
          assert.equal(warm.WorkloadEvidence.MatchedPairs, 0);
          assert.match(md, /dashboard-navigation[^\n]*n\/a/);
        }
        if (scenario === 'dashboard-dose') {
          assert.equal(nav.WorkloadEvidence.MatchedPairs, 0);
          assert.ok(nav.WorkloadEvidence.Issues.some(s => s.includes('insufficient')));
          assert.ok(nav.WorkloadEvidence.Issues.some(s => s.includes('mismatch')));
        }
        if (scenario === 'dashboard-complete') {
          assert.equal(nav.WorkloadEvidence.MatchedPairs, 5);
          assert.equal(warm.WorkloadEvidence.MatchedPairs, 5);
          assert.equal(nav.CandidateCpuAvg, 0); assert.equal(nav.CandidatePrivateBytes, 0);
          assert.equal(nav.MetricEvidence.WorkingSetAverage.Candidate.CompleteRuns, 5);
        }
      }
      if (scenario === 'legacy-missing') {
        const row = summary.comparisons.find(r => r.Scenario === 'dashboard-active');
        assert.equal(row.CandidateCpuAvg, null); assert.equal(row.CpuDelta, null);
        assert.equal(row.CandidatePrivateBytes, null); assert.equal(row.MemoryRegression, null);
      }
      if (scenario === 'partial-vram' || scenario === 'missing-vram-value') assert.equal(summary.renderer.vramValidation, 'not_verified');
      const restore = summary.comparisons.find(row => row.Scenario === 'restore');
      assert.equal(restore.FreshDataWithin2s, null);
      assert.equal(restore.VisibleMarkerWithin2s, scenario !== 'slow-restore');
      if (short) {
        const csv = readFileSync(join(output,'app-benchmark-all.csv'),'utf8');
        assert.equal(summary.appRendererRequested, 'hardware');
        assert.match(csv,/dashboard-navigation/);
        assert.match(csv,/tray-warm-memory/);
        assert.match(csv,/GpuSampleCount/);
        assert.match(csv,/GroupVramSampleCount/);
        assert.match(csv,/not_verified/);
        assert.doesNotMatch(csv,/swiftshader/);
      }
      if (short) assert.doesNotMatch(readFileSync(join(output, 'benchmark-summary.md'), 'utf8'), /\| PASS \|/);
    }
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

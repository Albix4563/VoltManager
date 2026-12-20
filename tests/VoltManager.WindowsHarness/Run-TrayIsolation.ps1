# Disposable runner only. Each supplemental observation gets a fresh private profile, its own process
# deadline, and one attempt. A negative comparison is evidence, never a substitute for any required gate.
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or !$env:RUNNER_TEMP) {
    throw 'Isolation diagnostics require the disposable hosted Windows runner.'
}
$incomplete = @()
foreach ($case in 'diag-exit-empty','diag-wpf-empty') {
    $out = "TestResults/tray/$case"
    $report = Join-Path $out 'tray-lifecycle.json'
    $temp = Join-Path $env:RUNNER_TEMP ("volt-isolation-" + [guid]::NewGuid().ToString('N'))
    $p = $null
    try {
        if (Test-Path -LiteralPath $out) { throw 'stale evidence' }
        [void][IO.Directory]::CreateDirectory($temp)
        $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
        $start.UseShellExecute = $false
        $start.Environment['RUNNER_TEMP'] = $temp
        foreach ($arg in 'run','--project','tests/VoltManager.WindowsHarness/VoltManager.WindowsHarness.csproj','-c','Release','--no-build','--',
            '--mode','tray-lifecycle','--scenario',$case,'--supervised','--output',$out) { $start.ArgumentList.Add($arg) }
        $p = [Diagnostics.Process]::Start($start)
        if (!$p.WaitForExit(115000)) { throw 'individual process deadline' }
        $r = Get-Content -Raw -LiteralPath $report | ConvertFrom-Json
        if ($r.scenario -ne $case -or $r.diagnosticOnly -ne $true -or $r.status -notin 'failed','not_verified','passed' -or
            ($r.status -eq 'passed') -ne ($p.ExitCode -eq 0)) { throw 'missing or inconsistent evidence' }
        if ($r.status -eq 'passed') {
            $v = $r.visualEvidence
            if ($v.Isolation.Scope -ne 'eligible' -or $v.LifecycleOrdered -ne $true -or $v.TrayEventsSent -ne 1 -or
                $r.rendererRequested -ne 'production-default' -or $r.rendererFallbackRequested -ne $false -or
                $v.Startup.Stable -ne $true -or $v.Reopened.Stable -ne $true -or $v.Hardware.Stable -ne $true -or $v.Returned.Stable -ne $true) {
                throw 'incomplete positive observation'
            }
        }
        Write-Host "${case}: $($r.status), isolation: $($r.visualEvidence.Isolation.Scope)"
    } catch {
        # No exception text, process IDs, or paths in the uploaded diagnostic report.
        Write-Warning "${case}: diagnostic process did not return valid evidence."
        $incomplete += $case
    } finally {
        if ($p) {
            try { if (!$p.HasExited) { $p.Kill($true); [void]$p.WaitForExit(3000) } }
            catch { Write-Warning "${case}: could not confirm process cleanup."; $incomplete += $case }
            finally { $p.Dispose() }
        }
        try { if ([IO.Directory]::Exists($temp)) { [IO.Directory]::Delete($temp, $true) } }
        catch { Write-Warning "${case}: private runner temp still in use; never uploaded, discarded with the runner." }
    }
}
if ($incomplete.Count) { throw "Incomplete diagnostic processes: $($incomplete -join ', ')" }

param([Parameter(Mandatory)][ValidateRange(1,6)][int]$Slot)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or
    $env:GITHUB_RUN_ATTEMPT -ne '1' -or $env:GITHUB_RUN_ID -notmatch '^\d+$' -or !$env:RUNNER_TEMP) {
    throw 'Only the first attempt on a disposable hosted Windows runner may start a layout pair.'
}
$head = (git rev-parse HEAD)
$subject = (git log -1 --format=%s)
if ($LASTEXITCODE -ne 0 -or $head -cne $env:GITHUB_SHA -or
    !$subject.StartsWith('[diagnostics-only] [layout-ab] ',[StringComparison]::Ordinal)) {
    throw 'The checked-out diagnostic commit or case-sensitive subject does not match.'
}
$base = $env:RUNNER_TEMP
$root = Join-Path $base "volt-layout-$($env:GITHUB_RUN_ID)-$Slot"
if (Test-Path -LiteralPath $root) { throw 'Refusing a reused pair directory.' }
[void][IO.Directory]::CreateDirectory($root)
$exe = (Resolve-Path 'tests/VoltManager.WindowsHarness/bin/Release/net8.0-windows/win-x64/VoltManager.WindowsHarness.exe').Path
Add-Type -Path (Join-Path $PSScriptRoot 'WindowsProcessGroup.cs')
$order = if ($Slot -le 3) { 'control','gated' } else { 'gated','control' }
$clean = $true
$position = 0
foreach ($arm in $order) {
    $position++
    $dir = Join-Path $root $arm
    [void][IO.Directory]::CreateDirectory($dir)
    $state = 'not-run'; $exitCode = $null
    if ($clean) {
        try {
            # No shared profile, results directory, browser, or concurrent process between the two arms.
            $env:RUNNER_TEMP = Join-Path $dir 'private'
            [void][IO.Directory]::CreateDirectory($env:RUNNER_TEMP)
            $out = Join-Path $dir 'observed'
            $observed = [LayoutPairProcess]::Run($exe,"diag-layout-$arm",$out,$PWD.Path,115000)
            $state = $observed.State; $exitCode = $observed.ExitCode; $clean = $observed.Clean
        } catch { $state = 'process-error'; $clean = $false } # Unknown tree state: do not start a second desktop user.
        finally { $env:RUNNER_TEMP = $base }
    }
    @{state=$state;exitCode=$exitCode;position=$position;clean=$clean} | ConvertTo-Json -Compress |
        Set-Content -LiteralPath (Join-Path $dir 'launch.json') -Encoding utf8NoBOM
    Write-Host "Position ${position}: ${arm}, $state; cleanup verified: $clean"
}
# Raw reports, browser files, and their paths remain in RUNNER_TEMP, outside every uploaded path.

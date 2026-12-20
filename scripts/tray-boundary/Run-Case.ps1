param(
    [Parameter(Mandatory)][ValidateSet('reopen','calibration')][string]$Role,
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or
    $env:GITHUB_RUN_ATTEMPT -cne '1' -or $env:GITHUB_REF -cne 'refs/heads/Dev' -or !$env:RUNNER_TEMP -or
    (Test-Path -LiteralPath $OutputPath)) { throw 'Refusing a reused or unhosted diagnostic launch.' }
Add-Type -Path (Join-Path $PSScriptRoot '../tray-layout/WindowsProcessGroup.cs')
# Suspended start -> isolated non-breakaway job -> hard deadline -> root and all descendants retired.
$p = [LayoutPairProcess]::Run($Exe,("diag-boundary-" + $Role),$OutputPath,$PWD.Path,115000)
@{state = $p.State; exitCode = $p.ExitCode; clean = $p.Clean} | ConvertTo-Json -Compress

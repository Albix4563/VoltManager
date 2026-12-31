# The sequence is separate from the Windows adapter so the mandatory gates can be
# tested with synthetic observations. The release script has no fake-run flag.
function Invoke-InstallerLifecyclePlan {
    param([Parameter(Mandatory)][hashtable]$Operations)
    $stages = @('Preflight', 'InstallCandidate', 'VerifyCandidate', 'UninstallCandidate', 'VerifyRemoved',
        'InstallPrevious', 'VerifyPrevious', 'PreparePreviousApp', 'UpdateToCandidate', 'VerifyCandidate',
        'VerifyAppRestart', 'UninstallCandidate', 'VerifyRemoved', 'VerifyDataRetained')

    foreach ($stage in $stages) {
        if ($Operations[$stage] -isnot [scriptblock]) { throw "Missing lifecycle operation: $stage" }
    }
    foreach ($stage in $stages) {
        Write-Host "Installer lifecycle: $stage"
        & $Operations[$stage]
    }
}

# SYSTEM_POWER_STATUS flag 128 unambiguously means no system battery.
# 255 is unknown, even though its 128 bit is set.
function Assert-GuestBatteryFlag {
    param([Parameter(Mandatory)][byte]$Flag)
    if ($Flag -ne 128) { throw 'The Windows runner must positively report no system battery.' }
}

function Test-InstallerRunMode {
    param(
        [ValidateSet('Release', 'PullRequest')][string]$Mode,
        [AllowEmptyString()][string]$EventName,
        [AllowEmptyString()][string]$Job,
        [AllowEmptyString()][string]$WorkflowRef
    )
    switch ($Mode) {
        'Release' { return $EventName -ceq 'push' -and $Job -ceq 'package' }
        'PullRequest' {
            # Reusable jobs see the caller's event; a different PR caller is not this CI entry point.
            return $EventName -ceq 'pull_request' -and $Job -ceq 'build-and-test' -and
                $WorkflowRef -match '^Albix4563/VoltManager/\.github/workflows/ci\.yml@'
        }
    }
    return $false
}

function Get-InstallerChangeDisposition {
    param([Parameter(Mandatory)][int]$ExitCode)
    switch ($ExitCode) {
        0 { return 'Skip' }
        1 { return 'Run' }
        default { throw "Could not compare the checked-out pull request merge result (git diff: $ExitCode)." }
    }
}

Export-ModuleMember -Function Invoke-InstallerLifecyclePlan, Assert-GuestBatteryFlag, Test-InstallerRunMode, Get-InstallerChangeDisposition

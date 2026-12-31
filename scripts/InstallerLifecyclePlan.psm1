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

Export-ModuleMember -Function Invoke-InstallerLifecyclePlan, Assert-GuestBatteryFlag

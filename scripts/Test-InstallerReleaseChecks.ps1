# Portable tests: synthetic operation callbacks and inert bytes only, no Setup execution.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'InstallerLifecyclePlan.psm1') -Force

function Assert-Equal($Expected, $Actual, [string]$Label) {
    if ($Expected -cne $Actual) { throw "$Label expected '$Expected'; got '$Actual'." }
}
function Expect-Failure([scriptblock]$Run, [string]$Message) {
    try { & $Run } catch {
        if ($_.Exception.Message -like "*$Message*") { return }
        throw
    }
    throw "Expected this failure but no exception occurred: $Message"
}

$order = 'Preflight', 'InstallCandidate', 'VerifyCandidate', 'UninstallCandidate', 'VerifyRemoved',
    'InstallPrevious', 'VerifyPrevious', 'PreparePreviousApp', 'UpdateToCandidate', 'VerifyCandidate',
    'VerifyAppRestart', 'UninstallCandidate', 'VerifyRemoved', 'VerifyDataRetained'
$calls = [Collections.Generic.List[string]]::new()
$operations = @{}
foreach ($step in $order) {
    $label = $step
    $operations[$step] = { $calls.Add($label) }.GetNewClosure()
}
Invoke-InstallerLifecyclePlan $operations
Assert-Equal ($order -join ',') ($calls -join ',') 'complete ordered lifecycle'
foreach ($failedStage in @('Preflight', 'VerifyCandidate', 'UpdateToCandidate', 'VerifyDataRetained')) {
    $modified = $operations.Clone()
    $failureLabel = $failedStage
    $modified[$failedStage] = { $calls.Add($failureLabel); throw "Synthetic failure: $failureLabel" }.GetNewClosure()
    $calls.Clear()
    Expect-Failure { Invoke-InstallerLifecyclePlan $modified } "Synthetic failure: $failedStage"
    $first = [Array]::IndexOf($order, $failedStage)
    Assert-Equal ($order[0..$first] -join ',') ($calls -join ',') 'stop on first failed stage'
}
$calls.Clear()
$missing = $operations.Clone()
$missing.Remove('UpdateToCandidate')
Expect-Failure { Invoke-InstallerLifecyclePlan $missing } 'Missing lifecycle operation'
Assert-Equal 0 $calls.Count 'reject incomplete operation set before preflight'

$assetCheck = Join-Path $PSScriptRoot 'Confirm-ReleaseAssets.ps1'
$directory = Join-Path ([IO.Path]::GetTempPath()) ('vm-inert-artifact-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $directory | Out-Null
try {
    $version = '1.2.3'
    $installer = Join-Path $directory "VoltManagerSetup-$version.exe"
    $zip = Join-Path $directory "VoltManager-portable-$version-win-x64.zip"
    $marker = Join-Path $directory 'VoltManagerUpdateUiProtocol-v1.txt'
    $manifest = Join-Path $directory 'SHA256SUMS'
    $files = @($installer, $zip, $marker)
    foreach ($file in $files) { [IO.File]::WriteAllText($file, "Inert fixture for $([IO.Path]::GetFileName($file))") }
    function Write-FixtureManifest {
        $lines = foreach ($file in $files) {
            "$((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($file))"
        }
        [IO.File]::WriteAllLines($manifest, [string[]]$lines)
    }
    Write-FixtureManifest
    $manifestDigest = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash
    $installerDigest = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
    & $assetCheck $directory $version $manifestDigest $installerDigest
    Expect-Failure { & $assetCheck $directory $version ('1' * 64) $installerDigest } 'does not match the digest'
    Expect-Failure { & $assetCheck $directory $version $manifestDigest ('1' * 64) } 'exact Setup executable'
    foreach ($file in $files) {
        $before = [IO.File]::ReadAllText($file)
        Add-Content -LiteralPath $file -Value 'unexpected edit'
        Expect-Failure { & $assetCheck $directory $version $manifestDigest $installerDigest } 'does not match the verified manifest'
        [IO.File]::WriteAllText($file, $before)
    }
    Add-Content -LiteralPath $installer -Value 'new installer'
    Write-FixtureManifest
    $forgedManifestDigest = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash
    Expect-Failure { & $assetCheck $directory $version $forgedManifestDigest $installerDigest } 'exact Setup executable'
    $extra = Join-Path $directory 'extra.txt'
    [IO.File]::WriteAllText($extra, 'unexpected')
    Expect-Failure { & $assetCheck $directory $version $forgedManifestDigest $installerDigest } 'unexpected files'
    Remove-Item -LiteralPath $extra
    Remove-Item -LiteralPath $marker
    Expect-Failure { & $assetCheck $directory $version $forgedManifestDigest $installerDigest } 'unexpected files'

    if (-not $IsWindows) {
        $native = Join-Path $PSScriptRoot 'Test-InstallerLifecycle.ps1'
        Expect-Failure { & $native $installer $installer $version '1.2.2' 'stable' } 'disposable, interactive Windows packaging runner'
    }
} finally {
    # This directory and every entry were created by this synthetic test.
    Remove-Item -LiteralPath $directory -Recurse -Force
}
Write-Host 'PASS: lifecycle order and fail-fast gates; handoff tampering and missing assets; no installer executed.'

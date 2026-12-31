param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ManifestDigest,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$InstallerDigest
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$installer = "VoltManagerSetup-$Version.exe"
$names = @($installer, "VoltManager-portable-$Version-win-x64.zip", 'VoltManagerUpdateUiProtocol-v1.txt')
$manifest = Join-Path $Directory 'SHA256SUMS'
$entries = @(Get-ChildItem -LiteralPath $Directory -Force)
if ($entries.Count -ne ($names.Count + 1)) { throw 'The downloaded artifact has unexpected files.' }
foreach ($entry in $entries) {
    if ($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $entry.Name -cnotin ($names + 'SHA256SUMS')) {
        throw 'The downloaded artifact contains an unexpected entry.'
    }
}

if ((Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash -ne $ManifestDigest) {
    throw 'The downloaded SHA256SUMS does not match the digest from the packaging job.'
}
$hashes = @{}
foreach ($line in (Get-Content -LiteralPath $manifest)) {
    if ($line -cnotmatch '^([0-9a-f]{64})  ([a-zA-Z0-9.-]+)$') { throw 'Invalid checksum entry.' }
    $digest, $name = $Matches[1], $Matches[2]
    if ($name -cnotin $names -or $hashes.ContainsKey($name)) { throw 'Unexpected or repeated checksum entry.' }
    $hashes[$name] = $digest
}
if ($hashes.Count -ne $names.Count -or $hashes[$installer] -ne $InstallerDigest) {
    throw 'The checksum manifest does not describe the exact Setup executable verified by the smoke test.'
}
foreach ($name in $names) {
    if ((Get-FileHash -LiteralPath (Join-Path $Directory $name) -Algorithm SHA256).Hash -ne $hashes[$name]) {
        throw "Downloaded asset does not match the verified manifest: $name"
    }
}
Write-Host 'Verified the downloaded release asset set and the tested installer digest.'

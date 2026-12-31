param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$PreviousInstaller,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$PreviousVersion,
    [Parameter(Mandatory)][ValidateSet('stable', 'preview', 'dev')][string]$Channel
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Do not run these real Setup operations on development PCs or self-hosted agents.
if (-not $IsWindows -or -not [Environment]::Is64BitProcess -or -not [Environment]::UserInteractive -or
    $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_JOB -cne 'package' -or
    -not $env:GITHUB_WORKSPACE -or -not $env:RUNNER_TEMP) {
    throw 'Installer lifecycle requires the disposable, interactive Windows packaging runner.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Installer lifecycle will not request elevation; the packaging runner must already be elevated.'
    }
} finally { $identity.Dispose() }

Import-Module (Join-Path $PSScriptRoot 'InstallerLifecyclePlan.psm1') -Force
$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$roaming = [Environment]::GetFolderPath('ApplicationData')
$local = [Environment]::GetFolderPath('LocalApplicationData')
if (-not $programFiles -or -not $roaming -or -not $local) { throw 'Required runner directories are unavailable.' }
$installDir = Join-Path $programFiles 'VoltManager'
$appData = Join-Path $roaming 'VoltManager'
$localData = Join-Path $local 'VoltManager'
$appExe = Join-Path $installDir 'VoltManager.exe'
$uninstaller = Join-Path $installDir 'VoltManagerUninstall.exe'
$arpPath = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VoltManager'
$arpRoots = @('Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
    'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall',
    'Registry::HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall')
$shortcuts = @(
    (Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'VoltManager.lnk'),
    (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'VoltManager\VoltManager.lnk'))
$setupLog = Join-Path $appData 'logs\setup-update.log'
$dataMarker = Join-Path $appData 'settings-import-backups\release-smoke-synthetic.txt'
$state = @{ OldApp = $null; UpdatedApp = $null; MarkerHash = $null }

function Resolve-Installer([string]$Path, [string]$Expected) {
    $file = Get-Item -LiteralPath $Path
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $file.FullName -ne [IO.Path]::GetFullPath($Expected)) {
        throw 'Unexpected Setup path. The lifecycle may only launch the two versioned artifacts of this job.'
    }
    $file.FullName
}

$candidate = Resolve-Installer $Installer (Join-Path $env:GITHUB_WORKSPACE "dist\VoltManagerSetup-$Version.exe")
$previous = Resolve-Installer $PreviousInstaller (Join-Path $env:RUNNER_TEMP "VoltManagerSetup-$PreviousVersion.exe")
if ([version]$PreviousVersion -ge [version]$Version) { throw 'The fixture version must precede the candidate version.' }

function Assert-NoInstallation {
    foreach ($root in $arpRoots) {
        foreach ($key in @('VoltManager', '{B7E64C0A-52D1-4E2B-9C0F-VOLTMGR00001}_is1')) {
            if (Test-Path -LiteralPath (Join-Path $root $key)) { throw 'Unexpected VoltManager registration.' }
        }
    }
    foreach ($path in (@($installDir) + $shortcuts)) {
        if (Test-Path -LiteralPath $path) { throw "Unexpected installation residue: $path" }
    }
    $knownNames = @('VoltManager', 'VoltManager.Supervisor', 'VoltManagerSetup', 'VoltManagerUninstall',
        'VoltManager.HardwareService', "VoltManagerSetup-$Version", "VoltManagerSetup-$PreviousVersion")
    if (Get-Process | Where-Object ProcessName -In $knownNames) { throw 'A VoltManager process is still running.' }
}

function Assert-RunnerClean {
    Assert-NoInstallation
    foreach ($path in @($appData, $localData)) {
        if (Test-Path -LiteralPath $path) { throw 'Refusing to use pre-existing VoltManager user data.' }
    }
    if (Get-ScheduledTask | Where-Object TaskName -EQ 'VoltManagerAutoStart') { throw 'Unexpected startup task.' }

    # Setup would otherwise attempt to fetch Evergreen; do not exercise that branch.
    $client = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    $edgeKeys = @("HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\$client",
        "HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$client",
        "HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\$client")
    $runtimePresent = $false
    foreach ($key in $edgeKeys) {
        if (Test-Path -LiteralPath $key) {
            $value = Get-ItemPropertyValue -LiteralPath $key -Name pv -ErrorAction SilentlyContinue
            if ($value -and $value -ne '0.0.0.0') { $runtimePresent = $true }
        }
    }
    if (-not $runtimePresent) { throw 'WebView2 must already be installed on the runner; no runtime installation is allowed.' }
    $profiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore)
    if (-not $profiles.Count -or ($profiles | Where-Object Enabled -NE 'True')) {
        throw 'The Windows firewall is not enabled for all profiles; refusing to run the application.'
    }
    # Keep these scoped blocks for this disposable VM, including failure paths. They are
    # not a network sandbox for Windows or for WebView2 child processes.
    foreach ($program in @($appExe, $candidate, $previous, $uninstaller)) {
        $rule = 'VoltManagerInstallerSmoke-' + [guid]::NewGuid().ToString('N')
        New-NetFirewallRule -Name $rule -DisplayName $rule -Program $program -Direction Outbound `
            -Action Block -Profile Any -Enabled True -PolicyStore PersistentStore | Out-Null
        $active = Get-NetFirewallRule -Name $rule -PolicyStore ActiveStore
        if ($active.Enabled -ne 'True' -or $active.Action -ne 'Block' -or $active.Direction -ne 'Outbound' -or
            ($active | Get-NetFirewallApplicationFilter).Program -ne $program) {
            throw 'The per-program outbound block was not applied.'
        }
    }
}

function Start-OwnedProcess([string]$Executable, [string[]]$Arguments = @()) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Executable
    $start.UseShellExecute = $false
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    if ($null -eq $process) { throw 'Process did not start.' }
    return $process
}

function Wait-OwnedProcess($Process, [int]$Seconds, [string]$Operation) {
    if (-not $Process.WaitForExit($Seconds * 1000)) { throw "$Operation did not finish in time." }
    if ($Process.ExitCode -ne 0) { throw "$Operation returned exit code $($Process.ExitCode)." }
}

function Wait-Evidence([string]$Label, [int]$Seconds, [scriptblock]$ReadEvidence) {
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    do {
        $result = & $ReadEvidence
        if ($result) { return $result }
        Start-Sleep -Milliseconds 150
    } while ($elapsed.Elapsed.TotalSeconds -lt $Seconds)
    throw "Timed out waiting for $Label."
}

function Invoke-SilentInstall([string]$Executable) {
    $process = Start-OwnedProcess $Executable @('/SILENT', '--lang', 'en')
    try { Wait-OwnedProcess $process 120 'Silent installation' }
    finally { $process.Dispose() }
}

function Assert-Installation([string]$ExpectedVersion, [string]$ExpectedChannel, [string]$SetupPath) {
    $suffix = switch ($ExpectedChannel) { 'dev' { '-alpha' } 'preview' { '-beta' } default { '' } }
    $registration = Get-ItemProperty -LiteralPath $arpPath
    if ($registration.DisplayVersion -ne "$ExpectedVersion$suffix" -or $registration.InstallLocation -ne $installDir) {
        throw 'Installed registry location or version is wrong.'
    }
    $marker = Join-Path $installDir '.voltmanager-install'
    $managed = Join-Path $installDir 'VoltManager.dll'
    foreach ($path in @($appExe, $managed, $uninstaller, $marker)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Installed file missing: $path" }
    }
    $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($managed)
    $actualVersion = "$($fileVersion.FileMajorPart).$($fileVersion.FileMinorPart).$($fileVersion.FileBuildPart)"
    if ($actualVersion -ne $ExpectedVersion -or
        (Get-FileHash -LiteralPath $uninstaller -Algorithm SHA256).Hash -ne
        (Get-FileHash -LiteralPath $SetupPath -Algorithm SHA256).Hash) {
        throw 'Installed payload version or uninstaller bytes do not match this Setup.'
    }
}

function Invoke-SilentUninstall {
    $process = Start-OwnedProcess $uninstaller @('/uninstall', '/SILENT', '--target', $installDir, '--lang', 'en')
    try { Wait-OwnedProcess $process 120 'Silent uninstallation' }
    finally { $process.Dispose() }
}

function Initialize-FixtureProfile {
    # These are runner-only synthetic settings, not copied from an existing profile.
    $settings = @{
        masterAutomationEnabled = $false; closeToTray = $false; startWithWindows = $false
        autoUpdates = @{ enabled = $false; silentInstallEnabled = $false; intervalMinutes = 15; updateChannel = 'stable' }
        heavyAppDetection = @{ enabled = $false }; appPowerProfiles = @{ enabled = $false }
        globalHotkeys = @{ enabled = $false }; powerSourcePlan = @{ enabled = $false }
        autoShutdown = @{ enabled = $false }; keepAwake = @{ enabled = $false }
        welcomeCompleted = $true; tourCompleted = $true; language = 'en'; rules = @()
    }
    $settings | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $appData 'settings.json') -Encoding utf8
    New-Item -ItemType Directory -Path (Split-Path -Parent $dataMarker) | Out-Null
    'VoltManager installer smoke synthetic data only' | Set-Content -LiteralPath $dataMarker -Encoding utf8
    $state.MarkerHash = (Get-FileHash -LiteralPath $dataMarker -Algorithm SHA256).Hash

    $state.OldApp = Start-OwnedProcess $appExe
    Wait-Evidence 'the old installed app window' 30 {
        $state.OldApp.Refresh()
        if ($state.OldApp.HasExited) { throw 'The old installed app exited before update.' }
        return $state.OldApp.MainWindowHandle -ne [IntPtr]::Zero
    } | Out-Null
}

function Read-SetupLog {
    if (-not (Test-Path -LiteralPath $setupLog -PathType Leaf)) { return '' }
    $stream = [IO.File]::Open($setupLog, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try {
        $reader = [IO.StreamReader]::new($stream)
        try { return $reader.ReadToEnd() }
        finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
}

function Close-OwnedApp($Process, [string]$Label) {
    $Process.Refresh()
    if ($Process.HasExited -or $Process.MainModule.FileName -ne $appExe -or -not $Process.CloseMainWindow()) {
        throw "Could not request the owned $Label app to exit."
    }
    Wait-OwnedProcess $Process 20 "$Label app shutdown"
}

function Invoke-RealUpdate {
    $baseline = Read-SetupLog
    $oldPid = $state.OldApp.Id
    $expected = "Legacy update to $Version started; app pid $oldPid."
    $process = Start-OwnedProcess $candidate @('/update', '--pid', "$oldPid", '--lang', 'en')
    try {
        $updateStart = $process.StartTime
        Wait-Evidence 'the updater to render and bind the old installed caller' 45 {
            $process.Refresh()
            if ($process.HasExited) { throw 'Updater exited before authorizing the old app to close.' }
            $log = Read-SetupLog
            return $log.StartsWith($baseline, [StringComparison]::Ordinal) -and
                $log.Substring($baseline.Length).Contains($expected, [StringComparison]::Ordinal)
        } | Out-Null
        Close-OwnedApp $state.OldApp 'old'
        Wait-OwnedProcess $process 150 'Legacy update'

        $state.UpdatedApp = Wait-Evidence 'the relaunched candidate app window' 40 {
            foreach ($appProcess in (Get-Process -Name VoltManager -ErrorAction SilentlyContinue)) {
                if ($appProcess.Id -ne $oldPid -and $appProcess.Path -eq $appExe -and
                    $appProcess.StartTime -ge $updateStart -and $appProcess.MainWindowHandle -ne [IntPtr]::Zero) {
                    return $appProcess
                }
                $appProcess.Dispose()
            }
        }
    } finally { $process.Dispose() }
}

function Assert-SyntheticDataRetained {
    if ((Get-FileHash -LiteralPath $dataMarker -Algorithm SHA256).Hash -ne $state.MarkerHash) {
        throw 'The synthetic user data was changed or lost.'
    }
}

# The ordinary hosted runner is disposable. On failure it is discarded, rather
# than force-killing by process name or recursively removing loose machine state.
try {
    Invoke-InstallerLifecyclePlan -Operations @{
        Preflight = { Assert-RunnerClean }
        InstallCandidate = { Invoke-SilentInstall $candidate }
        VerifyCandidate = { Assert-Installation $Version $Channel $candidate }
        UninstallCandidate = { Invoke-SilentUninstall }
        VerifyRemoved = { Assert-NoInstallation }
        InstallPrevious = { Invoke-SilentInstall $previous }
        VerifyPrevious = { Assert-Installation $PreviousVersion 'stable' $previous }
        PreparePreviousApp = { Initialize-FixtureProfile }
        UpdateToCandidate = { Invoke-RealUpdate }
        VerifyAppRestart = {
            Assert-SyntheticDataRetained
            Close-OwnedApp $state.UpdatedApp 'updated'
        }
        VerifyDataRetained = { Assert-SyntheticDataRetained }
    }
} finally {
    if ($null -ne $state.OldApp) { $state.OldApp.Dispose() }
    if ($null -ne $state.UpdatedApp) { $state.UpdatedApp.Dispose() }
}
Write-Host 'PASS: exact candidate clean installation, legacy update from the older fixture, and uninstallation.'

param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$PreviousInstaller,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$PreviousVersion,
    [Parameter(Mandatory)][ValidateSet('stable', 'preview', 'dev')][string]$Channel,
    [ValidateSet('Release', 'PullRequest')][string]$Mode = 'Release'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Do not run these real Setup operations on development PCs or self-hosted agents.
if (-not $IsWindows -or -not [Environment]::Is64BitProcess -or -not [Environment]::UserInteractive -or
    $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows' -or
    -not $env:GITHUB_WORKSPACE -or -not $env:RUNNER_TEMP -or $env:VOLTMANAGER_VALIDATION_ROOT) {
    throw 'Installer lifecycle requires the disposable, interactive Windows packaging runner.'
}
Import-Module (Join-Path $PSScriptRoot 'InstallerLifecyclePlan.psm1') -Force
if (-not (Test-InstallerRunMode -Mode $Mode -EventName $env:GITHUB_EVENT_NAME -Job $env:GITHUB_JOB `
    -WorkflowRef $env:GITHUB_WORKFLOW_REF)) {
    throw 'The event and job do not authorize this installer lifecycle mode.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $runnerSid = $identity.User.Value
    if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Installer lifecycle will not request elevation; the packaging runner must already be elevated.'
    }
} finally { $identity.Dispose() }

$runnerSessionId = (Get-Process -Id $PID).SessionId
if ($runnerSessionId -le 0) { throw 'The installer requires a Windows user desktop session.' }

# The product itself uses this read-only API. Use it here too: its low-battery
# protection can change a plan even if the AC/DC setting is disabled.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class VoltManagerInstallerPowerStatus
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out Status status);
    public static byte ReadBatteryFlag()
    {
        if (!GetSystemPowerStatus(out Status status))
            throw new InvalidOperationException("The runner power status could not be read.");
        return status.BatteryFlag;
    }
}
'@
$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$roaming = [Environment]::GetFolderPath('ApplicationData')
$local = [Environment]::GetFolderPath('LocalApplicationData')
$common = [Environment]::GetFolderPath('CommonApplicationData')
if (-not $programFiles -or -not $roaming -or -not $local -or -not $common) { throw 'Required runner directories are unavailable.' }
$installDir = Join-Path $programFiles 'VoltManager'
$appData = Join-Path $roaming 'VoltManager'
$localData = Join-Path $local 'VoltManager'
$commonData = Join-Path $common 'VoltManager'
$appExe = Join-Path $installDir 'VoltManager.exe'
$supervisorExe = Join-Path $installDir 'VoltManager.Supervisor.exe'
$uninstaller = Join-Path $installDir 'uninstall.exe'
$arpPath = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VoltManager'
$arpRoots = @('Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
    'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall',
    'Registry::HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall')
$shortcuts = @(
    (Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'VoltManager.lnk'),
    (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'VoltManager'))
$setupLog = Join-Path $appData 'logs\setup-update.log'
$dataMarker = Join-Path $appData 'settings-import-backups\release-smoke-synthetic.txt'
$state = @{ OldApp = $null; UpdatedApp = $null; MarkerHash = $null; PowerBefore = $null }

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
    if (Get-ScheduledTask | Where-Object TaskName -EQ 'VoltManagerAutoStart') { throw 'Unexpected startup task.' }
    if (Test-Path -LiteralPath (Join-Path $commonData 'Updates')) { throw 'Unexpected staged Setup data.' }
    $knownNames = @('VoltManager', 'VoltManager.Supervisor', 'VoltManagerSetup', 'VoltManagerUninstall',
        'VoltManager.HardwareService', "VoltManagerSetup-$Version", "VoltManagerSetup-$PreviousVersion")
    if (Get-Process | Where-Object {
        $_.ProcessName -in $knownNames -or ($_.ProcessName -eq 'uninstall' -and $_.Path -eq $uninstaller)
    }) { throw 'A VoltManager process is still running.' }
}

function Assert-RunnerClean {
    Assert-NoInstallation
    foreach ($desktop in (Get-CimInstance Win32_Process -Filter "Name='explorer.exe' AND SessionId=$runnerSessionId")) {
        $owner = Invoke-CimMethod -InputObject $desktop -MethodName GetOwnerSid
        if ($owner.ReturnValue -ne 0 -or $owner.Sid -ne $runnerSid) {
            throw 'The elevated runner does not own its desktop profile; refusing to run Setup.'
        }
    }
    foreach ($path in @($appData, $localData, $commonData)) {
        if (Test-Path -LiteralPath $path) { throw 'Refusing to use pre-existing VoltManager user data.' }
    }
    $lanRule = 'VoltManager LAN Remote Control'
    foreach ($store in @('PersistentStore', 'ActiveStore')) {
        if (Get-NetFirewallRule -PolicyStore $store | Where-Object { $_.DisplayName -eq $lanRule -or $_.Name -eq $lanRule }) {
            throw 'Unexpected legacy VoltManager LAN firewall rule.'
        }
    }
    if (Get-ChildItem -LiteralPath 'Cert:\CurrentUser\My' | Where-Object Subject -EQ 'CN=VoltManager LAN Remote') {
        throw 'Unexpected legacy VoltManager LAN certificate.'
    }
    foreach ($name in @('VoltManagerUninstall.exe', 'VoltManagerUpdate.exe', 'VoltManagerPreviewSetup.exe',
        'VoltManagerPreviewPayload.zip', 'VoltManagerPayload.zip', 'vmgr_update_cleanup.bat', 'vmgr_uninstall_cleanup.bat')) {
        if (Test-Path -LiteralPath (Join-Path ([IO.Path]::GetTempPath()) $name)) {
            throw 'Unexpected legacy VoltManager temporary artifact.'
        }
    }
    Assert-GuestBatteryFlag ([VoltManagerInstallerPowerStatus]::ReadBatteryFlag())
    $state.PowerBefore = Read-PowerInventory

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
    foreach ($program in @($appExe, $supervisorExe, $candidate, $previous, $uninstaller)) {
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

function Start-OwnedProcess([string]$Executable, [string[]]$Arguments = @(), [switch]$CaptureOutput) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Executable
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $CaptureOutput.IsPresent
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    if ($null -eq $process) { throw 'Process did not start.' }
    return $process
}

function Wait-OwnedProcess($Process, [int]$Seconds, [string]$Operation) {
    if (-not $Process.WaitForExit($Seconds * 1000)) { throw "$Operation did not finish in time." }
    try { $exitCode = $Process.ExitCode }
    catch { throw [InvalidOperationException]::new("$Operation exit code was unavailable.", $_.Exception) }
    if ($exitCode -isnot [int]) { throw "$Operation exit code was unavailable." }
    if ($exitCode -ne 0) { throw "$Operation returned exit code $exitCode." }
}

function Read-PowerCfg {
    param([ValidateSet('/GETACTIVESCHEME', '/LIST')][string]$Argument)
    $powerCfg = Join-Path ([Environment]::GetFolderPath('System')) 'powercfg.exe'
    $process = Start-OwnedProcess $powerCfg @($Argument) -CaptureOutput
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        Wait-OwnedProcess $process 12 "Read-only powercfg $Argument"
        return $output.GetAwaiter().GetResult()
    } finally { $process.Dispose() }
}

function Read-PowerInventory {
    $guid = '(?i)[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}'
    $active = [regex]::Matches((Read-PowerCfg '/GETACTIVESCHEME'), $guid)
    $all = @([regex]::Matches((Read-PowerCfg '/LIST'), $guid) |
        ForEach-Object { $_.Value.ToLowerInvariant() } | Sort-Object -Unique)
    if ($active.Count -ne 1 -or $active[0].Value -notin $all) {
        throw 'The active runner scheme or plan inventory could not be verified.'
    }
    return $active[0].Value.ToLowerInvariant() + ':' + ($all -join ',')
}

function Assert-PowerUnchanged {
    Assert-GuestBatteryFlag ([VoltManagerInstallerPowerStatus]::ReadBatteryFlag())
    if ((Read-PowerInventory) -ne $state.PowerBefore) { throw 'The runner power plan or inventory unexpectedly changed.' }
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
    $quietUninstall = '"' + $uninstaller + '" /uninstall /SILENT'
    if ($registration.DisplayVersion -ne "$ExpectedVersion$suffix" -or $registration.InstallLocation -ne $installDir -or
        $registration.QuietUninstallString -ne $quietUninstall) {
        throw 'Installed registry location, version or uninstaller command does not match Setup.'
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
    # Run B from outside the target: the registered in-place launcher would
    # keep its own image mapped while waiting for the silent staged child.
    # Assert-Installation already proved the registered copy equals this B.
    $settingsFile = Join-Path $appData 'settings.json'
    if (Test-Path -LiteralPath $settingsFile -PathType Leaf) {
        $activeSettings = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json -AsHashtable
        if ($activeSettings.Contains('planGuidMap') -and $activeSettings['planGuidMap'] -and $activeSettings['planGuidMap'].Count -gt 0) { throw 'Unexpected application-managed power plans.' }
    }
    $process = Start-OwnedProcess $candidate @('/uninstall', '/SILENT', '--target', $installDir, '--lang', 'en')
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
        welcomeCompleted = $true; tourCompleted = $true; language = 'en'; rules = @(); planGuidMap = @{}
    }
    [void][IO.Directory]::CreateDirectory($appData)
    $settings | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $appData 'settings.json') -Encoding utf8
    New-Item -ItemType Directory -Path (Split-Path -Parent $dataMarker) | Out-Null
    'VoltManager installer smoke synthetic data only' | Set-Content -LiteralPath $dataMarker -Encoding utf8
    $state.MarkerHash = (Get-FileHash -LiteralPath $dataMarker -Algorithm SHA256).Hash

    Assert-PowerUnchanged
    $launchedAt = [DateTime]::Now
    $launcher = Start-OwnedProcess $appExe
    try {
        $launcherId = $launcher.Id
        $state.OldApp = Wait-Evidence 'the old installed app window' 30 {
            Find-OwnedAppWindow -StartedAfter $launchedAt -LauncherId $launcherId
        }
        if ($state.OldApp.Id -ne $launcherId) {
            # Delegation must succeed; the PID passed to Setup is still the living WPF app.
            Wait-OwnedProcess $launcher 10 'Old app supervisor delegation'
        }
    } finally { $launcher.Dispose() }
}

function Find-OwnedAppWindow([DateTime]$StartedAfter, [int]$LauncherId = 0, [int]$ExcludeId = 0) {
    $observations = @()
    foreach ($process in (Get-Process -Name VoltManager -ErrorAction SilentlyContinue)) {
        $keep = $false
        try {
            $observedId = $process.Id
            if ($observedId -eq $ExcludeId -or $process.HasExited -or $process.Path -ne $appExe -or
                $process.SessionId -ne $runnerSessionId -or $process.MainWindowHandle -eq [IntPtr]::Zero) {
                continue
            }
            $observedStart = $process.StartTime
            if ($observedStart -lt $StartedAfter) { continue }
            if ($LauncherId -and $observedId -ne $LauncherId) {
                # On normal launch VoltManager starts a supervisor then exits. Prove
                # the fresh installed window belongs to that launch, not merely a name.
                $child = Get-CimInstance Win32_Process -Filter "ProcessId=$observedId"
                if (-not $child) { continue }
                $parent = Get-CimInstance Win32_Process -Filter "ProcessId=$($child.ParentProcessId)"
                if (-not $parent -or $parent.ExecutablePath -ne $supervisorExe -or
                    $parent.ParentProcessId -ne $LauncherId -or $parent.SessionId -ne $runnerSessionId -or
                    $parent.CreationDate -lt $StartedAfter) { continue }
            }
            $observations += @{ Process = $process; Id = $observedId; Started = $observedStart }
            $keep = $true
        } catch [InvalidOperationException] {
            if (-not $process.HasExited) { throw }
        } finally {
            if (-not $keep) { $process.Dispose() }
        }
    }
    if ($observations.Count -gt 1) {
        foreach ($observation in $observations) { $observation.Process.Dispose() }
        throw 'The installed app window does not have a unique process identity.'
    }
    if ($observations.Count -eq 1) {
        $observation = $observations[0]
        $owned = $observation.Process
        try {
            # Get-Process enumerates a PID. Keep a handle while the process is live,
            # so a later bounded wait can still read its exit status. Process owns
            # this handle; the lifecycle retains and disposes that same wrapper.
            try { $retainedHandle = $owned.SafeHandle }
            catch { throw [InvalidOperationException]::new('Could not retain the owned app process handle.', $_.Exception) }
            if ($null -eq $retainedHandle -or $retainedHandle.IsClosed -or $retainedHandle.IsInvalid) {
                throw 'Could not retain the owned app process handle.'
            }
            $owned.Refresh()
            if ($owned.HasExited -or $owned.Id -ne $observation.Id -or $owned.StartTime -ne $observation.Started -or
                $owned.Path -ne $appExe -or $owned.SessionId -ne $runnerSessionId -or
                $owned.MainWindowHandle -eq [IntPtr]::Zero) {
                throw 'The owned app process changed before its exit status could be retained.'
            }
            return $owned
        } catch {
            $owned.Dispose()
            throw
        }
    }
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
    if ($Process.HasExited -or $Process.MainModule.FileName -ne $appExe -or
        $Process.SessionId -ne $runnerSessionId -or -not $Process.CloseMainWindow()) {
        throw "Could not request the owned $Label app to exit."
    }
    Wait-OwnedProcess $Process 20 "$Label app shutdown"
}

function Invoke-RealUpdate {
    Assert-PowerUnchanged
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
            Find-OwnedAppWindow -StartedAfter $updateStart -ExcludeId $oldPid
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
        VerifyCandidate = { Assert-Installation $Version $Channel $candidate; Assert-PowerUnchanged }
        UninstallCandidate = { Invoke-SilentUninstall }
        VerifyRemoved = { Assert-NoInstallation; Assert-PowerUnchanged }
        InstallPrevious = { Invoke-SilentInstall $previous }
        VerifyPrevious = { Assert-Installation $PreviousVersion 'stable' $previous; Assert-PowerUnchanged }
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

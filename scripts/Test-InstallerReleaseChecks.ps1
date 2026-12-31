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

$ciRef = 'Albix4563/VoltManager/.github/workflows/ci.yml@refs/pull/42/merge'
$releaseRef = 'Albix4563/VoltManager/.github/workflows/release.yml@refs/heads/Dev'
$reusedFromPr = 'Albix4563/VoltManager/.github/workflows/another-caller.yml@refs/pull/42/merge'
foreach ($context in @(
    @{ Mode = 'Release'; EventName = 'push'; Job = 'package'; WorkflowRef = $releaseRef; Expected = $true },
    @{ Mode = 'PullRequest'; EventName = 'pull_request'; Job = 'build-and-test'; WorkflowRef = $ciRef; Expected = $true },
    @{ Mode = 'PullRequest'; EventName = ''; Job = ''; WorkflowRef = ''; Expected = $false },
    @{ Mode = 'PullRequest'; EventName = 'workflow_dispatch'; Job = 'build-and-test'; WorkflowRef = $ciRef; Expected = $false },
    @{ Mode = 'PullRequest'; EventName = 'workflow_call'; Job = 'build-and-test'; WorkflowRef = $ciRef; Expected = $false },
    @{ Mode = 'PullRequest'; EventName = 'pull_request'; Job = 'build-and-test'; WorkflowRef = $reusedFromPr; Expected = $false },
    @{ Mode = 'PullRequest'; EventName = 'push'; Job = 'build-and-test'; WorkflowRef = $releaseRef; Expected = $false },
    @{ Mode = 'PullRequest'; EventName = 'pull_request_target'; Job = 'build-and-test'; WorkflowRef = $ciRef; Expected = $false },
    @{ Mode = 'PullRequest'; EventName = 'pull_request'; Job = 'package'; WorkflowRef = $ciRef; Expected = $false },
    @{ Mode = 'Release'; EventName = 'pull_request'; Job = 'package'; WorkflowRef = $ciRef; Expected = $false },
    @{ Mode = 'Release'; EventName = 'workflow_dispatch'; Job = 'package'; WorkflowRef = $releaseRef; Expected = $false }
)) {
    $expected = $context.Expected
    $context.Remove('Expected')
    Assert-Equal $expected (Test-InstallerRunMode @context) 'authorized mode, event and job'
}
Assert-Equal 'Skip' (Get-InstallerChangeDisposition 0) 'irrelevant PR diff'
Assert-Equal 'Run' (Get-InstallerChangeDisposition 1) 'installer-relevant PR diff'
foreach ($code in 2, 128, 129) {
    $diffCode = $code
    Expect-Failure { Get-InstallerChangeDisposition $diffCode } 'Could not compare'
}

Assert-GuestBatteryFlag 128
foreach ($flag in 0, 1, 2, 8, 129, 255) {
    $badFlag = $flag
    Expect-Failure { Assert-GuestBatteryFlag $badFlag } 'positively report no system battery'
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

# Load only the exact, side-effect-free function definition, never the Windows
# script entry point, into a scope with fake process and CIM observations.
& {
    $tokens = $errors = $null
    $nativePath = Join-Path $PSScriptRoot 'Test-InstallerLifecycle.ps1'
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($nativePath, [ref]$tokens, [ref]$errors)
    if ($errors) { throw 'The Windows lifecycle script failed to parse.' }
    foreach ($requiredFunction in @('Find-OwnedAppWindow', 'Wait-OwnedProcess', 'Close-OwnedApp')) {
        $definition = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
                $node.Name -eq $requiredFunction
        }, $true)
        if (-not $definition) { throw "Missing native adapter function: $requiredFunction" }
        . ([scriptblock]::Create($definition.Extent.Text))
    }

    $appExe = 'fake/owned/VoltManager.exe'
    $supervisorExe = 'fake/owned/VoltManager.Supervisor.exe'
    $runnerSessionId = 2
    $after = [DateTime]'2020-06-01T10:00:00'
    function New-FakeProcess($Id, $Path, $Session, $Start, $Handle) {
        $fake = [pscustomobject]@{
            Id = $Id; Path = $Path; SessionId = $Session
            MainWindowHandle = $Handle; HasExited = $false
            MainModule = [pscustomobject]@{ FileName = $Path }
            ObservedStart = $Start; PinnedStart = $Start; CachedStart = $null
            PinnedPath = $Path; PinnedSession = $Session; PinnedWindow = $Handle
            UnpinnedStartReads = 0; UnpinnedCimReads = 0; ExitOnLineage = $false
            PinnedParentId = $null
            Pinned = $false; Closed = $false; PinReads = 0; CloseCalls = 0
            WaitCalls = 0; ExitReads = 0; ReportedCode = 0; Timeout = $false
            PinMode = 'valid'; ProcessDisposed = $false; HandleDisposed = $false
        }
        $fake | Add-Member -MemberType ScriptMethod -Name Refresh -Value {
            if ($this.Pinned) {
                $this.Path = $this.PinnedPath
                $this.SessionId = $this.PinnedSession
                $this.MainWindowHandle = $this.PinnedWindow
                $this.MainModule.FileName = $this.PinnedPath
            }
        }
        $fake | Add-Member -MemberType ScriptMethod -Name Dispose -Value { $this.ProcessDisposed = $true }
        $fake | Add-Member -MemberType ScriptProperty -Name StartTime -Value {
            if (-not $this.Pinned) { $this.UnpinnedStartReads++ }
            # .NET caches this value for the wrapper even across Refresh().
            if ($null -eq $this.CachedStart) {
                $this.CachedStart = if ($this.Pinned) { $this.PinnedStart } else { $this.ObservedStart }
            }
            return $this.CachedStart
        }
        $fake | Add-Member -MemberType ScriptProperty -Name SafeHandle -Value {
            $this.PinReads++
            if ($this.PinMode -eq 'unavailable') { return $null }
            $this.Pinned = $true
            $handle = [pscustomobject]@{
                IsClosed = $this.PinMode -eq 'closed'; IsInvalid = $this.PinMode -eq 'invalid'; Owner = $this
            }
            $handle | Add-Member -MemberType ScriptMethod -Name Dispose -Value { $this.Owner.HandleDisposed = $true }
            return $handle
        }
        $fake | Add-Member -MemberType ScriptMethod -Name CloseMainWindow -Value {
            $this.CloseCalls++
            $this.Closed = $true
            return $true
        }
        $fake | Add-Member -MemberType ScriptMethod -Name WaitForExit -Value {
            param($Milliseconds)
            $this.WaitCalls++
            if ($this.Timeout) { return $false }
            $this.HasExited = $true
            return $true
        }
        $fake | Add-Member -MemberType ScriptProperty -Name ExitCode -Value {
            $this.ExitReads++
            if (-not $this.Pinned) { return $null }
            return $this.ReportedCode
        }
        return $fake
    }
    function Get-Process {
        [CmdletBinding()]param([string]$Name)
        if ($Name -ne 'VoltManager') { throw 'Unexpected process inventory request.' }
        $fixtureProcesses
    }
    function Get-CimInstance($ClassName, $Filter) {
        if ($ClassName -ne 'Win32_Process' -or $Filter -notmatch '^ProcessId=(\d+)$') {
            throw 'Unexpected CIM query.'
        }
        $id = [int]$Matches[1]
        foreach ($window in $fixtureProcesses) {
            if ($window.Id -ne $id) { continue }
            if (-not $window.Pinned) { $window.UnpinnedCimReads++ }
            if ($window.ExitOnLineage) { $window.HasExited = $true }
            if ($window.Pinned -and $null -ne $window.PinnedParentId) {
                return @{ ParentProcessId = $window.PinnedParentId }
            }
        }
        $processTree[$id]
    }

    $valid = New-FakeProcess 11 $appExe 2 $after.AddSeconds(1) 1
    $foreign = New-FakeProcess 12 'fake/other/VoltManager.exe' 2 $after.AddSeconds(1) 1
    $remote = New-FakeProcess 13 $appExe 9 $after.AddSeconds(1) 1
    $old = New-FakeProcess 14 $appExe 2 $after.AddSeconds(-1) 1
    $wrongParent = New-FakeProcess 15 $appExe 2 $after.AddSeconds(1) 1
    $hidden = New-FakeProcess 16 $appExe 2 $after.AddSeconds(1) 0
    $processTree = @{
        11 = @{ ParentProcessId = 20 }
        15 = @{ ParentProcessId = 21 }
        20 = @{ ParentProcessId = 10; ExecutablePath = $supervisorExe; SessionId = 2; CreationDate = $after }
        21 = @{ ParentProcessId = 9; ExecutablePath = $supervisorExe; SessionId = 2; CreationDate = $after }
    }
    $fixtureProcesses = @($foreign, $remote, $old, $wrongParent, $hidden, $valid)
    Assert-Equal 11 (Find-OwnedAppWindow -StartedAfter $after -LauncherId 10).Id 'fresh exact supervised child'
    foreach ($unrelated in $foreign, $remote, $hidden) {
        Assert-Equal 0 $unrelated.PinReads 'do not retain handles to unrelated processes'
    }
    Assert-Equal $null (Find-OwnedAppWindow -StartedAfter $after -LauncherId 88) 'reject wrong launcher provenance'
    $fixtureProcesses = @($old, $foreign, $remote, $hidden, $valid)
    Assert-Equal 11 (Find-OwnedAppWindow -StartedAfter $after -ExcludeId 14).Id 'fresh exact update relaunch'
    Assert-Equal $null (Find-OwnedAppWindow -StartedAfter $after -ExcludeId 11) 'reject excluded old app identity'
    $duplicate1 = New-FakeProcess 11 $appExe 2 $after.AddSeconds(1) 1
    $duplicate2 = New-FakeProcess 17 $appExe 2 $after.AddSeconds(2) 1
    $fixtureProcesses = @($duplicate1, $duplicate2)
    Expect-Failure { Find-OwnedAppWindow -StartedAfter $after } 'does not have a unique process identity'
    foreach ($duplicate in $duplicate1, $duplicate2) {
        Assert-Equal $true $duplicate.ProcessDisposed 'ambiguous handles are disposed through their wrappers'
        Assert-Equal $false $duplicate.HandleDisposed 'do not separately dispose ambiguous Process-owned handles'
    }

    # A wrapper can observe one PID occupant, then retain a handle to another.
    # A first StartTime lookup before the pin would cache the former occupant.
    $stale = New-FakeProcess 11 $appExe 2 $after.AddSeconds(1) 1
    $stale.PinnedStart = $after.AddSeconds(-1)
    $fixtureProcesses = @($stale)
    Assert-Equal $null (Find-OwnedAppWindow -StartedAfter $after -LauncherId 10) 'reject stale start from retained handle'
    Assert-Equal 0 $stale.UnpinnedStartReads 'never cache a start time before retaining the handle'
    Assert-Equal $true $stale.ProcessDisposed 'discard the stale wrapper'

    $wrongLineage = New-FakeProcess 11 $appExe 2 $after.AddSeconds(1) 1
    $wrongLineage.PinnedParentId = 21
    $fixtureProcesses = @($wrongLineage)
    Assert-Equal $null (Find-OwnedAppWindow -StartedAfter $after -LauncherId 10) 'verify lineage of retained process'
    Assert-Equal 0 $wrongLineage.UnpinnedCimReads 'never query the candidate lineage before retaining its handle'
    Assert-Equal $true $wrongLineage.ProcessDisposed 'discard the unrelated wrapper'

    foreach ($loss in 'path', 'session', 'window', 'process') {
        $window = New-FakeProcess 11 $appExe 2 $after.AddSeconds(1) 1
        switch ($loss) {
            path { $window.PinnedPath = 'fake/other/VoltManager.exe' }
            session { $window.PinnedSession = 9 }
            window { $window.PinnedWindow = [IntPtr]::Zero }
            process { $window.ExitOnLineage = $true }
        }
        $fixtureProcesses = @($window)
        Assert-Equal $null (Find-OwnedAppWindow -StartedAfter $after -LauncherId 10) "reject loss of $loss during validation"
        Assert-Equal $true $window.ProcessDisposed 'discard wrapper after liveness loss'
    }

    # An enumerated wrapper loses exit status unless it retains a live handle.
    # This first case reproduces the hosted failure on the old adapter.
    foreach ($label in 'old', 'updated') {
        $window = New-FakeProcess 11 $appExe 2 $after.AddSeconds(1) 1
        $fixtureProcesses = @($window)
        $owned = if ($label -eq 'old') { Find-OwnedAppWindow -StartedAfter $after -LauncherId 10 }
            else { Find-OwnedAppWindow -StartedAfter $after -ExcludeId 14 }
        Close-OwnedApp $owned $label
        Assert-Equal $true ([object]::ReferenceEquals($owned, $window)) 'same live wrapper'
        Assert-Equal 0 $window.UnpinnedStartReads 'first StartTime read uses retained handle'
        Assert-Equal 0 $window.UnpinnedCimReads 'lineage read follows handle retention'
        Assert-Equal 1 $window.PinReads 'retained handle before close'
        Assert-Equal $true $window.Closed 'cooperative close'
        Assert-Equal 1 $window.WaitCalls 'one bounded wait'
        Assert-Equal 1 $window.ExitReads 'one explicit exit-code observation'
        Assert-Equal $false $window.HandleDisposed 'do not dispose Process-owned handle separately'
        Assert-Equal $false $window.ProcessDisposed 'close helper leaves disposal to lifecycle owner'
    }

    foreach ($mode in 'unavailable', 'invalid', 'closed') {
        $window = New-FakeProcess 11 $appExe 2 $after.AddSeconds(1) 1
        $window.PinMode = $mode
        $fixtureProcesses = @($window)
        Expect-Failure { Find-OwnedAppWindow -StartedAfter $after -LauncherId 10 } 'owned app process'
        Assert-Equal 0 $window.CloseCalls 'untrusted process never receives close request'
        Assert-Equal $true $window.ProcessDisposed 'unadopted process wrapper is disposed'
        Assert-Equal $false $window.HandleDisposed 'no separate handle disposal on rejection'
    }

    foreach ($scenario in @(
        @{ Code = $null; Timeout = $false; Error = 'exit code was unavailable'; Reads = 1 },
        @{ Code = '0'; Timeout = $false; Error = 'exit code was unavailable'; Reads = 1 },
        @{ Code = 7; Timeout = $false; Error = 'returned exit code 7'; Reads = 1 },
        @{ Code = 259; Timeout = $false; Error = 'returned exit code 259'; Reads = 1 },
        @{ Code = 0; Timeout = $true; Error = 'did not finish in time'; Reads = 0 }
    )) {
        $window = New-FakeProcess 11 $appExe 2 $after.AddSeconds(1) 1
        $window.Pinned = $true
        $window.ReportedCode = $scenario.Code
        $window.Timeout = $scenario.Timeout
        Expect-Failure { Wait-OwnedProcess $window 20 'synthetic app shutdown' } $scenario.Error
        Assert-Equal $scenario.Reads $window.ExitReads 'read exit code only after successful wait'
    }

}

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
        Expect-Failure { & $native $installer $installer $version '1.2.2' 'stable' -Mode PullRequest } 'disposable, interactive Windows packaging runner'
    }
} finally {
    # This directory and every entry were created by this synthetic test.
    Remove-Item -LiteralPath $directory -Recurse -Force
}
Write-Host 'PASS: lifecycle order and fail-fast gates; battery flags, app identity and retained exit evidence; handoff tampering and missing assets; no installer executed.'

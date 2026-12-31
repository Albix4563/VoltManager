# Temporary one-PR evidence only. Never invoke Setup or an application on a user's machine.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Refs = [ordered]@{
    A = 'b6b61a99643147871f1b4539339eefc04c130b25'
    B = 'b412d8b031335f395930337c1b251238dfeb2d5a'
    C = $null
}
$CoreTree = '78f3888af51aa259adfc0acb5f81bbad8523f82a'
$State = @{ WebView = $null; Machine = $null; Runtime = $null; OS = $null }

function Require([bool]$Condition, [string]$Code) {
    if (-not $Condition) { throw [InvalidOperationException]::new("Evidence gate: $Code") }
}

function Read-Git([string[]]$Arguments) {
    $value = @(& git @Arguments 2>$null)
    Require ($LASTEXITCODE -eq 0) 'git read'
    $value
}

function Confirm-Revisions {
    Require ($env:GITHUB_ACTIONS -ceq 'true' -and $env:RUNNER_ENVIRONMENT -ceq 'github-hosted' -and $env:RUNNER_OS -ceq 'Windows' -and
        $env:GITHUB_EVENT_NAME -ceq 'pull_request' -and $env:GITHUB_REPOSITORY -ceq 'Albix4563/VoltManager' -and
        $env:GITHUB_BASE_REF -ceq 'Dev' -and $env:GITHUB_HEAD_REF -ceq 'dot/review-141-installer-engine' -and
        $env:GITHUB_WORKFLOW_REF -cmatch '^Albix4563/VoltManager/\.github/workflows/ci\.yml@refs/pull/\d+/merge$' -and
        $env:GITHUB_JOB -ceq 'issue141-comparison' -and $env:GITHUB_REF -cmatch '^refs/pull/\d+/merge$' -and
        $env:ISSUE141_HEAD_REPO -ceq $env:GITHUB_REPOSITORY -and $env:ISSUE141_HEAD_SHA -cmatch '^[0-9a-f]{40}$') 'direct hosted PR'
    $parents = (Read-Git @('rev-list','--parents','-n','1','HEAD')) -split ' '
    Require ($parents.Count -eq 3 -and $parents[0] -ceq $env:GITHUB_SHA -and
        $parents[2] -ceq $env:ISSUE141_HEAD_SHA) 'PR merge and head'
    if ($parents[1] -cne $Refs.B) {
        # The only authorized moving-base exception is a standalone test-script hotfix.
        # Each first-parent step, and its cumulative tree delta, must be confined to that file.
        $allowed = 'scripts/Test-InstallerReleaseContract.mjs'
        Require ((Read-Git @('merge-base',$Refs.B,$parents[1])) -ceq $Refs.B) 'base ancestry'
        $net = @(Read-Git @('diff','--name-only','--no-renames',$Refs.B,$parents[1],'--'))
        Require ($net.Count -eq 1 -and $net[0] -ceq $allowed) 'base hotfix only'
        $steps = @(Read-Git @('rev-list','--first-parent','--reverse',"$($Refs.B)..$($parents[1])"))
        Require ($steps.Count -gt 0) 'hotfix history'
        $prev = $Refs.B
        foreach ($sha in $steps) {
            Require ((Read-Git @('rev-parse',"$sha^1")) -ceq $prev) 'hotfix first-parent chain'
            $delta = @(Read-Git @('diff','--name-only','--no-renames',$prev,$sha,'--'))
            Require ($delta.Count -eq 1 -and $delta[0] -ceq $allowed) 'hotfix changed only contract script'
            $prev = $sha
        }
        Require ($prev -ceq $parents[1]) 'hotfix endpoint'
    }
    $toolParents = (Read-Git @('rev-list','--parents','-n','1',$parents[2])) -split ' '
    Require ($toolParents.Count -eq 2 -and $toolParents[0] -ceq $parents[2] -and
        $toolParents[1] -cmatch '^[0-9a-f]{40}$') 'instrumentation parent'
    $core = $toolParents[1]
    # Commit metadata may be reconstructed on publication. Only the single parent of the
    # actual PR head can serve as C, and its complete tree must match the reviewed product.
    Require ((Read-Git @('merge-base',$Refs.B,$core)) -ceq $Refs.B) 'core ancestry'
    Require ((Read-Git @('rev-parse',"$core^{tree}")) -ceq $CoreTree) 'reviewed core tree'
    $changed = @(Read-Git @('diff','--name-only','--no-renames',$core,$parents[2],'--'))
    Require (($changed -join '|') -ceq '.github/workflows/ci.yml|scripts/Measure-Issue141.ps1') 'tooling-only delta'
    foreach ($sha in $Refs.A,$Refs.B,$core) {
        Require ((Read-Git @('rev-parse',"$sha^{commit}")) -ceq $sha) 'immutable revision'
    }
    return $core
}

function Install-BenchmarkInputs([string]$Root) {
    # "Inputs" are local publish directories, not an installed app. No build.ps1/payload/Setup.
    $flags = @('-c','Release','-r','win-x64','--self-contained','true','-p:PublishReadyToRun=true',
        '-p:VoltManagerValidationHooks=true','-p:IncludeSourceRevisionInInformationalVersion=false','--nologo','-v:quiet')
    foreach ($key in $Refs.Keys) {
        $sha = $Refs[$key]; $work = Join-Path $Root "ref-$key"
        & git worktree add --quiet --detach $work $sha *> (Join-Path $Root 'git.log')
        Require ($LASTEXITCODE -eq 0 -and (Read-Git @('-C',$work,'rev-parse','HEAD')) -ceq $sha) 'clean worktree'
        $projectRoot = Join-Path $work 'src'; $stamp = "-p:InformationalVersion=1.0.0+$sha"
        foreach ($project in 'VoltManager','VoltManager.Supervisor') {
            $single = if ($project -ceq 'VoltManager.Supervisor') {'true'} else {'false'}
            & dotnet publish (Join-Path $projectRoot "$project/$project.csproj") @flags $stamp "-p:PublishSingleFile=$single" -o (Join-Path $Root "$key-$project") *> (Join-Path $Root "publish-$key-$project.log")
            Require ($LASTEXITCODE -eq 0) 'publish application/supervisor'
        }
        foreach ($project in 'VoltManager','VoltManager.Supervisor') {
            $file = Join-Path $Root "$key-$project/$project.exe"
            Require ([IO.File]::Exists($file) -and [Diagnostics.FileVersionInfo]::GetVersionInfo($file).ProductVersion -ceq "1.0.0+$sha") 'published image identity'
        }
    }
    # Always run the *one* Dev-base harness executable, not dotnet run or different ref-specific harnesses.
    & dotnet publish (Join-Path $Root 'ref-B/tests/VoltManager.WindowsHarness/VoltManager.WindowsHarness.csproj') -c Release -r win-x64 --self-contained false -p:VoltManagerValidationHooks=true -o (Join-Path $Root 'harness') --nologo -v:quiet *> (Join-Path $Root 'publish-harness.log')
    Require ($LASTEXITCODE -eq 0 -and [IO.File]::Exists((Join-Path $Root 'harness/VoltManager.WindowsHarness.exe'))) 'publish common harness'
}

function Read-Clock {
    $low = [Diagnostics.Stopwatch]::GetTimestamp()
    $utc = [datetime]::UtcNow
    $high = [Diagnostics.Stopwatch]::GetTimestamp()
    return @{ Low=$low; Utc=$utc; High=$high }
}

function Confirm-ReadyMarker($Run, $Markers, [string]$Scenario, $Before, $After) {
    $frequency = [double][Diagnostics.Stopwatch]::Frequency
    $stage = if ($Scenario -ceq 'dashboard-active') {'dashboard_ready'} else {'tray_ready'}
    $matchesStage = @($Markers | Where-Object { $_.pid -eq $Run.AppProcessId -and $_.stage -ceq $stage })
    Require ($matchesStage.Count -gt 0) 'required marker for measured PID'
    $ticks = [long](($matchesStage | Measure-Object ticks -Minimum).Minimum)
    Require ($Before.Low -le $ticks -and $ticks -le $After.High) 'marker in invocation'
    Require (($Before.High-$Before.Low)/$frequency -le 0.05 -and ($After.High-$After.Low)/$frequency -le 0.05) 'clock calibration jitter'
    $latest1 = $Before.Utc.AddSeconds(($ticks-$Before.Low)/$frequency)
    $latest2 = $After.Utc.AddSeconds(($ticks-$After.Low)/$frequency)
    Require ([math]::Abs(($latest2-$latest1).TotalSeconds) -le 0.20) 'wall and monotonic clock agreement'
    $start = ([datetimeoffset]$Run.MeasurementStartedUtc).UtcDateTime
    Require ($latest1.AddMilliseconds(250) -le $start -and $latest2.AddMilliseconds(250) -le $start) 'ready before RAM measurement'
}

function Positive($n) { return ($null -ne $n -and $n -isnot [string] -and [double]::IsFinite([double]$n) -and [double]$n -gt 0) }

function Confirm-Memory($r) {
    Require ((Positive $r.SampleCount) -and $r.SampleCount -ge 20 -and $r.SampleCount -eq $r.LiveTargetSampleCount -and
        $r.SampleCount -eq $r.PrivateBytesSampleCount -and $r.SampleCount -eq $r.WorkingSetSampleCount -and
        $r.SettledSeconds -eq 15 -and $r.MeasuredSeconds -ge 29 -and (($r.MeasurementEndedUtc -as [datetimeoffset])-($r.MeasurementStartedUtc -as [datetimeoffset])).TotalSeconds -ge 29) 'complete >=29s memory window'
    Require ((Positive $r.PrivateBytesAverage) -and (Positive $r.WorkingSetAverage) -and (Positive $r.PrivateBytesMax) -and
        $r.PrivateBytesMax -ge $r.PrivateBytesAverage -and $r.MaxProcessCount -ge 2 -and
        $r.SampledProcessIds -contains $r.AppProcessId -and $r.SampledProcessIds -contains $r.RootProcessId) 'complete process-group memory'
}

function Confirm-Environment($r, [bool]$WithRam) {
    Require ($r.Renderer -ceq 'hardware' -and ([string]$r.WebViewRuntime) -cmatch '^\d+(?:\.\d+){2,3}(?: [a-zA-Z]+)?$' -and
        -not [string]::IsNullOrWhiteSpace($r.Machine)) 'renderer and WebView runtime'
    $keys = @('WebView','Machine')
    if ($WithRam) { $keys += @('Runtime','OS') }
    foreach ($k in $keys) {
        $property = @{WebView='WebViewRuntime';Machine='Machine';Runtime='Runtime';OS='Os'}[$k]; $actual = [string]$r.$property
        Require (-not [string]::IsNullOrWhiteSpace($actual)) 'environment value'
        if ($null -eq $State[$k]) { $State[$k]=$actual }
        Require ($State[$k] -ceq $actual) 'same runner and runtime'
    }
}

function Start-Isolated([string]$Harness,[string[]]$Arguments,[string]$Directory) {
    # Do not let app processes inherit GitHub runner tokens or general workflow environment.
    $start = [Diagnostics.ProcessStartInfo]::new($Harness)
    $start.UseShellExecute=$false; $start.WorkingDirectory=$Directory; $start.Environment.Clear()
    foreach ($key in 'Path','SystemRoot','windir','ProgramFiles','ProgramFiles(x86)','ProgramW6432','ProgramData','CommonProgramFiles','CommonProgramFiles(x86)','ComSpec','PATHEXT','TEMP','TMP','USERPROFILE','LOCALAPPDATA','APPDATA','DOTNET_ROOT','NUMBER_OF_PROCESSORS','PROCESSOR_ARCHITECTURE') {
        $value=[Environment]::GetEnvironmentVariable($key)
        if ($value) { $start.Environment[$key]=$value }
    }
    foreach ($key in 'HTTP_PROXY','HTTPS_PROXY','ALL_PROXY') { $start.Environment[$key]='http://127.0.0.1:9' }
    $start.Environment['NO_PROXY']='localhost,127.0.0.1,::1'
    $start.Environment['WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS']='--disable-background-networking --disable-component-update --proxy-server=http://127.0.0.1:9'
    $start.Environment['DOTNET_CLI_TELEMETRY_OPTOUT']='1'
    foreach ($arg in $Arguments) { $start.ArgumentList.Add($arg) }
    $start.RedirectStandardOutput=$true; $start.RedirectStandardError=$true
    $process=[Diagnostics.Process]::Start($start)
    try {
        $out=$process.StandardOutput.ReadToEndAsync(); $err=$process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(125000)) { try { $process.Kill($true) } catch { }; throw [InvalidOperationException]::new('Evidence gate: harness timeout') }
        Require ($process.ExitCode -eq 0) 'native harness did not complete'
        $null=$out.GetAwaiter().GetResult(); $null=$err.GetAwaiter().GetResult()
    } finally { $process.Dispose() }
}

function Measure-Case([string]$Root,[string]$Key,[string]$Scenario,[int]$Round,[bool]$Warmup=$false) {
    $memory=$Scenario -in @('dashboard-active','tray-no-widgets')
    $mode=if ($memory) {'app-benchmark'} else {'startup-benchmark'}
    $output=Join-Path $Root "out-$Scenario-$Round-$Key-$Warmup"
    $null=New-Item $output -ItemType Directory -ErrorAction Stop
    $app=Join-Path $Root "$Key-VoltManager/VoltManager.exe"; $sup=Join-Path $Root "$Key-VoltManager.Supervisor/VoltManager.Supervisor.exe"
    $arguments=@('--mode',$mode,'--renderer','hardware','--iteration',"$Round",'--app',$app,'--supervisor',$sup,'--label',$Key,'--output',$output)
    if ($memory) { $arguments+=@('--scenario',$Scenario,'--settle-seconds','15','--measure-seconds','30') }
    else {
        $profile=if ($Scenario -ceq 'fresh') { Join-Path $output 'new-profile' } else { Join-Path $Root "reused-$Key" }
        $arguments+=@('--profile-root',$profile,'--profile-mode',$Scenario)
    }
    $before=Read-Clock
    Start-Isolated (Join-Path $Root 'harness/VoltManager.WindowsHarness.exe') $arguments $output
    $after=Read-Clock
    $report=if ($memory) {'benchmark-run.json'} else {'startup-run.json'}
    $r=Get-Content (Join-Path $output $report) -Raw | ConvertFrom-Json
    Require ($r.Label -ceq $Key -and $r.Iteration -eq $Round -and $r.SupervisorPath -ieq $sup -and $r.AppPath -ieq $app) 'ref, supervisor and run identity'
    Confirm-Environment $r $memory
    if ($memory) {
        Require ($r.Scenario -ceq $Scenario -and $r.Commit -ceq "1.0.0+$($Refs[$Key])" -and $r.SupervisorCommit -ceq $r.Commit) 'RAM app/supervisor revision'
        Confirm-Memory $r
        $markers=@(Get-Content (Join-Path $output 'isolated-appdata/VoltManager/startup-events.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
        Confirm-ReadyMarker $r $markers $Scenario $before $after
        return @{privateMiB=$r.PrivateBytesAverage/1MB;peakPrivateMiB=$r.PrivateBytesMax/1MB;workingSetMiB=$r.WorkingSetAverage/1MB}
    }
    Require ($r.Status -ceq 'passed' -and $r.Revision -ceq "1.0.0+$($Refs[$Key])" -and $r.ProfileMode -ceq $Scenario -and $r.ProfileRoot -ieq $profile -and
        (Positive $r.StartupLatencyMs) -and $r.StageLatenciesMs.dashboard_ready -eq $r.StartupLatencyMs -and $r.TimestampFrequency -eq [Diagnostics.Stopwatch]::Frequency) 'operational startup'
    return @{dashboardMs=$r.StartupLatencyMs}
}

function Get-Summary([double[]]$Sample) {
    Require ($Sample.Count -in @(3,6)) 'complete paired cohort'
    $ordered=@($Sample | Sort-Object); $n=$ordered.Count; $lo=[int][Math]::Floor(($n-1)/2); $hi=[int][Math]::Floor($n/2)
    return [ordered]@{n=$n; median=[math]::Round(($ordered[$lo]+$ordered[$hi])/2,3); min=[math]::Round($ordered[0],3); max=[math]::Round($ordered[-1],3)}
}

function Complete-Cohort([object[]]$Rounds) {
    $result=[ordered]@{}
    foreach ($metric in ($Rounds[0]['A'].Keys | Sort-Object)) {
        $row=[ordered]@{}
        foreach ($name in 'A','B','C','C-A','B-A','C-B') {
            $values=@(foreach ($round in $Rounds) {
                if ($name.Length -eq 1) { [double]$round[$name][$metric] }
                else { [double]$round[$name.Substring(0,1)][$metric] - [double]$round[$name.Substring(2,1)][$metric] }
            })
            $row[$name]=Get-Summary $values
        }
        $result[$metric]=$row
    }
    return $result
}

function Invoke-Comparison {
    $Refs.C=Confirm-Revisions
    Require ([Environment]::UserInteractive) 'interactive hosted desktop required'
    $root=Join-Path $env:RUNNER_TEMP ("volt141-"+[guid]::NewGuid().ToString('N')); $null=New-Item $root -ItemType Directory
    Install-BenchmarkInputs $root
    $cohorts=[ordered]@{}
    foreach ($scenario in 'fresh','reused','dashboard-active','tray-no-widgets') {
        if ($scenario -ceq 'reused') { foreach ($key in $Refs.Keys) { $null=Measure-Case $root $key 'reused' 1 $true } }
        $orders=if ($scenario -in @('fresh','reused')) { 'ABC','BCA','CAB','CBA','BAC','ACB' } else { 'ABC','BCA','CAB' }
        $rounds=@(); $round=0
        foreach ($order in $orders) {
            $round++; $values=@{}
            foreach ($key in $order.ToCharArray()) { $values[[string]$key]=Measure-Case $root ([string]$key) $scenario $round }
            $rounds+=,$values
        }
        $cohorts[$scenario]=Complete-Cohort $rounds
    }
    $summary=[ordered]@{method='Release win-x64 validation, common B harness and supervised proxy; temporary hosted Windows; hardware renderer requested'; refs=$Refs; reviewedCoreTree=$CoreTree; webview=$State.WebView; results=$cohorts}
    # Only the allowlisted aggregates are public. Raw process identities, absolute paths and synthetic profiles stay on the ephemeral runner.
    $json=$summary | ConvertTo-Json -Depth 10
    Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value ('~~~json'+[Environment]::NewLine+$json+[Environment]::NewLine+'~~~')
}

if ($MyInvocation.InvocationName -ne '.') {
    try { Invoke-Comparison }
    catch {
        if ($_.Exception.Message -cmatch '^Evidence gate: [A-Za-z0-9 >=,./_-]+$') { Write-Host $_.Exception.Message }
        else { Write-Host 'Evidence unavailable: comparison stopped before a complete valid result.' }
        exit 1
    }
}

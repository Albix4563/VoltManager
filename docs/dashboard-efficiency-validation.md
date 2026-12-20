# Dashboard resource validation

There are two different tests. The browser replay proves what the shipped HTML, CSS and JavaScript display and schedule. To measure Windows CPU, memory, or graphics, run the **two applications** on the same interactive Windows machine. A missing counter or an unverified adapter is *not* zero usage.

## Offline Chromium replay

With Python Playwright and its Chromium installed, run from the candidate checkout. Point `--root` at a separate, unmodified `src/VoltManager/wwwroot` from **v1.0.516-alpha**. Both runs must use the same Chromium binary, fonts and scale. The dashboard uses standard Chromium raster settings. The widget pixel check launches a separate Chromium with `--disable-partial-raster` identically on A and B; it requires three identical resting PNGs and compares them with zero pixel tolerance; optionally add separate `--widget-frames <directory>` paths to preserve and compare the actual PNGs. Add `--chromium <path>` if using a system executable. Outputs go outside either source tree.

```text
python tests/efficiency-e2e/dashboard.py --observe --root <516-wwwroot> --output baseline.json
python tests/efficiency-e2e/dashboard.py --reference baseline.json --output candidate.json
```

All requests serve real assets from an intercepted `https://app.local/`. Only the native JSON-RPC endpoint is simulated. The fixture never launches, modifies, or shuts down anything. The replay covers the seven sidebar views, 21 laptop / 20 desktop subtabs, real pointer hover and keyboard focus, read-only storage, widget material preview, update-channel warning/cancel, fast navigation, and fresh RAM **text** after hide/resume. A deliberately late old reply must not overwrite the next visit's displayed value. The hardware-card hover must not shift the candidate layout. The replay compares the centers and edges of two rings and four icons with motion enabled and reduced. `restoredText` must be the changed visible value (12.0 → 19.0 GB); this check does not publish a restore latency. Per-profile output includes actual controls, callback/interval counts, RAM reads and status-specific versus total selector scans (laptop energy suggestions are a separate consumer). The widget comparison checks 11 real documents, three sizes, both launcher orientations, pixels plus computed geometry/styles, and interactions such as pin, drag, resize and plan override on a simulated host.

## Interactive Windows: prerequisites and isolation

* Use a lab account on a physical machine, at least 1100×700 with the normal sidebar. Keep DPI, monitor/refresh, WebView2 version, driver, active GPU, AC/power plan, language, machine load, and app/window size fixed. Do not mix RDP/software rendering and physical runs.
* Use **Release validation builds** of A (tag 516) and B, not the public installer or a published binary without validation hooks. On each source checkout build the application and its supervisor with `dotnet build src/VoltManager/VoltManager.csproj -c Release -p:VoltManagerValidationHooks=true`. Build the **same current harness** for both: `dotnet build tests/VoltManager.WindowsHarness -c Release -p:VoltManagerValidationHooks=true`. Run the following from the candidate repo root. Set `$A` and `$B` to the two absolute `VoltManager.exe` paths; `$AS` and `$BS` to their corresponding `VoltManager.Supervisor.exe` files. Set `$H` to the built `VoltManager.WindowsHarness.exe`. Use a new, test-owned output directory for each matrix.
* The harness uses isolated settings/profiles, disables updates/welcome/tour and suppresses power mutations. Do not use any real user profile. Write down both source SHAs and hash the actual artifacts (including the `wwwroot` files); two apphosts alone do not identify their web payloads.

### Verify the renderer in the **actual app**, not just the separately hosted graphics test

A renderer parameter indicates a *request*. To obtain the adapter string from the real dashboard without exposing a debugging port, use an expendable validation-output copy. The following diagnostic suffix runs once at startup and goes in the **diagnostic copy only**; never measure that copy. Repeat for A **and** B. After the diagnostic, use the unmodified A/B builds for the matrix.

```powershell
# Set these to one app and its matching supervisor, then repeat with the other.
$exe = $A; $sup = $AS
$diagnostic = Join-Path $env:TEMP ('volt-gpu-probe-' + [guid]::NewGuid())
$clone = Join-Path $diagnostic 'app'
New-Item $diagnostic -ItemType Directory | Out-Null
Copy-Item -LiteralPath (Split-Path -Parent $exe) -Destination $clone -Recurse
Add-Content -LiteralPath (Join-Path $clone 'wwwroot/js/bridge.js') -Encoding UTF8 -Value @'
;(() => { if (!location.pathname.endsWith('/index.html')) return;
 const gl=document.createElement('canvas').getContext('webgl'), e=gl?.getExtension('WEBGL_debug_renderer_info');
 const text=e ? gl.getParameter(e.UNMASKED_RENDERER_WEBGL) : 'unavailable';
 window.Host.call('logError',{message:'VALIDATION-GPU: '+text}).catch(()=>{});
})();
'@
$out = Join-Path $diagnostic 'run'
& $H --mode app-benchmark --app (Join-Path $clone 'VoltManager.exe') --supervisor $sup --scenario dashboard-active --renderer hardware --settle-seconds 2 --measure-seconds 2 --output $out
if ($LASTEXITCODE -ne 0) { throw 'Renderer preflight failed' }
Select-String -Path (Join-Path $out 'isolated-appdata/VoltManager/logs/voltmanager.log') -Pattern 'VALIDATION-GPU|browser arguments|software-rendering fallback'
```

Require the **same named physical adapter/backend** in both preflights. Reject missing/ambiguous values, SwiftShader, llvmpipe/WARP and Microsoft Basic Render Driver. Also inspect the original measured runs' own browser-argument/fallback logs and confirm the app's physical GPU queue using the independent ETW trace below. A graphics-test PASS alone is not evidence that the measured app used hardware.

### Paired runs and expected oracles

```powershell
& $H --mode deterministic --output TestResults/harness
& $H --mode ui-smoke --output TestResults/ui-smoke
# First establish A/A noise; then run the same alternating matrix A/B.
$protocol = @{ Harness=$H; AppRenderer='hardware'; DashboardScenarios=$true;
    StabilizationSeconds=30; MeasurementSeconds=120; Repetitions=6; UnstableExtraRepetitions=0 }
& ./scripts/Run-ResourceValidation.ps1 @protocol -BaselineApp $A -CandidateApp $A -BaselineSupervisor $AS -CandidateSupervisor $AS -Output TestResults/hw-AA
& ./scripts/Run-ResourceValidation.ps1 @protocol -BaselineApp $A -CandidateApp $B -BaselineSupervisor $AS -CandidateSupervisor $BS -Output TestResults/hw-AB
```

**Expected exit codes:** the opt-in matrix is an evidence collector, not an automated A/A-adjusted decision. A completed matrix reports `dashboardInference: not_evaluated` and exits **2**, even with complete counters and matched workloads. A genuine failure of an existing legacy gate is still exit **1**; inspect both reports. Without `-DashboardScenarios`, legacy thresholds retain their normal 0/1/2 semantics. Do not treat either exit 2 or a standalone graphics-renderer result as a dashboard PASS.

The app pairs alternate AB/BA. The existing active/inactive dashboard, **cold** tray, tray-widget, protected CPU and restore scenarios remain. The opt-in scenarios open the **real** System tools → RAM tab using Windows UI Automation, verify four numeric GB readings, then either navigate repeatedly between Startup/RAM or close the loaded dashboard to the tray and **measure while hidden before reopening**. No windows/controls outside the app are clicked. Record completed tab changes, measurement bounds, observed process IDs and sample counts in `benchmark-run.json`. Failure to find the required accessible tab/values or hide the window is a failed scenario, not an idle score. Run the existing `scripts/Run-SoakTest.ps1` separately; short samples do not substitute for it.

The old app-restore visibility marker still has its 2 s gate under `VisibleMarkerWithin2s`. Its old “fresh data” output fields are intentionally null for this sampler. The separately hosted, real-WebView2 UI smoke proves a deterministic changed result (`12.0 → 19.0 GB`) reaches the visible RAM DOM after actual suspend/resume. Reading unchanged real-system GB values on reopen is useful for operability but does **not** prove freshness.

Inspect `comparisons[].MetricEvidence` in JSON: every metric has separate baseline/candidate counts of valid/attempted samples and complete/total runs. Incomplete primary aggregates/deltas are null (empty CSV, n/a in Markdown); zero is a reading only when complete. CPU requires both endpoints for every identical PID/start-time pair in the observed tree. New, exited, replaced or unreadable processes invalidate that interval, not the independent RAM readings. RAM requires all individual values for its own metric. The original root and app must still be live; per-second sampling cannot detect a child that both starts and exits between samples. The private working set joins ID and raw bytes from the same Windows counter sample and rechecks the process lifetime, not a cached `name#N` slot.

`WorkloadEvidence` is separate. A usable replay has the preloaded RAM readings, the expected window, roughly the 1 Hz cadence (at least 80% of nominal), and live target samples. Navigation requires one confirmed switch per attempt, the same count in the two runs, and window durations within 5% (or 1 s for a short diagnostic). Warm tray requires no tab switch and numeric readings on reopen. Failed workload matching is not a reduction in usage.

For each matched iteration/scenario report CPU average and p95 (normalized to all logical CPUs), private bytes, total and private working set, target 3D GPU proxy, dedicated process VRAM, and coverage. Aggregate the **paired differences**, not just grand averages. Compare median A/B delta with the p95 absolute A/A delta and direction across pairs (e.g. at least 5/6 agree); report noise/inconclusive, not a percent saving, for tiny/unstable baselines, coverage gaps, differing interaction counts/cadences, or inconclusive pairs. Prefer MiB and CPU/GPU percentage-point deltas near zero. No generic percent reduction is promised.

### GPU coverage / ETW cross-check

`GpuAveragePercent` is a capped sum of **target PID 3D-engine** counters; it is not overall GPU utilization. `GroupVramBytesAverage` is dedicated memory on target process instances; adapter-wide VRAM pressure is separate. The statuses `observed_instances` and `partial_observed_instances` describe **time coverage of matching instances only**. Even 120/120 cannot prove every PID or engine exposed a counter. Samples without a matched readable counter are absent; new rate instances must be primed, and incomplete series do not yield a full aggregate. Do not compare incomplete series as full or infer that Copy/Compute/Video or the compositor did no work. A private-working-set sample likewise requires counters for the whole observed group.

On the same lab session, capture matched extra A/A and A/B runs with Windows Performance Toolkit (elevated Windows terminal). Verify available profiles with `wpr -profiles`; if CPU/GPU profiles are unavailable the trace is not verified. Start `wpr -start CPU -start GPU -filemode`, run **one** scenario using the unchanged app-benchmark executable and its normal 30 s/120 s protocol, then `wpr -stop <distinct-file>.etl`. Keep one trace per variant/scenario; don't stop other people's active traces. ETW adds overhead: compare traced runs only against traced runs. In WPA/GPUView use the JSON measurement start/end (not startup or reopen), process tree and PID lifetimes, GPU contexts → named physical adapter/hardware queue, engine class and running time. Report engine utilization separately; shared DWM activity cannot be assigned to this app by assumption. If adapter/engine/process attribution is missing, publish CPU/private-memory results separately and label GPU unverified. Keep wide ETW traces local to the test account; they contain system-wide activity. [Microsoft WPR options](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/wpr-command-line-options) · [GPUView adapter and process/context mapping](https://learn.microsoft.com/windows-hardware/drivers/display/object-viewer-dialog-box).

Linux Chromium, cross-compilation, synthetic PowerShell fixtures, a CI VM, or a requested “hardware” flag alone cannot establish savings on a user's Windows GPU/CPU/RAM.


## Native close-to-tray lifecycle gate

On the disposable GitHub-hosted Windows desktop, CI starts a separate `tray-lifecycle` WindowsHarness process for each of `cold-empty`, `warm-empty` and `warm-widget`. It hosts the actual validation-build WPF `App`, WebView2 controls, packaged dashboard/widget assets and native bridges. The profile, settings, WebView data and named signals are private to each run. No supervisor, external jump-list helper, production app command, installer or machine power change is used. A missing interactive session, isolated profile or evidence file fails the gate; it is not a skip.

Cold minimized startup must not create a dashboard control or WebView profile or leave a visible window. The harness interrupts the first real, still-hidden controller attachment with `WM_CLOSE`, then verifies an ordinary reopen and the private **Open Scheduler** signal (no power action). Ordinary taskbar minimize/restore must retain the loaded document. Each warm case retires two controllers; old controllers must reject script, not merely time out. Reopening must restore Monitoring → Hardware unless a later scheduler shortcut supersedes it during attachment (warm-empty, second cycle). With the Usage widget enabled, the same widget window, control, core and document must render another native metrics sample while the dashboard is absent. Shared Chromium process counts are not a controller-lifetime test.

Each normal reopen in `TestResults/tray/<case>/tray-lifecycle.json` must observe the tray feedback, the readiness handshake for the **exact destination on the current controller**, then the first show of the owned Win32 HWND with the dashboard surface ready and no native loading panel or slow fallback. The first visible viewport must hit-test that destination before any input. A safe, trusted CDP pointer click and Enter must work in the new document.

- **Raw milestones:** time from the isolated signal to native dispatch, accepted readiness, first observed visible HWND and first page hit-test. `NativeDispatchToReadyHandshakeMs` excludes signal delivery; `ReadyHandshakeToObservedVisibleHwndMs` isolates the native reveal. Neither the named signal nor the in-flight shortcut is a physical mouse or hotkey latency measurement.
- **Supplemental diagnostic:** `ShowSignalToRouteFrameAndReadonlyRpcMs` includes the harness's extra setup reads, router-handled pointer input, read-only RPC, and two visible animation frames. It is not the time the person waited for the window. All observations include runner/IPC overhead; unverified times stay null.

The source baseline is Dev [v1.0.528-alpha](https://github.com/Albix4563/VoltManager/releases/tag/v1.0.528-alpha), commit [6c735259](https://github.com/Albix4563/VoltManager/commit/6c735259) (tree `3262ef79`). The [528 Windows validation run](https://github.com/Albix4563/VoltManager/actions/runs/50652140962/job/156295883820) recorded shell visibility and the later diagnostic endpoint, not the new readiness handshake. The shell could appear before the dashboard. Do not equate that endpoint with a ready dashboard or compare separate hosted runs as a paired benchmark. This SwiftShader functional gate does not measure CPU, RAM, GPU savings or general hardware speed.

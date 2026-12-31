import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';

const readUtf8 = path => readFileSync(new URL('../' + path, import.meta.url), 'utf8');
const read = (path, load = readUtf8) => load(path).replaceAll('\r\n', '\n');
const releasePath = '.github/workflows/release.yml';
const ci = read('.github/workflows/ci.yml');
const build = read('build.ps1');
const parseJobs = release => Object.fromEntries([...release.matchAll(/^  ([\w-]+):\n([\s\S]*?)(?=^  [\w-]+:\n|(?![\s\S]))/gm)]
    .filter(([name]) => name !== 'on').map(([, name, body]) => [name, body]));
const jobs = parseJobs(read(releasePath));
const steps = body => [...(body ?? '').matchAll(/^      - ([\s\S]*?)(?=^      - |(?![\s\S]))/gm)]
    .map(([, block]) => block);
const find = (list, re) => list.findIndex(block => re.test(block));

test('the portable verifier does not test the installed release EXE', () => {
    assert.match(ci, /build\.ps1 -SkipInstaller/);
    assert.ok(build.indexOf('if ($SkipInstaller)') < build.indexOf('# 3. WebView2 Evergreen bootstrapper'));
    assert.match(jobs.verify, /uses: \.\/\.github\/workflows\/ci\.yml/);
});

function assertStageHandoff(jobs) {
    const source = steps(jobs.package ?? jobs.release);
    const buildStep = find(source, /name: Build release payload and installer/);
    const gate = find(source, /Test-InstallerLifecycle\.ps1/);
    const upload = find(source, /actions\/upload-artifact@/);
    assert.ok(buildStep >= 0);
    assert.ok(gate > buildStep, 'no installer lifecycle gate between final build and handoff');
    assert.ok(upload > gate);
    assert.match(jobs.package, /permissions:\s*\n      contents: read/);
    assert.doesNotMatch(jobs.package, /contents: write|action-gh-release/);
    assert.match(source[gate], /dist[\\/]VoltManagerSetup-\$\{\{ steps\.ver\.outputs\.version \}\}\.exe/);
    assert.doesNotMatch(source[gate], /^        (?:if|continue-on-error):/m);
    assert.match(source[upload], /if-no-files-found: error/);
}

test('release packaging verifies the exact candidate before an immutable stage handoff', () => {
    assertStageHandoff(jobs);
});

for (const [label, eol] of Object.entries({ LF: '\n', CRLF: '\r\n' })) {
    test(`the real release workflow preserves its stage handoff with ${label} line endings`, () => {
        const checkoutText = path => readUtf8(path).replace(/\r?\n/g, eol);
        assertStageHandoff(parseJobs(read(releasePath, checkoutText)));
    });
}

test('only the separate publisher can write, after checking the same-run assets and digest', () => {
    const publisher = steps(jobs.release);
    const download = find(publisher, /actions\/download-artifact@/);
    const verify = find(publisher, /Confirm-ReleaseAssets\.ps1/);
    const publish = find(publisher, /action-gh-release@/);
    assert.ok(publish >= 0);
    assert.ok(download >= 0 && verify > download && publish > verify,
        'publisher currently writes freshly built artifacts without a verified handoff');
    assert.match(jobs.release, /needs: package/);
    assert.match(jobs.release, /contents: write/);
    assert.doesNotMatch(jobs.release, /build\.ps1|Test-InstallerLifecycle\.ps1/);
    assert.match(publisher[download], /artifact-ids:\s*\$\{\{\s*needs\.package\.outputs\.artifact_id\s*\}\}/);
    assert.match(publisher[download], /merge-multiple: true/);
    assert.match(publisher[verify], /needs\.package\.outputs\.manifest_digest/);
    assert.match(publisher[verify], /needs\.package\.outputs\.installer_digest/);
    assert.doesNotMatch(publisher[verify], /^        (?:if|continue-on-error):/m);
});

test('the lifecycle follows the actual Setup app-registration and uninstaller image contract', () => {
    const engine = read('src/VoltManager.Setup/Engine/InstallEngine.cs');
    const native = read('scripts/Test-InstallerLifecycle.ps1');
    const register = engine.slice(engine.indexOf('private static void WriteArpEntry'));
    const copy = engine.slice(engine.indexOf('private static void CopyUninstallerFromSource'));
    const expected = copy.match(/Path\.Combine\(installDir, "([^"]+)"\)/)?.[1];
    assert.equal(expected, register.match(/Path\.Combine\(installDir, "([^"]+)"\)/)?.[1]);
    assert.ok(expected && native.includes(`$uninstaller = Join-Path $installDir '${expected}'`),
        'the installed uninstaller must be the same leaf written by Setup and registered in ARP');
    assert.match(native, /\$_\.Path -eq \$uninstaller/);
    assert.match(native, /Start-OwnedProcess \$candidate @\('\/uninstall', '\/SILENT', '--target', \$installDir/);
});

test('the updater uses the installed app window, not the process that delegates startup', () => {
    const startup = read('src/VoltManager/Host/App.Reliability.cs');
    const supervisor = read('src/VoltManager/Reliability/ReliabilityPrimitives.cs');
    const native = read('scripts/Test-InstallerLifecycle.ps1');
    assert.match(startup, /if \(SupervisorBootstrap\.TryDelegate\(arguments\)\)\s*Environment\.Exit/);
    assert.match(supervisor, /Process\.Start\(startInfo\)\?\.Dispose\(\);\s*return true;/);
    assert.match(native, /\$state\.OldApp = Wait-Evidence[\s\S]*?Find-OwnedAppWindow/);
    assert.match(native, /Get-CimInstance[\s\S]*?ParentProcessId/);
    assert.doesNotMatch(native, /\$state\.OldApp = Start-OwnedProcess/);
});

test('the native gate rejects batteries and pre-existing artifacts touched by actual Setup cleanup', () => {
    const power = read('src/VoltManager/Features/Power/PowerSourcePlanService.cs');
    const operations = read('src/VoltManager.Setup/Engine/UninstallSystemOperations.cs');
    const artifacts = read('src/VoltManager/Host/VoltManagerArtifacts.cs');
    const native = read('scripts/Test-InstallerLifecycle.ps1');
    assert.ok(power.indexOf('if (IsLowBatteryOnDc(source') < power.indexOf('if (!cfg.Enabled)'));
    assert.match(power, /private static partial bool GetSystemPowerStatus/);
    const firewall = operations.match(/FirewallRuleName = "([^"]+)"/)?.[1];
    const certificate = operations.match(/CertificateSubject = "([^"]+)"/)?.[1];
    assert.ok(firewall && native.includes(firewall));
    assert.ok(certificate && native.includes(certificate));
    assert.match(artifacts, /TryDeleteDirectoryTree\(UpdatesDirectory,/);
    assert.match(native, /@\(\$appData, \$localData, \$commonData\)/);
    assert.match(native, /GetSystemPowerStatus/);
    assert.match(native, /Assert-GuestBatteryFlag \(\[VoltManagerInstallerPowerStatus\]::ReadBatteryFlag\(\)\)/);
    assert.match(native, /ValidateSet\('\/GETACTIVESCHEME', '\/LIST'\)/);
    assert.doesNotMatch(native, /\/(?:setactive|delete|duplicatescheme)\b/i);
    assert.match(native, /Get-CimInstance Win32_Process -Filter "Name='explorer\.exe' AND SessionId=\$runnerSessionId"/);
});

test('only a genuine installer-relevant pull-request merge is eligible for the CI smoke step', () => {
    const ciSteps = steps(ci);
    const checkout = ciSteps.find(step => /actions\/checkout@/.test(step));
    const native = ciSteps.find(step => /name: Verify the installer lifecycle on relevant pull requests/.test(step));
    assert.ok(native, 'no bounded pull-request-only native installer step in the existing job');
    assert.match(checkout, /persist-credentials: false/);
    assert.match(checkout, /fetch-depth: \$\{\{ github\.event_name == 'pull_request' && 2 \|\| 1 \}\}/);
    assert.match(native, /^        if: \$\{\{ github\.event_name == 'pull_request' \}\}$/m);
    assert.match(native, /timeout-minutes: \d+/);
    assert.match(native, /Test-InstallerRunMode -Mode PullRequest[\s\S]*?GITHUB_WORKFLOW_REF/);
    assert.match(native, /git rev-list --parents -n 1 HEAD/);
    assert.match(native, /\$parents\[0\] -ne \$env:GITHUB_SHA/);
    assert.match(native, /git diff --quiet --no-renames 'HEAD\^1' HEAD -- @installerPaths/);
    assert.match(native, /Get-InstallerChangeDisposition \$diffExit/);
    assert.match(native, /Test-InstallerLifecycle\.ps1 -Mode PullRequest/);
    assert.doesNotMatch(native, /github\.event\.pull_request\.|secrets\.|action-gh-release|upload-artifact|continue-on-error/);
    assert.doesNotMatch(native, /:\(top,literal\)src\/(?:'|VoltManager\/'|Shared\/'|.*wwwroot\/)/);
    assert.match(native, /:\(top,literal\)src\/VoltManager\.Setup\//);
    const setup = read('src/VoltManager.Setup/VoltManager.Setup.csproj');
    for (const [, include] of setup.matchAll(/<Compile Include="\.\.\\([^"]+)"/g)) {
        const path = include.replaceAll('\\', '/');
        assert.ok(native.includes(`':(top,literal)src/${path}'`), path);
    }
});

test('the installed Windows harness distinguishes the authorized hosted job and event by explicit mode', () => {
    const native = read('scripts/Test-InstallerLifecycle.ps1');
    const functions = read('scripts/InstallerLifecyclePlan.psm1');
    assert.match(native, /\[ValidateSet\('Release', 'PullRequest'\)\]\[string\]\$Mode = 'Release'/);
    assert.match(native, /GITHUB_ACTIONS -cne 'true'[\s\S]*?RUNNER_ENVIRONMENT -cne 'github-hosted'/);
    assert.match(native, /Test-InstallerRunMode -Mode \$Mode -EventName \$env:GITHUB_EVENT_NAME -Job \$env:GITHUB_JOB/);
    assert.match(functions, /'Release' \{ return \$EventName -ceq 'push' -and \$Job -ceq 'package' \}/);
    assert.match(functions, /'PullRequest' \{[\s\S]*?return \$EventName -ceq 'pull_request' -and \$Job -ceq 'build-and-test' -and[\s\S]*?\$WorkflowRef -match/);
});

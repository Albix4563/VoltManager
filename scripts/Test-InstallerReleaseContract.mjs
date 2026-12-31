import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';

const read = path => readFileSync(new URL('../' + path, import.meta.url), 'utf8');
const release = read('.github/workflows/release.yml');
const ci = read('.github/workflows/ci.yml');
const build = read('build.ps1');
const jobs = Object.fromEntries([...release.matchAll(/^  ([\w-]+):\n([\s\S]*?)(?=^  [\w-]+:\n|(?![\s\S]))/gm)]
    .filter(([name]) => name !== 'on').map(([, name, body]) => [name, body]));
const steps = body => [...(body ?? '').matchAll(/^      - ([\s\S]*?)(?=^      - |(?![\s\S]))/gm)]
    .map(([, block]) => block);
const find = (list, re) => list.findIndex(block => re.test(block));

test('the portable verifier does not test the installed release EXE', () => {
    assert.match(ci, /build\.ps1 -SkipInstaller/);
    assert.ok(build.indexOf('if ($SkipInstaller)') < build.indexOf('# 3. WebView2 Evergreen bootstrapper'));
    assert.match(jobs.verify, /uses: \.\/\.github\/workflows\/ci\.yml/);
});

test('release packaging verifies the exact candidate before an immutable stage handoff', () => {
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
});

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

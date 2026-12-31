import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

test('Setup uses an explicit XML registration under the existing startup opt-in', () => {
    const install = readFileSync(new URL('../src/VoltManager.Setup/Engine/InstallEngine.cs', import.meta.url), 'utf8');
    assert.match(install, /afterCommit:\s*\(\) => ApplyInstallOptionsAfterCommit\(opts\)/);
    assert.match(install, /backupWarning = SwapInstallDirectoryContents\([\s\S]*?swapped = true;\s*publication\?\.AfterCommit\?\.Invoke\(\);/);
    const options = /private void ApplyInstallOptionsAfterCommit\([\s\S]+?(?=\n        public static string ResolveInstallDir)/.exec(install)?.[0];
    assert.ok(options);
    assert.match(options, /if \(options\.StartWithWindows\)\s*Apply\("Startup task"[^;]*\(\) => _platform\.ApplyStartup\(options\.InstallDir, _operationWarnings\)\);/);
    assert.match(install, /internal virtual void ApplyStartup\(string installDir, List<string> warnings\) => CreateStartupTask\(installDir, warnings\);/);
    const create = /private static void CreateStartupTask\([\s\S]+?(?=\n        private static void WriteArpEntry)/.exec(install)?.[0];
    assert.ok(create);
    assert.match(create, /SetupStartupTask\.Register\(exe\)/);
    assert.doesNotMatch(create, /\/sc onlogon|\/tr /);
});

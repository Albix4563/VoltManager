import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

test('Setup uses an explicit XML registration under the existing startup opt-in', () => {
    const install = readFileSync(new URL('../src/VoltManager.Setup/Engine/InstallEngine.cs', import.meta.url), 'utf8');
    assert.match(install, /"configure-startup"[\s\S]*?if \(opts\.StartWithWindows\)[\s\S]*?CreateStartupTask\(opts\.InstallDir, _operationWarnings\)/);
    const create = /private static void CreateStartupTask\([\s\S]+?(?=\n        private static void WriteArpEntry)/.exec(install)?.[0];
    assert.ok(create);
    assert.match(create, /SetupStartupTask\.Register\(exe\)/);
    assert.doesNotMatch(create, /\/sc onlogon|\/tr /);
});

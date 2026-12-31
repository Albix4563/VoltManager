import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { test } from 'node:test';

const engine = new URL('../../src/VoltManager.Setup/Engine/', import.meta.url);
const sources = readdirSync(engine).filter(file => file.endsWith('.cs'))
    .map(file => [file, readFileSync(new URL(file, engine), 'utf8')])
    .filter(([, text]) => /\bclass\s+InstallEngine\s*[:{]/.test(text));

// Guard the architectural regression, not line counts or particular filenames.
function ownerOf(method) {
    const declaration = new RegExp(
        `^[ \\t]*(?:private|internal|public|protected) [^\\n;={}]*?\\b${method}\\s*\\(`, 'm');
    const owners = sources.filter(([, text]) => declaration.test(text)).map(([file]) => file);
    assert.equal(owners.length, 1, `Expected a single declaration of ${method}: ${owners.join(', ')}`);
    return owners[0];
}

test('the setup facade no longer owns update, rollback, archive, process and Windows implementation together', () => {
    const responsibilities = [
        ['install', 'InstallAsync'],
        ['update', 'UpdateAsync'],
        ['directory transaction', 'SwapInstallDirectoryContents'],
        ['Preview archive', 'ExtractPreviewPayloadZipIntoDirectory'],
        ['running processes', 'StopRunningInstalledProcesses'],
        ['Windows integration', 'CreateShortcuts'],
    ];
    const owners = responsibilities.map(([role, method]) => [role, ownerOf(method)]);
    assert.equal(new Set(owners.map(([, file]) => file)).size, responsibilities.length,
        owners.map(([role, file]) => `${role}: ${file}`).join('; '));
});

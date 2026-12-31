import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const read = path => readFileSync(new URL('../' + path, import.meta.url), 'utf8');

test('Setup channel is stamped at the same build step as the payload, not guessed from a file name', () => {
    const release = read('.github/workflows/release.yml');
    const project = read('src/VoltManager.Setup/VoltManager.Setup.csproj');
    const options = read('src/VoltManager.Setup/Pages/OptionsPage.xaml.cs');
    const engine = read('src/VoltManager.Setup/Engine/InstallEngine.cs');
    assert.match(release, /\$setupChannel\s*=\s*if \(\$isDev\) \{ 'dev' \} elseif \(\$isPreview\) \{ 'preview' \} else \{ 'stable' \}/);
    assert.match(release, /name: Build release payload and installer[\s\S]*?VoltManagerSetupReleaseChannel: \$\{\{ steps\.ver\.outputs\.setup_channel \}\}[\s\S]*?\.\\build\.ps1 -Version /);
    assert.match(project, /<AssemblyAttribute Include="System\.Reflection\.AssemblyMetadataAttribute">[\s\S]*?VoltManager\.PayloadChannel[\s\S]*?\$\(VoltManagerSetupReleaseChannel\)/);
    assert.match(options, /InstallEngine\.EmbeddedPayloadChannel switch/);
    assert.match(options, /_ => "options_channel_unknown"/);
    assert.match(options, /RbnPreview\.Content\s*=\s*I18n\.T\("options_channel_download_preview"\)/);
    const extractor = engine.slice(engine.indexOf('public bool CopyEmbeddedPayload('), engine.indexOf('internal static byte[]? ReadEmbeddedPayloadWithoutExecution('));
    assert.match(extractor, /Assembly\.ReflectionOnlyLoadFrom\(previewSetupExe\)/);
    assert.ok(extractor.indexOf('RequirePreviewPayloadChannel') < extractor.indexOf('FileMode.CreateNew'));
});

test('written Setup guidance names the official assets on latest stable, and the offline bundled option', () => {
    const readme = read('README.md');
    const build = read('build.ps1');
    const release = read('.github/workflows/release.yml');
    assert.match(build, /VoltManagerSetup-\$Version\.exe/);
    assert.match(release, /VoltManager-portable-\$\{\{ steps\.ver\.outputs\.version \}\}-win-x64\.zip/);
    assert.match(readme, /ultima release stabile\]\(\.\.\/\.\.\/releases\/latest\)/);
    assert.match(readme, /`VoltManagerSetup-<versione>\.exe`/);
    assert.match(readme, /`VoltManager-portable-<versione>-win-x64\.zip`.*?releases\/latest/);
    assert.match(readme, /### Installazione senza connessione[\s\S]*?\*\*pacchetto incluso\*\*[\s\S]*?\*\*Preview \(Beta\)\*\* richiede Internet\./);
});

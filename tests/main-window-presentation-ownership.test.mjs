import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { test } from 'node:test';

const shell = new URL('../src/VoltManager/Shell/', import.meta.url);
const stateFile = 'MainWindow.PresentationState.cs';
const partials = Object.fromEntries(readdirSync(shell)
  .filter(name => /^MainWindow\..*\.cs$/.test(name))
  .map(name => [name, readFileSync(new URL(name, shell), 'utf8')]));

test('MainWindow partials no longer own or write separate window-presentation flags and stamps', () => {
  const splitState = /\b_(?:initialLaunchAllowed|hasShownWindow|lastVisibleWindowState|explicitOpenRevision|hardCloseRevision)\b/g;
  const offenders = Object.entries(partials).filter(([name]) => name !== stateFile)
    .flatMap(([name, text]) => [...new Set(text.match(splitState))]
      .map(field => name + ': ' + field));
  assert.deepEqual(offenders, [], 'move each shell visibility flag/stamp to its sole transition owner');
});

test('the presentation owner guards state writes and every participating partial uses named transitions', () => {
  const state = partials[stateFile] ?? '';
  const main = partials['MainWindow.xaml.cs'];
  const visibility = partials['MainWindow.Visibility.cs'];
  const surface = partials['MainWindow.DashboardSurface.cs'];
  const dashboard = partials['MainWindow.Dashboard.cs'];
  assert.match(main, /private readonly MainWindowPresentationState _presentation = new\(\);/);
  for (const [type, property] of [
    ['bool', 'InitialLaunchAllowed'],
    ['long', 'OpenIntentRevision'],
    ['long', 'HardHideRevision'],
  ]) {
    assert.match(state, new RegExp(`public ${type} ${property} \\{ get; private set; \\}`));
  }
  for (const [text, members] of [
    [main, ['RecordInitialPresentationDecision', 'RememberVisibleState', 'InitialLaunchAllowed']],
    [visibility, ['RecordHardHide', 'RecordExplicitOpen', 'PrepareRestore', 'OpenIntentRevision', 'HardHideRevision']],
    [surface, ['RememberVisibleState', 'OpenIntentRevision']],
    [dashboard, ['OpenIntentRevision']],
  ]) {
    for (const member of members) assert.ok(text.includes('_presentation.' + member), member);
  }
  const outsideOwner = Object.entries(partials).filter(([name]) => name !== stateFile)
    .map(([, text]) => text).join('\n');
  assert.doesNotMatch(outsideOwner, /(?:\+\+|--)\s*_presentation\.|_presentation\.(?:InitialLaunchAllowed|OpenIntentRevision|HardHideRevision)\s*(?:\+\+|--|[+\-*/%&|^]=|=(?!=))/);
});

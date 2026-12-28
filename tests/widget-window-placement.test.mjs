import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { readWidgetWindow } from './backend-source.mjs';

const widgetWindow = readWidgetWindow();
const nativeMethods = readFileSync(new URL('../src/VoltManager/Interop/NativeMethods.cs', import.meta.url), 'utf8');

test('widget native placement is verified and has a corrective fallback', () => {
  assert.match(
    widgetWindow,
    /SetWindowPos\(\s*hwnd,[\s\S]*?if\s*\(![\s\S]*?GetWindowRect\(hwnd,[\s\S]*?MoveWindow\(hwnd,/,
    'ApplyPlacement must verify the native bounds and retry with MoveWindow when SetWindowPos does not apply them'
  );

  assert.match(
    nativeMethods,
    /(?:Dll|Library)Import\("user32\.dll",\s*SetLastError\s*=\s*true\)[\s\S]*?SetWindowPos/,
    'SetWindowPos failures must preserve the Win32 error code for diagnostics'
  );

  assert.match(
    nativeMethods,
    /(?:Dll|Library)Import\("user32\.dll",\s*SetLastError\s*=\s*true\)[\s\S]*?MoveWindow/,
    'MoveWindow failures must preserve the Win32 error code for diagnostics'
  );
});

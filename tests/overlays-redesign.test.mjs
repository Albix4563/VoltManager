import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const read = p => readFileSync(new URL('../src/VoltManager/wwwroot/' + p, import.meta.url), 'utf8');
test('the six existing overlays opt in to one shell, with their original entry points', () => {
  const html = read('index.html');
  for(const name of ['channel-warn','update-modal','manual-override','welcome','setup','extra-plans']) {
    const start = html.lastIndexOf('<div', html.indexOf('id="' + name + '-overlay"'));
    const end = html.indexOf('<!-- ============', html.indexOf('id="' + name + '-overlay"'));
    const block = html.slice(start, end === -1 ? html.length : end);
    assert.match(block, /vm-overlay-frame/);
    assert.match(block, /vm-dialog-shell/);
    assert.match(block, /vm-dialog-body/);
    assert.match(block, /vm-dialog-footer/);
  }
  assert.match(html, /id="upd-modal-actions">[\s\S]*?id="upd-modal-btn-dismiss"/);
  assert.match(html, /<details[^>]+id="vm-changelog-disclosure"/);
});

test('release notes now scroll in the dialog body, never behind the update footer', () => {
  const html = read('index.html');
  const begin = html.indexOf('id="update-modal-overlay"');
  const end = html.indexOf('id="manual-override-overlay"');
  const update = html.slice(begin,end);
  assert.match(update, /vm-dialog-body[\s\S]*?id="upd-modal-notes"[\s\S]*?vm-dialog-footer/);
  const css = read('css/overlays.css');
  assert.match(css, /#update-modal #upd-modal-notes\s*\{[^}]*min-height:\s*0;[^}]*overflow-y:\s*auto/);
  assert.match(css, /#update-modal .vm-dialog-body\s*\{[^}]*overflow:\s*hidden/);
  assert.doesNotMatch(read('js/sections/settings/updates-modal.js'), /applyUpdateModalLayout/);
});

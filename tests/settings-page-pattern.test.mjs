import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const read = path => readFileSync(new URL('../src/VoltManager/wwwroot/' + path, import.meta.url), 'utf8');
const html = read('index.html');
const start = html.lastIndexOf('<section', html.indexOf('id="view-settings"'));
const end = html.indexOf('</main>', start);
const settings = html.slice(start, end);
const shared = read('css/components.css');
const tag = id => settings.match(new RegExp('<[^<>]*\\bid="' + id + '"[^<>]*>'))?.[0] ?? '';

test('Settings opts in to shared page patterns', () => {
  for (const style of ['vm-page-heading', 'vm-page-tabs', 'vm-page-index', 'vm-row-panel', 'vm-row-list']) {
    assert.ok(settings.includes(style), style);
    assert.ok(shared.includes('.' + style), style);
  }
  assert.match(settings, /<h2[^>]+data-vm-i18n="settings_title"/);
  assert.match(settings, /<p[^>]+data-vm-i18n="settings_subtitle"/);
  assert.equal((settings.match(/data-vm-detail-list=/g) || []).length, 3);
  assert.match(tag('vm-settings-appearance'), /\bvm-row-panel\b/);
  assert.match(tag('vm-settings-shortcuts'), /\bvm-setting-group\b/);
});

test('each tab still owns exactly one labelled panel and all nine detail panels use the same surface', () => {
  const groups = { general: ['window', 'interface', 'shortcuts'], appearance: [], maintenance: ['backup', 'auto', 'diagnostics'], updates: ['current', 'history', 'info'] };
  for (const [group, details] of Object.entries(groups)) {
    const outer = 'vm-tab-settings-' + group;
    assert.ok(tag(outer).includes('aria-controls="vm-panel-settings-' + group + '"'), outer);
    assert.ok(tag('vm-panel-settings-' + group).includes('aria-labelledby="' + outer + '"'), outer);
    for (const [i, detail] of details.entries()) {
      const suffix = group + '-' + detail;
      const tab = 'vm-detail-tab-' + suffix;
      const panel = 'vm-detail-panel-' + suffix;
      assert.ok(tag(tab).includes('aria-controls="' + panel + '"'), tab);
      assert.ok(tag(panel).includes('aria-labelledby="' + tab + '"'), panel);
      assert.equal(/\shidden(?:\s|>)/.test(tag(panel)), i !== 0, panel);
      assert.match(tag(panel), /\bvm-row-panel\b/);
    }
  }
});

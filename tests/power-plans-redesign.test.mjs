import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const read = path => readFileSync(new URL('../src/VoltManager/wwwroot/' + path, import.meta.url), 'utf8');
const view = read('index.html').split('<!-- ============ VIEW: POWER PLANS ============ -->')[1].split('<!-- ============ VIEW:')[0];
const tag = id => view.match(new RegExp('<[^<>]*\\bid="' + id + '"[^<>]*>'))?.[0] ?? '';

test('Piani energetici uses shared heading, tabs, row panels and the two real detail indices', () => {
  assert.match(view, /class="vm-view-heading vm-page-heading"/);
  assert.match(view, /class="vm-subnav vm-page-tabs"/);
  assert.deepEqual([...view.matchAll(/data-vm-subnav-target="([^"]+)"/g)].map(m => m[1]), ['active', 'source', 'keep-awake', 'advanced']);
  for (const [group, details] of [['source', ['screen', 'battery']], ['advanced', ['cpu', 'devices', 'cleanup']]]) {
    assert.match(view, new RegExp('class="vm-detail-index vm-page-index" data-vm-detail-group="' + group + '"'));
    for (const detail of details) {
      const tab = 'vm-detail-tab-' + group + '-' + detail;
      const panel = 'vm-detail-panel-' + group + '-' + detail;
      assert.ok(tag(tab).includes('aria-controls="' + panel + '"'));
      assert.ok(tag(panel).includes('aria-labelledby="' + tab + '"'));
    }
  }
  assert.match(view, /class="vm-detail-nav" data-vm-laptop-only/);
  assert.match(tag('vm-power-source'), /vm-row-list/);
  for (const panel of ['vm-detail-panel-source-screen', 'vm-detail-panel-source-battery', 'vm-power-history-disclosure']) {
    assert.match(tag(panel), /vm-row-panel/);
  }
  for (const id of ['power-timeouts-mount', 'vm-keep-awake', 'vm-power-advanced', 'adv-rows', 'vm-power-history']) {
    assert.ok(tag(id), 'retain live mount ' + id);
  }
});

test('layout and focus changes are local to Power Plans and keep the hidden history behavior', () => {
  const css = read('css/sections/power-plans.css');
  assert.match(css, /#view-power-plans #vm-panel-power-plans-active\.active\s*\{[^}]*grid-template-columns/);
  assert.match(css, /#view-power-plans[^{}]*:focus-visible\s*\{[^}]*outline/);
  assert.doesNotMatch(tag('vm-power-history-disclosure'), /\sopen\b/);
  assert.match(tag('vm-detail-panel-source-battery'), /\shidden\b/);
  assert.match(tag('vm-detail-panel-advanced-devices'), /\shidden\b/);
});

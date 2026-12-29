import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const html = readFileSync(new URL('../src/VoltManager/wwwroot/index.html', import.meta.url), 'utf8');
const view = html.split('<!-- ============ VIEW: AUTOMATIONS ============ -->')[1].split('<!-- ============ VIEW:')[0];
const tag = id => view.match(new RegExp('<[^<>]*\\bid="' + id + '"[^<>]*>'))?.[0] ?? '';

test('Automations uses the shared page patterns without adding routes or controls', () => {
  assert.match(view, /class="vm-view-heading vm-page-heading"/);
  assert.match(tag('pm-subnav'), /\bvm-page-tabs\b/);
  const routes = ['rules','profiles','gaming','scheduled'];
  assert.deepEqual([...view.matchAll(/data-vm-subnav-target="([^"]+)"/g)].map(m=>m[1]), routes);
  for (const route of routes) {
    assert.match(tag('vm-tab-automations-' + route), new RegExp('aria-controls="vm-panel-automations-' + route + '"'));
    assert.match(tag('vm-panel-automations-' + route), new RegExp('aria-labelledby="vm-tab-automations-' + route + '"'));
  }
  assert.match(view, /class="vm-detail-index vm-page-index" data-vm-detail-group="gaming"/);
  for (const detail of ['detection','rules']) {
    assert.match(tag('vm-detail-panel-gaming-' + detail), /\bvm-row-panel\b/);
    assert.match(tag('vm-detail-tab-gaming-' + detail), new RegExp('aria-controls="vm-detail-panel-gaming-' + detail + '"'));
  }
  assert.match(tag('vm-detail-panel-gaming-rules'), / hidden>/);
});

test('native mounts, rule operands and scheduled controls remain unique', () => {
  for (const id of ['master-toggle','cpu-sample-interval','vm-automation-profiles','vm-automation-gaming','vm-automation-detection','vm-gaming-app-rules','vm-gaming-detection-settings','schedule-editor','schedule-active','schedule-feedback','schedule-immediate','scheduled-power-action','scheduled-power-time']) {
    assert.equal(view.match(new RegExp('id="'+id+'"','g'))?.length, 1, id);
  }
  for (const rule of ['saver','balanced','performance']) {
    assert.match(tag('rule-'+rule+'-threshold'), /data-field="thresholdPct"[^>]+max="99" min="1"/);
    assert.match(tag('rule-'+rule+'-minutes'), /data-field="durationMinutes"[^>]+max="60" min="1"/);
    assert.match(tag('rule-'+rule+'-toggle'), /type="checkbox"/);
  }
  assert.match(tag('schedule-feedback'), /role="status"/);
  assert.match(tag('btn-schedule-action'), /type="submit"/);
  assert.deepEqual([...view.matchAll(/data-power-action="([^"]+)"/g)].map(m=>m[1]),['shutdown','restart']);
});

test('keyboard autoscroll reserves space for the focus outline in Automations', () => {
  const css = readFileSync(new URL('../src/VoltManager/wwwroot/css/sections/automations.css', import.meta.url), 'utf8');
  assert.match(css, /#view-automations :is\(button, input, select, summary, \[tabindex\]\)\s*\{[^}]*scroll-margin-block:\s*var\(--vm-space-2\)/);
});

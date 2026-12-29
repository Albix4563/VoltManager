import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const html = readFileSync(new URL('../src/VoltManager/wwwroot/index.html', import.meta.url), 'utf8');
const view = html.split('<!-- ============ VIEW: MONITORING ============ -->')[1].split('<!-- ============ VIEW:')[0];
const tag = id => view.match(new RegExp('<[^<>]*\\bid="' + id + '"[^<>]*>'))?.[0] ?? '';

test('Monitoring uses the shared heading, tabs and panels without adding a route', () => {
  assert.match(view, /class="vm-view-heading vm-page-heading"/);
  assert.match(view, /class="vm-subnav vm-page-tabs"/);
  assert.deepEqual([...view.matchAll(/data-vm-subnav-target="([^"]+)"/g)].map(m=>m[1]), ['hardware','processes','battery']);
  for (const name of ['hardware','processes','battery']) {
    assert.ok(tag('vm-tab-monitoring-' + name).includes('aria-controls="vm-panel-monitoring-' + name + '"'));
    assert.ok(tag('vm-panel-monitoring-' + name).includes('aria-labelledby="vm-tab-monitoring-' + name + '"'));
  }
  assert.match(tag('vm-tab-monitoring-battery'), /data-vm-laptop-only/);
  assert.match(view, /vm-row-panel/);
});

test('the charge, watts and track inks follow the palette, not the old hard-coded chart', () => {
  assert.match(tag('battery-history-line'), /stroke="var\(--vm-accent\)"/);
  assert.match(tag('battery-history-watt-line'), /stroke="var\(--vm-muted\)"/);
  assert.doesNotMatch(view, /#00E5FF|#1E2A4A|rgba\(211,222,239/i);
  assert.equal((view.match(/glass-card fx-metric vm-row-panel/g) || []).length, 2, 'both dials propagate native load styling to the card');
  for (const id of ['cpu-ring','gpu-ring']) assert.match(tag(id), /r="40"[^>]+stroke-dasharray="251.2"/);
  for (const id of ['battery-health-section','power-flow-section','battery-history-section']) {
    assert.match(tag(id), /class="[^"]*\bhidden\b/);
    // The host toggles .hidden, not aria-hidden: exposed sensor panels must be accessible.
    assert.doesNotMatch(tag(id), /aria-hidden="true"/);
  }
  for(const id of ['processes-status','battery-data-status']) assert.match(tag(id), /role="status"/);
});

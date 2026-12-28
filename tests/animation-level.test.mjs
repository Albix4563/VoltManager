import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as animationLevel from '../src/VoltManager/wwwroot/js/core/animation-level.js';
import { initPerfGuard, effective, hardwareTier } from '../src/VoltManager/wwwroot/js/core/perf-guard.js';
import { installBrowser } from './helpers/browser-env.mjs';

const indexHtml = readFileSync(
  new URL('../src/VoltManager/wwwroot/index.html', import.meta.url),
  'utf8');

test('Auto avoids rich motion even on capable PCs', () => {
  assert.equal(animationLevel.recommendedLevel('lite'), 'low');
  assert.equal(animationLevel.recommendedLevel('balanced'), 'medium');
  assert.equal(animationLevel.recommendedLevel('full'), 'medium');
});

test('classifyHardwareTier matches the main UI hardware thresholds', () => {
  assert.equal(animationLevel.classifyHardwareTier(4, 8), 'lite');
  assert.equal(animationLevel.classifyHardwareTier(16, 2), 'lite');
  assert.equal(animationLevel.classifyHardwareTier(8, 4), 'balanced');
  assert.equal(animationLevel.classifyHardwareTier(16, 5), 'full');
  assert.equal(animationLevel.classifyHardwareTier(undefined, 8), 'full');
});

test('resolveLevel keeps explicit levels and treats every other setting as auto', () => {
  for (const level of ['low', 'medium', 'high']) {
    assert.equal(animationLevel.resolveLevel(level, 'balanced'), level);
  }

  assert.equal(animationLevel.resolveLevel('auto', 'lite'), 'low');
  assert.equal(animationLevel.resolveLevel(undefined, 'balanced'), 'medium');
  assert.equal(animationLevel.resolveLevel('garbage', 'full'), 'medium');
  assert.equal(animationLevel.resolveLevel('high', 'full'), 'high');
});

test('levelRank and exceedsHardwareLimit only warn beyond the hardware ceiling, not Auto', () => {
  assert.equal(animationLevel.levelRank('low'), 0);
  assert.equal(animationLevel.levelRank('medium'), 1);
  assert.equal(animationLevel.levelRank('high'), 2);
  assert.equal(animationLevel.levelRank('garbage'), -1);

  assert.equal(animationLevel.exceedsHardwareLimit('high', 'lite'), true);
  assert.equal(animationLevel.exceedsHardwareLimit('medium', 'lite'), true);
  assert.equal(animationLevel.exceedsHardwareLimit('low', 'lite'), false);
  assert.equal(animationLevel.exceedsHardwareLimit('medium', 'balanced'), false);
  assert.equal(animationLevel.exceedsHardwareLimit('auto', 'lite'), false);
  assert.equal(animationLevel.exceedsHardwareLimit('high', 'balanced'), true);
  assert.equal(animationLevel.exceedsHardwareLimit('high', 'full'), false);
});

test('perf-guard applies animation level after systeminfoloaded and settingsloaded and index exposes select', (t) => {
  const env = installBrowser({ hasWebView: false, timers: false });
  t.after(env.restore);
  initPerfGuard();
  env.document.dispatchEvent(new env.CustomEvent('systeminfoloaded', { detail: { ramTotalGb: 4, logicalCores: 2 } }));
  assert.equal(hardwareTier(), 'lite');
  assert.equal(effective(), 'low');
  assert.equal(env.document.documentElement.dataset.anim, 'low');

  env.document.dispatchEvent(new env.CustomEvent('settingsloaded', { detail: { settings: { animationLevel: 'high' } } }));
  assert.equal(effective(), 'high');
  assert.equal(env.document.documentElement.dataset.anim, 'high');
  assert.equal(env.document.documentElement.dataset.perfTier, 'full');
  assert.match(indexHtml, /id=["']animation-level-select["']/);
});

test('motion caption identifies the widgets without changing the saved animation-level contract', () => {
  const caption = indexHtml.match(/<label[^>]*for="animation-level-select"[^>]*>([\s\S]*?)<\/label>/)?.[1];
  assert.ok(caption);
  assert.match(caption, /data-i18n="nav_widgets"/);
  assert.match(caption, /data-i18n="set_animation_label"/);
});

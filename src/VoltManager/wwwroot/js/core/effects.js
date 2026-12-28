/** Paint the latest sample directly; the host controls sampling cadence. */
import { publish } from './host-globals.js';

const circumference = 251.2; // The SVG rings have r=40 and stroke-dasharray="251.2".
// CSSOM may normalize decimals or units; compare the drawn geometry, not its serialized style.
const lastGeometry = new WeakMap();
const clampPercent = value => Math.max(0, Math.min(100, value));

export function animateNumber(el, value, { suffix = '', decimals = 0, signed = false } = {}) {
  if (!el) return;
  const text = (signed && value > 0 ? '+' : '') + value.toFixed(decimals) + suffix;
  if (el.textContent !== text) el.textContent = text;
}

export function animateRing(circle, label, value) {
  if (!circle) return;
  const pct = clampPercent(value);
  const offset = Number((circumference * (1 - pct / 100)).toFixed(1));
  if (lastGeometry.get(circle) !== offset) {
    circle.style.strokeDashoffset = String(offset);
    lastGeometry.set(circle, offset);
  }
  animateNumber(label, pct, { suffix: '%' });

  // Keep the low-load stroke linked to the active theme, even between samples.
  const load = pct >= 90 ? 'high' : pct >= 72 ? 'mid' : 'low';
  if (circle.dataset.load !== load) {
    circle.dataset.load = load;
    circle.style.stroke = load === 'high' ? '#ff5a6a' : load === 'mid' ? '#ffc14a' : 'var(--vm-accent)';
    const card = circle.closest('.glass-card');
    if (card && card.dataset.load !== load) card.dataset.load = load;
  }
}

export function animateBar(bar, value) {
  if (!bar) return;
  const scale = Number((clampPercent(value) / 100).toFixed(4));
  const previous = lastGeometry.get(bar);
  if (previous === scale) return;
  if (previous === undefined) bar.style.width = '100%';
  bar.style.transform = 'scaleX(' + scale + ')';
  lastGeometry.set(bar, scale);
}

export function initEffects() {
  return publish('VoltFx', { animateNumber, animateRing, animateBar });
}

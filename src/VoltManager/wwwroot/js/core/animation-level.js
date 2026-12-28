import { publish } from './host-globals.js';

export function recommendedLevel(tier) {
  return tier === 'lite' ? 'low' : 'medium';
}

export function classifyHardwareTier(ramGb, cores) {
  const ram = Number(ramGb);
  const c = Number(cores);
  if (!Number.isFinite(ram) || !Number.isFinite(c)) return 'full';
  if (ram < 8 || c <= 2) return 'lite';
  if (ram < 16 || c <= 4) return 'balanced';
  return 'full';
}

export function resolveLevel(setting, tier) {
  return ['low', 'medium', 'high'].includes(setting)
    ? setting
    : recommendedLevel(tier);
}

export function levelRank(level) {
  if (level === 'low') return 0;
  if (level === 'medium') return 1;
  if (level === 'high') return 2;
  return -1;
}

export function exceedsHardwareLimit(level, tier) {
  // Auto favors lower rendering cost; full-tier hardware can still opt into High.
  const ceiling = tier === 'full' ? 'high' : recommendedLevel(tier);
  return levelRank(level) > levelRank(ceiling);
}

export function initAnimationLevel() {
  return publish('VoltAnimationLevel', {
    recommendedLevel,
    classifyHardwareTier,
    resolveLevel,
    levelRank,
    exceedsHardwareLimit,
  });
}

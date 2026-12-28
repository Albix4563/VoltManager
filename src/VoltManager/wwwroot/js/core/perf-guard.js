/**
 * Perf guard: (1) hardware tier at boot from RAM+cores → data-perf-tier;
 * (2) RAM-pressure lite at runtime; (3) host resource profile → one semantic
 * data-resource-profile signal. data-perf=lite is independent of the
 * saved level used by desktop widgets.
 */
import {
  recommendedLevel,
  classifyHardwareTier,
  resolveLevel,
  levelRank,
  exceedsHardwareLimit,
} from './animation-level.js';
import { Host } from './bridge.js';
import { getResourceProfile, setResourceProfile } from './state.js';
import { publish } from './host-globals.js';

const ON = 85;  // enter RAM-pressure lite mode at/above this system RAM %
const OFF = 75; // leave RAM-pressure lite mode at/below this %
const VALID_PROFILES = ['full', 'balanced', 'gaming', 'workload', 'critical'];

let ramLite = false;
let resourceLite = false;
let effectiveLite = false;
let hwTier = null;
let animationLevel = 'auto';

// Pure decision: rise past ON enters, fall past OFF leaves,
// in between hold the current state.
function decide(current, pct) {
  if (!current && pct >= ON) return true;
  if (current && pct <= OFF) return false;
  return current;
}

export function hardwareTier() {
  return hwTier;
}

export function recommended() {
  return recommendedLevel(hwTier);
}

export function effective() {
  return hwTier ? resolveLevel(animationLevel, hwTier) : null;
}

export function initPerfGuard() {
  ramLite = false;
  resourceLite = false;
  effectiveLite = false;
  hwTier = null;
  animationLevel = 'auto';
  setResourceProfile(null);

  function syncEffectiveLite() {
    const next = ramLite || resourceLite;
    if (next === effectiveLite) return;
    effectiveLite = next;
    document.documentElement.dataset.perf = effectiveLite ? 'lite' : '';
    document.dispatchEvent(new CustomEvent('perfmodechange', {
      detail: { lite: effectiveLite, ramLite, resourceLite },
    }));
  }

  function applyRamLite(next) {
    if (next === ramLite) return;
    ramLite = next;
    syncEffectiveLite();
  }

  function applyResourceProfile(state) {
    if (!state) return;
    const candidate = String(state.profile || 'full').toLowerCase();
    const profile = VALID_PROFILES.includes(candidate) ? candidate : 'full';
    const previous = getResourceProfile();
    const next = Object.assign({}, state, { profile });
    document.documentElement.dataset.resourceProfile = profile;
    setResourceProfile(next);
    publish('VoltResourceProfile', next);

    resourceLite = !!state.reducedEffects || profile === 'gaming' || profile === 'workload' || profile === 'critical';
    syncEffectiveLite();

    if (!previous || ['profile', 'uiVisible', 'uiActive', 'reducedEffects',
      'allowProcessPolling', 'processPollingIntervalMs', 'metricsIntervalMs']
      .some(key => previous[key] !== next[key])) {
      document.dispatchEvent(new CustomEvent('resourceprofilechange', { detail: next }));
    }
  }

  function currentAnimationSetting(eventDetail) {
    const detailSettings = eventDetail && (eventDetail.settings || eventDetail);
    if (detailSettings && typeof detailSettings.animationLevel === 'string') {
      return detailSettings.animationLevel;
    }
    const store = window.__voltSettings;
    const settings = store && (store.get ? store.get() : store);
    return settings && typeof settings.animationLevel === 'string'
      ? settings.animationLevel
      : animationLevel;
  }

  function applyAnimationLevel() {
    if (!hwTier) return;
    const level = resolveLevel(animationLevel, hwTier);
    const tier = level === 'low' ? 'lite' : level === 'high' ? 'full' : 'balanced';
    const html = document.documentElement;
    html.dataset.perfTier = tier;
    html.dataset.anim = level;
    document.dispatchEvent(new CustomEvent('perftierchange', {
      detail: { tier, hwTier, animationLevel: level },
    }));
  }

  function applyTier(info) {
    if (!info) return;
    hwTier = classifyHardwareTier(info.ramTotalGb, info.logicalCores);
    document.documentElement.dataset.hwTier = hwTier;
    applyAnimationLevel();
  }

  document.documentElement.dataset.resourceProfile =
    document.documentElement.dataset.resourceProfile || 'full';

  publish('VoltAnimationLevel', {
    recommendedLevel,
    classifyHardwareTier,
    resolveLevel,
    levelRank,
    exceedsHardwareLimit,
    hardwareTier,
    recommended,
    effective,
  });

  if (window.__voltSettings) animationLevel = currentAnimationSetting();
  if (window.VoltSystemInfo) applyTier(window.VoltSystemInfo);
  document.addEventListener('systeminfoloaded', (e) => {
    applyTier(e.detail || window.VoltSystemInfo);
  });
  document.addEventListener('settingsloaded', (e) => {
    animationLevel = currentAnimationSetting(e.detail);
    applyAnimationLevel();
  });
  document.addEventListener('animationlevelchange', (e) => {
    animationLevel = e.detail && e.detail.level ? e.detail.level : currentAnimationSetting();
    applyAnimationLevel();
  });

  function syncDocumentHidden() {
    if (document.hidden) {
      document.documentElement.dataset.hidden = 'true';
    } else {
      delete document.documentElement.dataset.hidden;
    }
  }
  syncDocumentHidden();
  document.addEventListener('visibilitychange', syncDocumentHidden);

  if (Host && Host.on) {
    Host.on('metrics', (m) => {
      if (!m || typeof m.ramPct !== 'number') return;
      applyRamLite(decide(ramLite, m.ramPct));
    });
    Host.on('resourceProfileChanged', applyResourceProfile);
  }
}

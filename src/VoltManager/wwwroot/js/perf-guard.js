// Preserve RAM-pressure, hardware cadence and the host polling policy independently of presentation.
(function () {
  const ON = 85;  // enter RAM-pressure lite mode at/above this system RAM %
  const OFF = 75; // leave RAM-pressure lite mode at/below this %
  let ramLite = false;
  let resourceLite = false;
  let effectiveLite = false;
  // Pure decision: rise past ON enters, fall past OFF leaves,
  // in between hold the current state.
  function decide(current, pct) {
    if (!current && pct >= ON) return true;
    if (current && pct <= OFF) return false;
    return current;
  }

  console.assert(
    decide(false, 80) === false && decide(false, 90) === true &&
    decide(true, 80) === true && decide(true, 70) === false,
    'perf-guard hysteresis broken');

  function syncEffectiveLite() {
    const next = ramLite || resourceLite;
    if (next === effectiveLite) return;
    effectiveLite = next;
    document.documentElement.dataset.perf = effectiveLite ? 'lite' : '';
    document.dispatchEvent(new CustomEvent('perfmodechange', {
      detail: { lite: effectiveLite, ramLite, resourceLite }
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
    const profile = ['full', 'balanced', 'gaming', 'workload', 'critical'].includes(candidate)
      ? candidate
      : 'full';
    const previous = window.VoltResourceProfile;
    document.documentElement.dataset.resourceProfile = profile;
    window.VoltResourceProfile = Object.assign({}, state, { profile });

    resourceLite = !!state.reducedEffects || profile === 'gaming' || profile === 'workload' || profile === 'critical';
    syncEffectiveLite();

    if (!previous || ['profile', 'uiVisible', 'uiActive', 'reducedEffects',
      'allowProcessPolling', 'processPollingIntervalMs', 'metricsIntervalMs']
      .some(key => previous[key] !== window.VoltResourceProfile[key])) {
      document.dispatchEvent(new CustomEvent('resourceprofilechange', {
        detail: window.VoltResourceProfile
      }));
    }
  }

  // Hardware tier still drives process cadence, never presentation.
  function applyTier(info) {
    if (!info) return;
    const ram = Number(info.ramTotalGb), cores = Number(info.logicalCores);
    const tier = !Number.isFinite(ram) || !Number.isFinite(cores) ? 'full'
      : ram < 8 || cores <= 2 ? 'lite' : ram < 16 || cores <= 4 ? 'balanced' : 'full';
    document.documentElement.dataset.hwTier = tier;
    document.dispatchEvent(new CustomEvent('perftierchange', { detail: { hwTier: tier } }));
  }
  document.documentElement.dataset.resourceProfile ||= 'full';
  applyTier(window.VoltSystemInfo);
  document.addEventListener('systeminfoloaded', e => applyTier(e.detail || window.VoltSystemInfo));

  function syncDocumentHidden() {
    const isHidden = !!document.hidden;
    if (isHidden) {
      document.documentElement.dataset.hidden = 'true';
    } else {
      delete document.documentElement.dataset.hidden;
    }
  }
  syncDocumentHidden();
  document.addEventListener('visibilitychange', syncDocumentHidden);

  if (window.Host && Host.on) {
    Host.on('metrics', function (m) {
      if (!m || typeof m.ramPct !== 'number') return;
      applyRamLite(decide(ramLite, m.ramPct));
    });
    Host.on('resourceProfileChanged', applyResourceProfile);
  }
})();

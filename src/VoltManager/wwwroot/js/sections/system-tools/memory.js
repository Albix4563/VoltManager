/**
 * Read-only system memory status panel and visibility-gated 5 s polling lifecycle.
 * Zero inline style attributes; bar widths updated via CSSOM.
 */
(function () {
    if (!Host.available) return;

    let ramMounted = false;
    let ramSession = null;
    const ramPending = new Set();

    function t(key) {
        return window.I18n && I18n.t ? I18n.t(key) : key;
    }

    function buildRamHtml() {
        return `
<div class="ram-panel relative z-10" id="ram-panel">
  <div class="flex flex-col sm:flex-row sm:items-start justify-between gap-md mb-lg">
    <p class="text-body-md text-on-surface-variant max-w-2xl" id="ram-sub-text"></p>
  </div>

  <div class="mb-md">
    <div class="ram-bar-outer" aria-hidden="true">
      <div class="ram-bar-inuse" id="ram-bar-inuse"></div>
      <div class="ram-bar-standby" id="ram-bar-standby"></div>
      <div class="ram-bar-free"></div>
    </div>
    <div class="flex items-center gap-lg mt-sm flex-wrap">
      <div class="ram-legend">
        <div class="ram-legend-dot ram-legend-dot--inuse"></div>
        <span id="ram-legend-inuse"></span>
      </div>
      <div class="ram-legend">
        <div class="ram-legend-dot ram-legend-dot--standby"></div>
        <span id="ram-legend-standby"></span>
      </div>
      <div class="ram-legend">
        <div class="ram-legend-dot ram-legend-dot--free"></div>
        <span id="ram-legend-free"></span>
      </div>
    </div>
  </div>

  <div class="grid grid-cols-3 gap-sm mb-lg" id="ram-stats-grid">
    <div class="ram-stat-card">
      <div class="ram-stat-val" id="ram-val-inuse">—</div>
      <div class="ram-stat-label" id="ram-lbl-inuse"></div>
    </div>
    <div class="ram-stat-card ram-stat-card--standby">
      <div class="ram-stat-val" id="ram-val-standby">—</div>
      <div class="ram-stat-label" id="ram-lbl-standby"></div>
    </div>
    <div class="ram-stat-card">
      <div class="ram-stat-val" id="ram-val-free">—</div>
      <div class="ram-stat-label" id="ram-lbl-free"></div>
    </div>
  </div>

  <p class="text-label-sm text-on-surface-variant">
    <span id="ram-total-label"></span>
    <span class="text-on-surface font-semibold ml-1" id="ram-total-val">—</span>
  </p>
</div>`;
    }

    function mountRamUi() {
        const mount = document.getElementById('vm-system-memory') || document.getElementById('ram-status-mount');
        const existing = document.getElementById('ram-panel');
        if (existing) {
            if (mount && existing.parentElement !== mount) mount.appendChild(existing);
            ramMounted = true;
            return;
        }
        if (!mount) return;
        mount.innerHTML = buildRamHtml();
        ramMounted = true;
        refreshRamLabels();
    }

    function refreshRamLabels() {
        const map = {
            'ram-sub-text': 'ram_sub',
            'ram-legend-inuse': 'ram_inuse',
            'ram-legend-standby': 'ram_standby',
            'ram-legend-free': 'ram_free',
            'ram-lbl-inuse': 'ram_inuse',
            'ram-lbl-standby': 'ram_standby',
            'ram-lbl-free': 'ram_free',
            'ram-total-label': 'ram_total',
        };
        Object.entries(map).forEach(([id, key]) => {
            const el = document.getElementById(id);
            if (el) el.textContent = t(key);
        });
    }

    function applyRamStatus(status) {
        if (!status) return;

        const pctInUse = Math.max(0, Math.min(100, status.inUsePct));
        const pctStandby = Math.max(0, Math.min(100 - pctInUse, status.standbyPct));

        const barInUse = document.getElementById('ram-bar-inuse');
        const barStandby = document.getElementById('ram-bar-standby');
        if (barInUse) barInUse.style.width = pctInUse + '%';
        if (barStandby) barStandby.style.width = pctStandby + '%';

        const setVal = (id, gb) => {
            const el = document.getElementById(id);
            if (!el) return;
            const text = (Number.isFinite(Number(gb)) ? Number(gb).toFixed(1) : '--') + ' GB';
            if (el.textContent !== text) el.textContent = text;
        };
        setVal('ram-val-inuse', status.inUseGb);
        setVal('ram-val-standby', status.standbyGb);
        setVal('ram-val-free', status.freeGb);

        const total = document.getElementById('ram-total-val');
        if (total) {
            const totalText = (Number.isFinite(Number(status.totalGb)) ? Number(status.totalGb).toFixed(1) : '--') + ' GB';
            if (total.textContent !== totalText) total.textContent = totalText;
        }
    }

    function ramWindowVisible() {
        return !document.hidden && window.VoltResourceProfile?.uiVisible !== false;
    }

    async function loadRamStatus(session) {
        if (session !== ramSession || !ramWindowVisible() || ramPending.has(session)) return;
        // Leave room to refresh on return even if a previous visit stalled; coalesce resumes at 2.
        if (ramPending.size >= 2) {
            session.waiting = true;
            return;
        }
        session.waiting = false;
        ramPending.add(session);
        try {
            const status = await Host.call('getMemoryStatus');
            if (session === ramSession && ramWindowVisible()) applyRamStatus(status);
        } catch (err) {
            if (session === ramSession && ramWindowVisible()) console.error('getMemoryStatus failed', err);
        } finally {
            ramPending.delete(session);
            if (ramSession?.waiting) void loadRamStatus(ramSession);
        }
    }

    function stopRamRefresh() {
        if (!ramSession) return;
        clearInterval(ramSession.timer);
        ramSession = null;
    }

    function syncRamVisibility() {
        if (!ramWindowVisible()) {
            stopRamRefresh();
            return;
        }
        if (ramSession) return;
        const session = { timer: null, waiting: false };
        ramSession = session;
        session.timer = setInterval(() => loadRamStatus(session), 5000);
        void loadRamStatus(session);
    }

    function activateRamPanel() {
        mountRamUi();
        document.addEventListener('visibilitychange', syncRamVisibility);
        document.addEventListener('resourceprofilechange', syncRamVisibility);
        syncRamVisibility();
    }

    function deactivateRamPanel() {
        document.removeEventListener('visibilitychange', syncRamVisibility);
        document.removeEventListener('resourceprofilechange', syncRamVisibility);
        stopRamRefresh();
    }

    document.addEventListener('langchanged', () => {
        if (ramMounted) refreshRamLabels();
    });

    if (window.VoltViewLifecycle) {
        VoltViewLifecycle.register('memory-status', {
            matches: route =>
                (route.view === 'power' && route.subviews.power === 'ram') ||
                (route.view === 'system-tools' && route.subviews['system-tools'] === 'memory'),
            init() { mountRamUi(); },
            activate: activateRamPanel,
            deactivate: deactivateRamPanel,
            dispose: deactivateRamPanel,
        });
    }
})();

import test from 'node:test';
import assert from 'node:assert/strict';
import { metricHarness as harness } from './helpers/main-metric-projection.mjs';

test('five equal Overview projections cost no frames, route searches, or plan/action scans', () => {
    const h = harness();
    h.metrics(); h.flush();
    assert.equal(h.id('ov-metric-cpu').textContent, '20%');
    const before = { ...h.stats };
    for (let i = 0; i < 5; i++) {
        h.metrics({ cpu: 20.2, timestampUtc: i, cpuClock: 3200 + i });
        h.flush();
    }
    assert.deepEqual(h.stats, before);
    h.metrics({ cpu: 20.51 }); h.metrics({ cpu: 62.9, timestampUtc: '2026-12-17T10:00:05Z' });
    h.metrics({ cpu: 95, timestampUtc: '2026-12-17T10:00:04Z' }); h.flush();
    assert.equal(h.id('ov-metric-cpu').textContent, '95%');
    assert.equal(h.stats.frames - before.frames, 1, 'one frame consumes only the last metric in the burst');
    assert.equal(h.stats.statusQueries, before.statusQueries, 'changed KPIs must not scan plans/actions either');
});

test('missing initial sample, unavailable GPU and a genuine idle 0% remain distinct', () => {
    const h = harness();
    assert.equal(h.id('ov-metric-gpu').textContent, '--%');
    h.metrics({ gpu: 0, gpuAvailable: false }); h.flush();
    assert.equal(h.id('ov-metric-gpu').textContent, 'N/D');
    h.metrics({ gpu: 0 }); h.flush();
    assert.equal(h.id('ov-metric-gpu').textContent, '0%');
    assert.equal(Number(h.id('ov-meter-gpu').style.transform.slice(7, -1)), 0);
});

test('sample before lazy status, even on a different route, hydrates without waiting for another sample', () => {
    const h = harness({ mount: false });
    h.context.VoltUiReorg.ready = false;
    h.metrics({ cpu: 49 });
    assert.equal(h.id('cpu-pct').textContent, '49%', 'legacy Home remains usable before the router');
    h.context.VoltUiReorg.ready = true;
    h.route('monitoring'); h.metrics({ cpu: 53.1 });
    assert.equal(h.id('cpu-pct').textContent, '53%', 'Hardware remains usable while lazy status is loading');
    h.route('settings'); h.metrics({ cpu: 63.6 });
    h.mountStatus(); h.route('overview'); h.flush();
    assert.equal(h.id('ov-metric-cpu').textContent, '64%');
    h.route('monitoring'); h.flush();
    assert.equal(h.id('cpu-pct').textContent, '64%');
    assert.equal(h.id('ram-detail').textContent, '7.6 GB / 16.0 GB In Use');
    h.route('overview'); h.flush();
    assert.equal(h.id('ov-metric-cpu').textContent, '64%');
    assert.equal(h.requests.size, 0, 'hydration must not require a metrics RPC');
});

test('Hardware uses raw ring geometry and 72/90 load thresholds, unlike Overview integer text', () => {
    const h = harness(); h.route('monitoring'); h.flush();
    for (const [cpu, label, load, off] of [[71.9, '72%', 'low', 70.6], [72.1, '72%', 'mid', 70.1],
            [89.9, '90%', 'mid', 25.4], [90.1, '90%', 'high', 24.9]]) {
        h.metrics({ cpu }); h.flush();
        assert.equal(h.id('cpu-pct').textContent, label);
        assert.equal(h.id('cpu-card').dataset.load, load);
        assert.equal(Number(h.id('cpu-ring').style.strokeDashoffset), off);
    }
    h.route('monitoring', 'processes'); h.flush();
    const before = { ...h.stats };
    h.metrics({ cpu: 7, cpuClock: null, ramUsedGb: 8.44 }); h.flush();
    assert.equal(h.id('cpu-pct').textContent, '90%', 'no off-panel Hardware paint');
    assert.deepEqual(h.stats, before);
    h.route('monitoring', 'hardware'); h.flush();
    assert.equal(h.id('cpu-pct').textContent, '7%');
    assert.equal(h.id('ram-detail').textContent, '8.4 GB / 16.0 GB In Use');
    assert.equal(h.id('cpu-clock').classList.contains('hidden'), true);
});

test('host and document visibility gate both the watchdog and queued paints; inactive-visible still renders', () => {
    const h = harness(); h.metrics(); h.flush();
    assert.equal(h.intervals.size, 1);
    h.metrics({ cpu: 40 });
    h.profile(false, false);
    assert.equal(h.intervals.size, 0);
    h.flush();
    assert.equal(h.id('ov-metric-cpu').textContent, '20%', 'a frame queued before host hide must not paint');
    const hiddenFrames = h.stats.frames;
    h.metrics({ cpu: 66 }); h.docHidden(true); h.profile(true, false); h.metrics({ cpu: 76 }); h.flush();
    assert.equal(h.stats.frames, hiddenFrames);
    assert.equal(h.intervals.size, 0);
    h.docHidden(false); h.profile(true, false); h.docHidden(false); h.flush();
    assert.equal(h.stats.frames - hiddenFrames, 1, 'duplicate restore signals coalesce');
    assert.equal(h.id('ov-metric-cpu').textContent, '76%');
    assert.equal(h.intervals.size, 1);
    h.metrics({ cpu: 78 }); h.flush();
    assert.equal(h.id('ov-metric-cpu').textContent, '78%');
    h.docHidden(true); h.profile(false, false); h.metrics({ cpu: 9 }); h.docHidden(false); h.flush();
    assert.equal(h.intervals.size, 0);
    assert.equal(h.id('ov-metric-cpu').textContent, '78%');
    h.profile(true, true); h.flush();
    assert.equal(h.id('ov-metric-cpu').textContent, '9%');
    const restoredFrames = h.stats.frames;
    h.docHidden(true); h.metrics({ cpu: 9 }); h.docHidden(false); h.flush();
    h.profile(true, false); h.docHidden(false); h.flush();
    assert.equal(h.stats.frames - restoredFrames, 1, 'unchanged restore needs just one frame, even after later duplicate signals');
    assert.equal(h.intervals.size, 1);
    assert.equal(h.id('ov-metric-cpu').textContent, '9%');
});

test('same-frame status changes and delayed snapshots cannot be swallowed by metric deduplication', async () => {
    const h = harness({ bridge: true }); h.metrics(); h.flush();
    h.metrics({ cpu: 81 }); h.host('keepAwakeChanged', { enabled: true }); h.host('appPowerProfileActivityChanged', { active: true });
    assert.equal(h.frames.size, 1);
    h.flush();
    h.requests.get('getKeepAwakeState')({ enabled: false }); h.requests.get('getAppPowerProfileStatus')({ active: false });
    await new Promise(resolve => setImmediate(resolve)); h.flush();
    assert.equal(h.id('ov-metric-cpu').textContent, '81%');
    assert.equal(h.id('ov-auto-profile').textContent, 'EN:profile_detected');
    assert.equal(h.actions.find(button => button.dataset.vmAction === 'keep-awake').classList.contains('active'), true);
});

test('watchdog catches silent checked writes; route and language refresh global status and page-specific details', () => {
    const h = harness(); h.metrics(); h.flush();
    h.route('automations'); h.flush();
    h.id('master-toggle').checked = true; h.id('rule-saver-toggle').checked = true;
    h.id('power-flow-percent').textContent = '0%';
    h.intervals.values().next().value.fn(); h.flush();
    assert.equal(h.id('vm-rules-count').textContent, 'EN:rules_count_one');
    assert.equal(h.id('vm-top-automation').textContent, 'EN:state_active');
    assert.equal(h.id('vm-top-battery').textContent, '0%');
    h.plans[1].textContent = 'Bilanciato'; h.language('IT'); h.flush();
    assert.equal(h.id('vm-top-plan').textContent, 'Bilanciato');
    assert.equal(h.id('vm-rules-count').textContent, 'IT:rules_count_one');
    h.id('manual-override-chip').classList.remove('hidden');
    h.id('manual-override-label').textContent = 'Bloccato per 20m';
    h.route('overview'); h.flush();
    assert.equal(h.id('ov-status-override').textContent, 'Bloccato per 20m');
    assert.equal(h.id('ov-status-automation').textContent, 'IT:state_inactive');
    assert.equal(h.id('ov-auto-rules').textContent, 'IT:rules_count_one');
    assert.equal(h.actions.find(button => button.dataset.vmAction === 'balanced').classList.contains('active'), true,
        'the translated label Bilanciato must retain its stable plan identity');
    h.host('activePlanChanged', { plan: 'powerSaver' });
    h.plans[0].textContent = 'Power Efficiency';
    h.language('EN'); h.flush();
    assert.equal(h.id('ov-status-plan').textContent, 'Power Efficiency');
    assert.equal(h.actions.find(button => button.dataset.vmAction === 'saver').classList.contains('active'), true);
});

test('unavailable Hardware keeps its translated placeholder across delayed system info and recovers the device name', () => {
    const h = harness(); h.route('monitoring'); h.metrics({ gpuAvailable: false }); h.flush();
    assert.equal(h.id('gpu-name').textContent, 'EN:dash_gpu_unavailable');
    h.language('IT'); h.flush();
    assert.equal(h.id('gpu-name').textContent, 'IT:dash_gpu_unavailable');
    h.context.VoltSystemInfo = { gpuName: 'Fixture GPU' }; h.dispatch('systeminfoloaded', h.context.VoltSystemInfo);
    h.id('gpu-name').textContent = 'Fixture GPU'; h.flush();
    assert.equal(h.id('gpu-name').textContent, 'IT:dash_gpu_unavailable');
    h.metrics({ gpu: 0 }); h.flush();
    assert.equal(h.id('gpu-name').textContent, 'Fixture GPU');
    assert.equal(h.id('gpu-pct').textContent, '0%');
});

test('a saved override is not an observed active plan or quick-action selection', () => {
    const h = harness();
    const settings = { override: { plan: 'performance' }, masterAutomationEnabled: true };
    h.context.__voltSettings = { get: () => settings };
    const planActions = h.actions.filter(button => ['saver', 'balanced', 'performance'].includes(button.dataset.vmAction));
    const selected = () => planActions.filter(button => button.classList.contains('active')).map(button => button.dataset.vmAction);
    const refresh = () => { h.dispatch('settingsloaded'); h.flush(); };

    h.host('activePlanChanged', { plan: null });
    refresh();
    assert.equal(h.id('vm-top-plan').textContent, '--');
    assert.equal(h.id('ov-status-plan').textContent, '--');
    assert.deepEqual(selected(), []);

    h.host('activePlanChanged', { plan: 'powerSaver' });
    refresh();
    assert.equal(h.id('vm-top-plan').textContent, 'Power Saver');
    assert.deepEqual(selected(), ['saver']);

    h.host('activePlanChanged', { plan: 'custom-fixture' });
    refresh();
    assert.equal(h.id('vm-top-plan').textContent, '--');
    assert.deepEqual(selected(), []);
    assert.deepEqual(settings.override, {plan:'performance'});
});

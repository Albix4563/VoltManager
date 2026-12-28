/**
 * Capability detection (battery), quick actions, and widget filter helpers for the router.
 */
export function createRouterActions({
    win, doc, $, Host, state, reveal, hidden, click,
    dispatchEvent, syncLaptopOnly, setBatteryOnlyVisible,
    activateView, activateSubview, activateDetail,
}) {
    let keepAwakeInFlight = false;

    function hasReadableBatteryPercent() {
        const value = $('power-flow-percent')?.textContent.trim() || '';
        return value !== '' && value !== '--' && value !== '--%';
    }

    function syncBatteryCapabilityUi() {
        syncLaptopOnly();
        const hasBattery = state.hasBattery === true;
        const pendingOwner = reveal.getWaitingForBattery();
        if (pendingOwner && state.hasBattery !== null) {
            reveal.clearWaitingForBattery();
            if (hasBattery) {
                if (pendingOwner === 'source') activateDetail('source', 'battery', false);
                else activateSubview('monitoring', 'battery', false);
            }
        }
        if (!hasBattery && state.details.source === 'battery') activateDetail('source', 'screen', false);
        const batteryTab = doc.querySelector('[data-vm-subnav-group="monitoring"][data-vm-subnav-target="battery"]');
        setBatteryOnlyVisible(batteryTab, hasBattery);
        setBatteryOnlyVisible($('pref-power-source-plan-home'), hasBattery);
        if (!hasBattery && state.subviews.monitoring === 'battery') activateSubview('monitoring', 'hardware', false);
        setBatteryOnlyVisible($('vm-top-battery-chip'), hasBattery && hasReadableBatteryPercent());
    }

    function applySystemInfo(info) {
        if (!info || typeof info.hasBattery !== 'boolean') return;
        state.hasBattery = info.hasBattery;
        syncBatteryCapabilityUi();
        dispatchEvent('voltbatteryavailabilitychanged', { hasBattery: state.hasBattery });
    }

    function installBatteryCapabilityDetection() {
        syncBatteryCapabilityUi();
        if (win.VoltSystemInfo) applySystemInfo(win.VoltSystemInfo);
        doc.addEventListener('systeminfoloaded', (event) => applySystemInfo(event.detail));
        doc.addEventListener('voltbatteryavailabilitychanged', (event) => {
            if (typeof event.detail?.hasBattery === 'boolean' && state.hasBattery !== event.detail.hasBattery) {
                state.hasBattery = event.detail.hasBattery;
                syncBatteryCapabilityUi();
            }
        });
        const percent = $('power-flow-percent');
        const ObserverCtor = win.MutationObserver || (typeof MutationObserver !== 'undefined' ? MutationObserver : null);
        if (percent && ObserverCtor) {
            new ObserverCtor(syncBatteryCapabilityUi).observe(percent, {
                childList: true,
                subtree: true,
                characterData: true,
            });
        }
        if (state.hasBattery == null && Host?.available) {
            Host.call('getSystemInfo').then((info) => {
                if (!win.VoltSystemInfo) win.VoltSystemInfo = info;
                applySystemInfo(info);
            }).catch((error) => console.error('getSystemInfo failed while resolving battery capability', error));
        } else {
            syncBatteryCapabilityUi();
        }
    }

    async function quickAction(action) {
        if (['saver', 'balanced', 'performance'].includes(action)) {
            const planName = action === 'saver' ? 'powerSaver' : action;
            click(doc.querySelector(`#plan-control [data-plan="${planName}"]`));
            return;
        }
        if (action === 'automatic') {
            const chip = $('manual-override-chip');
            if ($('btn-clear-manual-override') && !hidden(chip)) {
                click($('btn-clear-manual-override'));
            } else {
                const master = $('master-toggle');
                const EventCtor = win.Event || Event;
                if (master && !master.checked) {
                    master.checked = true;
                    master.dispatchEvent(new EventCtor('change', { bubbles: true }));
                }
                if (Host?.available) {
                    Host.call('clearManualOverride').catch((error) => console.error('clearManualOverride failed', error));
                }
            }
            return;
        }
        if (action === 'gaming') {
            const active = !!(win.__voltGamingMode?.isActive?.());
            if (win.__voltGamingMode?.setEnabled) {
                win.__voltGamingMode.setEnabled(!active).catch((error) => console.error('setGamingMode failed', error));
            } else {
                click($('pref-gaming-mode-home'));
            }
            return;
        }
        if (action === 'keep-awake') {
            if (keepAwakeInFlight || !Host?.available) return;
            keepAwakeInFlight = true;
            try {
                const current = await Host.call('getKeepAwakeState');
                await Host.call('setKeepAwake', { enabled: !current?.enabled });
            } catch (error) {
                console.error('setKeepAwake failed', error);
            } finally {
                keepAwakeInFlight = false;
            }
        }
    }

    function filterWidgets(filter) {
        state.widgetFilter = filter;
        doc.querySelectorAll('.vm-widget-filters [data-widget-filter]').forEach((button) => {
            const active = button.dataset.widgetFilter === filter;
            button.classList.toggle('active', active);
            button.setAttribute('aria-pressed', active ? 'true' : 'false');
        });
        const sections = Array.from(doc.querySelectorAll('#widgets-groups > section'));
        sections.forEach((section) => {
            section.classList.toggle('hidden', filter !== 'all' && section.dataset.widgetState !== filter);
        });
        const empty = $('vm-widget-filter-empty');
        if (empty) {
            const hasVisible = sections.length === 0 || sections.some((section) => !section.classList.contains('hidden'));
            empty.classList.toggle('hidden', hasVisible);
            empty.setAttribute('aria-hidden', hasVisible ? 'true' : 'false');
        }
    }

    return {
        syncBatteryCapabilityUi,
        installBatteryCapabilityDetection,
        quickAction,
        filterWidgets,
        viewShortcut: () => activateView,
    };
}

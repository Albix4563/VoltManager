/**
 * Capability detection (battery) and quick actions for the router.
 */
import { isSettingsLoaded, setSystemInfo } from '../sections/overview/settings-store.js';
import { isGamingModeActive, resumeAutomation, setGamingMode } from '../sections/overview/shell.js';
import { reportActionFailure } from './action-feedback.js';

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
                if (!win.VoltSystemInfo) setSystemInfo(info);
                applySystemInfo(info);
            }).catch((error) => console.error('getSystemInfo failed while resolving battery capability', error));
        } else {
            syncBatteryCapabilityUi();
        }
    }

    async function quickAction(action) {
        if (Host?.available && !isSettingsLoaded()) return;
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
                await resumeAutomation();
            }
            return;
        }
        if (action === 'gaming') {
            await setGamingMode(!isGamingModeActive()).catch(error => reportActionFailure(error, 'action_gaming_failed'));
            return;
        }
        if (action === 'keep-awake') {
            if (keepAwakeInFlight || !Host?.available) return;
            keepAwakeInFlight = true;
            try {
                const current = await Host.call('getKeepAwakeState');
                if (typeof current?.enabled !== 'boolean') throw new Error('Invalid keep-awake state.');
                if (!isSettingsLoaded()) return;
                const result = await Host.call('setKeepAwake', { enabled: !current.enabled });
                if (result?.enabled !== !current.enabled) throw new Error('setKeepAwake was not acknowledged.');
            } catch (error) {
                reportActionFailure(error, 'action_keep_awake_failed');
            } finally {
                keepAwakeInFlight = false;
            }
        }
    }

    return {
        syncBatteryCapabilityUi,
        installBatteryCapabilityDetection,
        quickAction,
        viewShortcut: () => activateView,
    };
}

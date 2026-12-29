import test from 'node:test';
import assert from 'node:assert/strict';
import { installBrowser } from './helpers/browser-env.mjs';
import { FakeNode, event } from './helpers/dom-harness.mjs';
import { installBridge } from '../src/VoltManager/wwwroot/js/core/bridge.js';
import { installLifecycle } from '../src/VoltManager/wwwroot/js/core/lifecycle.js';
import { createI18n } from '../src/VoltManager/wwwroot/js/i18n/index.js';
import { initTimeouts } from '../src/VoltManager/wwwroot/js/sections/power-plans/timeouts.js';

test('Screen reentry resumes one read for the current plan; an old Battery crossing cannot overwrite it', async (t) => {
    const env = installBrowser();
    const { document } = env;
    installBridge();
    await createI18n({ surface:'dashboard', load:async () => ({}) }).ready;
    const lifecycle = installLifecycle();
    t.after(() => { lifecycle.reset(); env.restore(); });

    const add = id => document.registerId(new FakeNode({ id }));
    for (const id of ['power-timeouts-mount','power-timeout-loading','power-timeout-read-error',
        'power-timeout-fields','power-timeout-retry','power-timeout-status']) add(id);
    const plan = add('power-timeout-plan-select');
    Object.defineProperties(plan,{
        options:{ get() { return this.children; } },
        innerHTML:{ set(value) { assert.equal(value,''); this.replaceChildren(); this.value=''; } },
    });
    const display = add('power-timeout-display-ac');
    document.registerSelector('[data-timeout-key]',[display]);

    const navigate = detail => lifecycle.transition({
        view:'power-plans', subviews:{'power-plans':'source'}, detail,
    });
    const messages = method => env.sent.filter(request=>request.method===method);
    const catalogs = () => messages('listPowerPlans');
    const reads = () => messages('getPlanTimeouts');
    const activeGuid = 'synthetic-active', manual = 'synthetic-manual';
    const list = [{guid:activeGuid,name:'Active plan',isActive:true},{guid:manual,name:'Other plan'}];
    const params = (seconds, planGuid=activeGuid) => ({
        planGuid,displayTimeoutAc:seconds,displayTimeoutDc:180,sleepTimeoutAc:600,sleepTimeoutDc:300,
    });
    const reply = async (request, result) => {
        assert.ok(request, 'reply requires a real bridge request');
        env.respond({id:request.id,ok:true,result});
        await new Promise(resolve=>setImmediate(resolve));
    };
    const loading = () => !document.getElementById('power-timeout-loading').hidden;
    const fields = () => !document.getElementById('power-timeout-fields').hidden;
    const error = () => !document.getElementById('power-timeout-read-error').hidden;
    initTimeouts();

    navigate('screen');
    assert.equal(catalogs().length,1,'cold entry starts one catalog request');
    navigate('battery');
    navigate('screen');
    assert.equal(catalogs().length,1,'reentry joins the catalog already in flight');
    assert.equal(reads().length,0,'timeouts wait for the real catalog');
    assert.ok(loading() && display.disabled);
    await reply(catalogs()[0],list);
    assert.equal(reads().length,1,'catalog ready starts exactly one timeout read');
    assert.equal(reads()[0].payload.planGuid,activeGuid);

    navigate('battery');
    navigate('screen');
    assert.equal(catalogs().length,1,'warm reentry does not refetch the catalog');
    assert.equal(reads().length,2,'warm reentry starts the replacement timeout RPC');
    assert.equal(reads()[1].payload.planGuid,activeGuid);
    navigate('screen');
    assert.equal(reads().length,2,'same owner activation does not duplicate the RPC');
    await reply(reads()[1],params(600));
    assert.ok(fields() && !loading() && !display.disabled);
    await reply(reads()[0],params(300));
    assert.equal(display.value,'600','old success cannot overwrite newer ready view');

    navigate('battery');
    navigate('screen');
    assert.equal(reads().length,3);
    navigate('battery');
    await reply(reads()[2],params(300));
    assert.equal(display.value,'600','reading while Battery is active cannot mutate the editor');
    navigate('screen');
    assert.equal(reads().length,4);
    await reply(reads()[3],null);
    assert.ok(error() && !fields() && display.disabled);
    document.getElementById('power-timeout-retry').dispatchEvent(event('click'));
    assert.equal(reads().length,5);
    assert.equal(reads()[4].payload.planGuid,activeGuid);
    await reply(reads()[4],params(120));
    assert.ok(fields() && !error());

    plan.value=manual;
    document.dispatchEvent(event('change',{target:plan}));
    assert.equal(reads().length,6);
    await reply(reads()[5],params(900,manual));
    navigate('battery');
    env.respond({event:'activePlanChanged',data:null});
    navigate('screen');
    assert.equal(catalogs().length,2,'dirty warm catalog refreshes');
    assert.equal(reads().length,6,'dirty catalog does not issue ahead of its refresh');
    await reply(catalogs()[1],list);
    assert.equal(reads().length,7,'dirty refresh issues exactly one timeout RPC');
    assert.equal(reads()[6].payload.planGuid,manual,'explicit non-active selection survives reentry');
    await reply(reads()[6],params(900,manual));
    assert.equal(plan.value,manual);
    assert.equal(display.value,'900');

    plan.value=activeGuid;
    document.dispatchEvent(event('change',{target:plan}));
    await reply(reads()[7],params(600));
    navigate('battery');
    env.respond({event:'activePlanChanged',data:null});
    navigate('screen');
    await reply(catalogs()[2],list.map(row=>({...row,isActive:row.guid===manual})));
    assert.equal(reads().length,9);
    assert.equal(reads()[8].payload.planGuid,manual,'following the active plan survives reentry and a catalog change');
    await reply(reads()[8],params(300,manual));
    assert.equal(messages('setPlanParameter').length,0,'navigating and receiving never write');
});

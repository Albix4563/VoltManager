import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
const src = p => readFileSync(new URL('../src/VoltManager/wwwroot/'+p,import.meta.url),'utf8');
test('hardware tiers still classify real sampling hardware but cannot raise effects, including legacy high settings', () => {
  const dataset={anim:'low',perfTier:'lite'}, event=new Map(), pushed=[];
  const document={documentElement:{dataset},addEventListener:(k,fn)=>event.set(k,fn),dispatchEvent:e=>pushed.push(e)};
  const window={__voltSettings:{get:()=>({animationLevel:'high'})}};
  runInNewContext(src('js/perf-guard.js'),{document,window,console,CustomEvent:class {constructor(type,{detail}){Object.assign(this,{type,detail});}}});
  for (const [ramTotalGb,logicalCores,expected] of [[4,8,'lite'],[32,2,'lite'],[12,12,'balanced'],[32,4,'balanced'],[32,12,'full']]) {
    event.get('systeminfoloaded')({detail:{ramTotalGb,logicalCores}});
    assert.equal(dataset.hwTier,expected); assert.equal(pushed.at(-1).detail.hwTier,expected);
    assert.equal(dataset.anim,'low'); assert.equal(dataset.perfTier,'lite'); assert.equal(dataset.fx,undefined);
  }
  assert.equal(event.has('animationlevelchange'),false);
});

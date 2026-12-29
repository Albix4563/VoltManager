import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('./VoltManager.WindowsHarness/TrayReadiness.js', import.meta.url), 'utf8');

// This isolates the read-only readiness gates; physical pixel registration is tested by WindowsHarness.
async function fixture() {
  const box = (left,top,right,bottom) => ({left,top,right,bottom,width:right-left,height:bottom-top});
  function element(bounds, textContent='') {
    return {textContent,bounds,shown:true,closest:()=>null,checkVisibility(){return this.shown;},
      getBoundingClientRect(){return this.bounds;}, contains(node){return this===node;}};
  }
  const link=element(box(12,6,104,40)), section=element(box(12,64,900,800)),
    title=element(box(24,81,224,105),'Overview'), plan=element(box(42,205,340,231),'Balanced');
  link.classList={contains:()=>true};
  section.querySelector=s=>s==='#ov-status-plan'?plan:s==='h2.vm-view-title'?title:null;
  let selected=true;
  const document={
    hidden:false,
    querySelector:s=>selected && s.includes('overview') ? (s.startsWith('#nav-list')?link:section) : null,
    elementFromPoint:(x,y)=>[link,title,plan,section].find(({shown,bounds:r})=>shown && r.left<=x && x<=r.right && r.top<=y && y<=r.bottom),
    createRange(){let text;return {selectNodeContents(el){text=el;},getBoundingClientRect(){return text.bounds;}};}
  };
  const ctx={document,location:{origin:'https://app.local',pathname:'/index.html'},innerWidth:1000,innerHeight:900,
    getComputedStyle:()=>({left:'4px',right:'4px'}),Promise,
    Host:{available:true,call:async method=>method==='checkDefaultPlans'?{allPresent:true,missing:[]}:{shouldPrompt:false}},
    VoltSetup:{ready:Promise.resolve()},__voltSettings:{get:()=>({welcomeCompleted:true,tourCompleted:true})}};
  ctx.window=ctx;
  runInNewContext(script,ctx);
  const api=ctx.__voltTrayEvidence;
  assert.equal(await api.prepare(),'ready');
  return {read:()=>api.landmarks('overview'),title,plan,deselect:()=>{selected=false;}};
}

test('Overview landmarks report title ink, never the active plan as the paint target',async()=>{
  const {read,title,plan}=await fixture();
  assert.notEqual(title.bounds.left,plan.bounds.left);
  assert.deepEqual({...read()},{barLeft:16,barRight:100,titleLeft:title.bounds.left,titleRight:title.bounds.right});
});

test('missing plan value, hidden data, empty or hidden heading and stale route never qualify',async()=>{
  const {read,title,plan,deselect}=await fixture();
  for(const bad of ['','  ','--',' -- ']) {plan.textContent=bad;assert.equal(read(),null);}
  plan.textContent='Balanced';plan.shown=false;assert.equal(read(),null);
  plan.shown=true;title.shown=false;assert.equal(read(),null);
  title.shown=true;title.textContent='   ';assert.equal(read(),null);
  title.textContent='Overview';assert.ok(read());deselect();assert.equal(read(),null);
});

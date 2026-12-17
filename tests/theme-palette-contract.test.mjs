import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
const src = p => readFileSync(new URL('../src/VoltManager/'+p,import.meta.url),'utf8');
const css=src('wwwroot/css/theme-colors.css'), host=src('Services/ThemeService.cs');
const names=['bg','surface','surface-high','accent','accent-dim','accent-hover','text','muted','border','on-accent'];
function cssValues(block) { return Object.fromEntries([...block.matchAll(/--vm-([\w-]+):\s*(#[\dA-F]{6});/gi)].map(m=>[m[1],m[2]])); }
const dark=cssValues(css.match(/:root\s*\{([^}]+)\}/s)[1]);
const light={...dark,...cssValues(css.match(/:root\[data-appearance-mode="light"\]\s*\{([^}]+)\}/s)[1])};
function luminance(hex) { return hex.slice(1).match(/../g).map(x=>parseInt(x,16)/255).map(x=>x<=.04045?x/12.92:((x+.055)/1.055)**2.4).reduce((a,x,i)=>a+x*[.2126,.7152,.0722][i],0); }
function contrast(a,b) { const [lo,hi]=[luminance(a),luminance(b)].sort((x,y)=>x-y);return (hi+.05)/(lo+.05); }
for(const [mode,vars] of Object.entries({dark,light})) {
  test(mode+': WPF, updater and WebView palette agree and common text and controls meet AA',()=>{
    const native=host.match(new RegExp('new\\("'+mode+'", new\\(([\\s\\S]*?)\\)\\)'))[1];
    assert.deepEqual([...native.matchAll(/"(#[\dA-F]{6})"/gi)].map(m=>m[1]),names.map(n=>vars[n]));
    assert.equal(vars.accent,'#3B82F6');assert.match(css,new RegExp('color-scheme: '+mode+';'));
    for(const text of ['text','muted','accent-dim','load-high','load-mid']) for(const bg of ['bg','surface','surface-high'])
      assert.ok(contrast(vars[text],vars[bg])>=4.5,text+'/'+bg);
    assert.ok(contrast(vars['on-accent'],vars.accent)>=4.5);
  });
}
test('live mode ignores legacy palette payloads, wins over stale snapshots and survives reload without changing widget route',()=>{
  let url=new URL('https://volt.local/widgets.html?v=x&w=clock&s=large&appearanceMode=light#prefs'),writes=0;
  const event=new Map(), select={};
  const document={documentElement:{dataset:{}},addEventListener:(key,handler)=>event.set(key,handler),getElementById:()=>select};
  const window={get location(){return url;},history:{state:{keep:3},replaceState(state,_,v){assert.deepEqual(state,{keep:3});url=new URL(v);writes++;}}};
  runInNewContext(src('wwwroot/js/theme.js'),{window,document,URL,URLSearchParams});
  const dataset=document.documentElement.dataset, emit=detail=>event.get('themeChanged')({detail});
  assert.equal(dataset.appearanceMode,'light');emit({themeColor:'purple',palette:{background:'url(unsafe)'}});
  assert.equal(dataset.appearanceMode,'light');assert.equal(writes,0);
  emit({appearanceMode:'dark',palette:{background:'url(unsafe)'}});
  assert.equal(select.value,'dark');assert.equal(dataset.appearanceMode,'dark');assert.equal(writes,1);
  window.VoltTheme.snapshot({appearanceMode:'light'});assert.equal(dataset.appearanceMode,'dark');
  emit({appearanceMode:'dark'});emit({appearanceMode:'bogus'});assert.equal(writes,1);
  assert.equal(url.pathname+url.search+url.hash,'/widgets.html?v=x&w=clock&s=large&appearanceMode=dark#prefs');
});

test('an authoritative initial snapshot repairs a stale URL before a later reload', () => {
    let url=new URL('https://volt.local/index.html?appearanceMode=dark#settings');
    const document={documentElement:{dataset:{}}};
    const window={get location(){return url;},history:{state:null,replaceState(_,__,next){url=new URL(next);}}};
    runInNewContext(src('wwwroot/js/theme.js'),{window,document,URL,URLSearchParams});
    window.VoltTheme.snapshot({appearanceMode:'light'});
    assert.equal(url.searchParams.get('appearanceMode'),'light');assert.equal(url.hash,'#settings');
    window.VoltTheme.receive({appearanceMode:'dark'});window.VoltTheme.snapshot({appearanceMode:'light'});
    assert.equal(url.searchParams.get('appearanceMode'),'dark');
});

test('the in-app updater maps its primary-button hover to Hover, not the accent link ink', () => {
  const setup=readFileSync(new URL('../src/VoltManager.Setup/App.xaml.cs',import.meta.url),'utf8');
  assert.match(setup,/if \(args.Mode == SetupMode.Update\)\s*ApplyUpdatePalette/);
  const update=setup.slice(setup.indexOf('private void ApplyUpdatePalette'),setup.indexOf('private static void RedirectUninstallLog'));
  assert.match(update,/Resources\["AccentDimBrush"\]\s*=\s*Brush\(colors\[5\]\)/);
  for (const vars of [dark,light]) assert.ok(contrast(vars['on-accent'],vars['accent-hover'])>=4.5);
});

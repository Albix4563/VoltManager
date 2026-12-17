import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const read = (path) => readFileSync(new URL(path, import.meta.url), 'utf8');

const motion = read('../src/VoltManager/wwwroot/css/motion.css');
const redesign = read('../src/VoltManager/wwwroot/css/redesign.css');
const polish = read('../src/VoltManager/wwwroot/css/polish.css');
const effects = read('../src/VoltManager/wwwroot/css/plancia.css');
const reorg = read('../src/VoltManager/wwwroot/css/ui-reorganization.css');
const app = read('../src/VoltManager/wwwroot/js/app.js');
const power = read('../src/VoltManager/wwwroot/js/power.js');
const powerFeatures = read('../src/VoltManager/wwwroot/css/power-features.css');
const advanced = read('../src/VoltManager/wwwroot/js/advanced.js');
const tour = read('../src/VoltManager/wwwroot/js/tour.feature.js');
const settings = read('../src/VoltManager/wwwroot/js/settings.js');
const widgets = read('../src/VoltManager/wwwroot/css/widgets.css');
const indexHtml = read('../src/VoltManager/wwwroot/index.html');
const widgetsHtml = read('../src/VoltManager/wwwroot/widgets.html');

test('shared motion tokens are loaded by the app and widget surfaces', () => {
  for (const html of [indexHtml, widgetsHtml]) {
    assert.match(html, /css\/motion\.css/);
  }

  const tokens = {
    '--vm-motion-fast': '120ms',
    '--vm-motion-base': '180ms',
    '--vm-motion-sidebar': '240ms',
    '--vm-motion-slow': '220ms',
    '--vm-motion-enter': '200ms',
    '--vm-motion-exit': '140ms',
    '--vm-motion-stagger': '30ms',
    '--vm-ease-standard': 'cubic-bezier(.25,.9,.3,1)',
    '--vm-ease-emphasized': 'cubic-bezier(.22,1,.36,1)',
    '--vm-ease-exit': 'cubic-bezier(.35,0,.25,1)',
  };

  for (const [name, value] of Object.entries(tokens)) {
    assert.ok(motion.includes(`${name}: ${value}`), `${name} should be ${value}`);
  }
});

test('view changes use the relaxed motion tokens and restrained transforms', () => {
  assert.match(redesign, /animation:\s*vmLeave\s+var\(--vm-motion-exit\)\s+var\(--vm-ease-exit\)/);
  assert.match(redesign, /scale\(\.985\)\s+translateY\(-3px\)/);
  assert.doesNotMatch(redesign, /filter:\s*blur\(/);
  assert.match(redesign, /animation:\s*vmEnter\s+var\(--vm-motion-enter\)\s+var\(--vm-ease-emphasized\)/);
  assert.match(redesign, /scale\(1\.008\)/);
  assert.match(redesign, /animation:\s*vmRise\s+var\(--vm-motion-slow\)\s+var\(--vm-ease-emphasized\)/);
  assert.match(redesign, /animation-delay:\s*calc\(var\(--vm-i,\s*0\)\s*\*\s*var\(--vm-motion-stagger\)\)/);
  assert.match(redesign, /translateY\(10px\)/);
});

test('view swapping waits for vmLeave animationend with a safety fallback', () => {
  assert.doesNotMatch(app, /setTimeout\([\s\S]{0,180}?250\)/);
  assert.match(app, /addEventListener\(['"]animationend['"]/);
  assert.match(app, /event\.target\s*!==\s*current/);
  assert.match(app, /event\.animationName\s*!==\s*['"]vmLeave['"]/);
  assert.match(app, /removeEventListener\(['"]animationend['"]/);
  assert.match(app, /setTimeout\([\s\S]{0,220}?vm-motion-exit|setTimeout\([\s\S]{0,220}?200/);
});

test('structural motion is relaxed while click feedback remains faster', () => {
  assert.match(redesign, /transition:\s*width\s+var\(--vm-motion-sidebar\)\s+var\(--vm-ease-emphasized\)/);
  assert.match(redesign, /transition:\s*margin-left\s+var\(--vm-motion-sidebar\)\s+var\(--vm-ease-emphasized\)/);
  assert.match(powerFeatures, /grid-template-rows\s+var\(--vm-motion-base\)/);
  assert.match(powerFeatures, /padding\s+var\(--vm-motion-base\)/);
  assert.match(polish, /transform\s+480ms/);
  assert.match(reorg, /animation:\s*vmReorgViewIn\s+var\(--vm-motion-enter\)/);
  assert.match(reorg, /animation:\s*vmReorgPanelIn\s+var\(--vm-motion-enter\)/);
  assert.match(reorg, /animation-delay:\s*calc\(var\(--vm-motion-stagger\)\s*\*\s*1\)/);
});

test('Plancia disables decorative CSS motion independently of OS and hardware settings', () => {
  assert.match(effects,/body \*, body \*::before, body \*::after\s*\{[^}]*animation:\s*none\s*!important;[^}]*transition:\s*none\s*!important/);
  assert.doesNotMatch(effects,/@keyframes|data-anim="high"|fx-spot/);
});

test('welcome-adjacent toast and tour motion use relaxed timings', () => {
  assert.match(polish, /slideInRight\s+0?\.45s/);
  assert.match(polish, /\.vm-tour-hole[\s\S]*top\s+\.42s[\s\S]*left\s+\.42s/);
  assert.match(polish, /\.vm-tour-pop[\s\S]*opacity\s+\.42s[\s\S]*transform\s+\.42s/);
  assert.match(tour, /TOUR_TRANSITION_SETTLE_MS\s*=\s*680/);
  assert.match(tour, /setTimeout\(\(\) => measureAndPlace\(s\),\s*TOUR_TRANSITION_SETTLE_MS\)/);
});

test('reduced motion disables the newly relaxed onboarding and advanced motion', () => {
  assert.match(polish, /#vm-tour-root\[data-reduce="true"\][\s\S]*transition:none/);
  assert.match(motion, /prefers-reduced-motion:\s*reduce[\s\S]*\.welcome-step[\s\S]*animation:\s*none\s*!important/);
  assert.match(motion, /prefers-reduced-motion:\s*reduce[\s\S]*\.adv-panel\s*>\s*\*[\s\S]*animation:\s*none\s*!important/);
  assert.match(motion, /prefers-reduced-motion:\s*reduce[\s\S]*\.vm-acc-body[\s\S]*transition:\s*none\s*!important/);
  assert.match(motion, /prefers-reduced-motion:\s*reduce[\s\S]*\.startup-switch__knob[\s\S]*transition:\s*none\s*!important/);
  assert.match(motion, /prefers-reduced-motion:\s*reduce[\s\S]*\.startup-card[\s\S]*animation:\s*none\s*!important/);
  assert.match(motion, /prefers-reduced-motion:\s*reduce[\s\S]*\.heavy-app-badge[\s\S]*animation:\s*none\s*!important/);
});

test('remaining micro interactions use shared relaxed timing instead of legacy 150-250ms values', () => {
  assert.doesNotMatch(reorg, /transition:[^;\n]*(?:\.18s|\.22s)/);
  assert.doesNotMatch(advanced, /transition:[^;\n]*(?:\.15s|\.2s|\.22s|\.25s)/);
  assert.match(powerFeatures, /\.adv-panel>\*\{animation:advSlideIn var\(--vm-motion-enter\) var\(--vm-ease-emphasized\) both;\}/);
  assert.match(polish, /\.startup-card__accent[^\n]*var\(--vm-motion-fast\)/);
  assert.match(polish, /\.startup-remove-btn[^\n]*var\(--vm-motion-fast\)/);
  assert.match(powerFeatures, /\.app-profile-icon-btn[^\n]*var\(--vm-motion-fast\)/);
  assert.match(widgets, /\.widget-bar span[\s\S]*transition:\s*width var\(--vm-motion-fast\) var\(--vm-ease-standard\)/);
});

test('sidebar collapse toggles immediately without transitionend locks, timers, or phase classes', () => {
  const sidebarBlock = app.match(/\(function wireSidebarCollapse\(\)[\s\S]*?\}\)\(\);/s)?.[0] || '';
  assert.ok(sidebarBlock, 'wireSidebarCollapse IIFE must exist');
  assert.match(sidebarBlock, /sidebar-collapsed/);
  assert.doesNotMatch(sidebarBlock, /sidebar-expanding|sidebar-collapsing|transitionend|willChange|offsetWidth|btn-sidebar-expand|setTimeout|setInterval/);
  assert.doesNotMatch(redesign, /sidebar-expanding|sidebar-collapsing|btn-sidebar-expand|side-nav-expand-btn|vmSidebarControlIn/);
  assert.match(redesign, /\.side-nav\s+\.nav-item\s*\{[\s\S]*width\s+var\(--vm-motion-sidebar\)/);
  assert.match(redesign, /body\.sidebar-collapsed\s+\.side-nav\s+\.nav-item\s+span:not\(\.material-symbols-outlined\)\s*\{[^}]*opacity:\s*0/);
  const sidebarSection = redesign.slice(
    redesign.indexOf('/* ---------- 5. Collapsible sidebar'),
    redesign.indexOf('@media (max-width: 900px)'));
  assert.doesNotMatch(sidebarSection, /translateX\(/);
  assert.doesNotMatch(sidebarSection, /transition-delay:/);
});

test('single sidebar toggle cross-fades two static glyphs via opacity only', () => {
  const sidebarBlock = app.match(/\(function wireSidebarCollapse\(\)[\s\S]*?\}\)\(\);/s)?.[0] || '';
  assert.ok(sidebarBlock);
  assert.doesNotMatch(sidebarBlock, /textContent\s*=/);
  assert.doesNotMatch(indexHtml, /id="btn-sidebar-expand"/);
  const toggleMarkup = indexHtml.match(/<button[^>]*id="btn-sidebar-toggle"[^>]*>[\s\S]*?<\/button>/)?.[0] || '';
  assert.ok(toggleMarkup, '#btn-sidebar-toggle must exist in index.html');
  assert.doesNotMatch(toggleMarkup, /hover:scale/);
  assert.match(toggleMarkup, /aria-expanded="true"/);
  assert.match(toggleMarkup, /aria-controls="side-nav"/);
  assert.match(toggleMarkup, /side-nav__toggle-glyph--collapse[^>]*aria-hidden="true"[^>]*>left_panel_close<\/span>/);
  assert.match(toggleMarkup, /side-nav__toggle-glyph--expand[^>]*aria-hidden="true"[^>]*>left_panel_open<\/span>/);

  const glyphRule = redesign.match(/\.side-nav__toggle-glyph\s*\{[^}]*\}/)?.[0] || '';
  assert.match(glyphRule, /grid-area:\s*1\s*\/\s*1;/);
  assert.match(glyphRule, /transition:\s*opacity\s+var\(--vm-motion-sidebar\)\s+var\(--vm-ease-standard\);/);
  assert.doesNotMatch(glyphRule, /transform|scale|rotate|translate/);
  assert.match(redesign, /\.side-nav__toggle-glyph--collapse\s*\{[^}]*opacity:\s*1;/);
  assert.match(redesign, /\.side-nav__toggle-glyph--expand\s*\{[^}]*opacity:\s*0;/);
  assert.match(redesign, /body\.sidebar-collapsed\s+\.side-nav__toggle-glyph--collapse\s*\{[^}]*opacity:\s*0;/);
  assert.match(redesign, /body\.sidebar-collapsed\s+\.side-nav__toggle-glyph--expand\s*\{[^}]*opacity:\s*1;/);

  const reduced = redesign.slice(redesign.indexOf('@media (prefers-reduced-motion: reduce)'));
  assert.match(reduced, /\.side-nav__toggle[\s\S]*\.side-nav__toggle-glyph[\s\S]*transition:\s*none\s*!important/);
});

test('navigation and card polish use compositor-friendly restrained feedback', () => {
  const row = polish.match(/(?:^|\n)\.nav-item\s*\{([^}]*)\}/)?.[1] || '';
  const rowTransition = row.match(/transition:\s*([^;]+);/)?.[1] || '';
  assert.match(rowTransition, /^transform\b/);
  assert.doesNotMatch(rowTransition, /\b(?:all|background(?:-color)?|color|border-color)(?=\s|,|$)/);
  assert.match(polish, /@media \(prefers-reduced-motion: no-preference\)\s*\{\s*\.side-nav \.nav-item::before\s*\{[^}]*transition:\s*opacity\b/);
  assert.match(polish, /\.side-nav \.nav-item:not\(\.text-secondary-container\):hover::before\s*\{[^}]*opacity:\s*1;/);
  assert.match(polish, /\.nav-item:hover\s*\{[^}]*translateX\(2px\)/s);
  assert.match(polish, /\.nav-item\.text-secondary-container\s*\{[^}]*border-color/s);
  assert.match(polish, /\.glass-card[^\{]*\{[^}]*linear-gradient/s);
  assert.match(polish, /\.glass-card:not\(\.fx-metric\):hover\s*\{[^}]*translateY\(-1px\)/s);
  assert.match(polish, /\.btn-primary:active[\s\S]*scale\(\.98\)/s);
  assert.match(reorg, /\.vm-divider\s*\{[^}]*linear-gradient/s);
});

test('scrolling does not arm a halo, force layout or promote a decorative compositor layer', () => {
  const script = read('../src/VoltManager/wwwroot/js/effects.js');
  assert.match(polish,/scrollbar-gutter:\s*stable/);
  assert.doesNotMatch(script,/pointermove|pointerleave|addEventListener|requestAnimationFrame|getBoundingClientRect|offsetWidth|will-change/);
});

test('entrance keyframes release transform layers once settled', () => {
  const effectsJs = read('../src/VoltManager/wwwroot/js/effects.js');
  assert.match(redesign, /@keyframes\s+vmRiseHigh\s*\{[\s\S]*to\s*\{[^}]*transform:\s*none/);
  assert.match(reorg, /@keyframes\s+vmReorgViewIn\s*\{[\s\S]*to\s*\{[^}]*transform:\s*none/);
  assert.match(reorg, /@keyframes\s+vmReorgPanelIn\s*\{[\s\S]*to\s*\{[^}]*transform:\s*none/);
  assert.match(reorg, /@keyframes\s+vmReorgGroupIn\s*\{[\s\S]*to\s*\{[^}]*transform:\s*none/);
  assert.match(polish, /@keyframes\s+startupCardIn\{from\{[^}]*\}to\{opacity:1;transform:none\}\}/);
  assert.match(powerFeatures, /@keyframes\s+advSlideIn\{from\{[^}]*\}to\{opacity:1;transform:none\}\}/);
  assert.match(effectsJs, /if\s*\(el\.textContent\s*!==\s*text\)\s*el\.textContent\s*=\s*text/);
});

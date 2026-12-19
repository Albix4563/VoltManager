// Inspect laid-out controls, including those below the fold. Vertical page scrolling
// is expected; horizontal clipping or two overlapping independent controls is not.
root => {
    const shown = e => e.checkVisibility({opacityProperty:true,visibilityProperty:true}) && e.getClientRects().length;
    const id = e => e.id || e.getAttribute('aria-label') || e.getAttribute('title') ||
        Object.entries(e.dataset).slice(0,2).map(([k,v])=>k+':'+v).join('/') || e.textContent.trim().slice(0,45);
    const controls = [...root.querySelectorAll('button, input:not([type=hidden]), select, summary, [role=switch]')]
        .filter(e=>shown(e) && getComputedStyle(e).pointerEvents!=='none' && !e.closest('[aria-hidden=true]'));
    const clipped = [], overlaps = [];
    for (const [i,e] of controls.entries()) {
        const box=e.getBoundingClientRect();
        for (const f of controls.slice(i+1)) {
            if (e.contains(f)||f.contains(e)) continue;
            const other=f.getBoundingClientRect(),width=Math.min(box.right,other.right)-Math.max(box.left,other.left),
                height=Math.min(box.bottom,other.bottom)-Math.max(box.top,other.top);
            if (width>2 && height>2) overlaps.push([id(e),id(f),Math.round(width),Math.round(height)]);
        }
        if (!e.matches('button, summary, [role=switch]')) continue; // closed native selects have a UA-rendered option
        const walker=document.createTreeWalker(e,NodeFilter.SHOW_TEXT);
        while(walker.nextNode()) {
            const t=walker.currentNode,n=t.parentElement;
            if (!t.textContent.trim() || !shown(n) || n.closest('[aria-hidden=true],.sr-only,.material-symbols-outlined,svg,option')) continue;
            let left=0,right=innerWidth;
            for(let a=n;a;a=a.parentElement){const s=getComputedStyle(a);if(/auto|scroll|hidden|clip/.test(s.overflowX)||/\b(?:paint|strict|content)\b/.test(s.contain)){
                const b=a.getBoundingClientRect();left=Math.max(left,b.left+a.clientLeft);right=Math.min(right,b.left+a.clientLeft+a.clientWidth);
            }}
            // Even overflow:visible cannot make a button's label belonging to a neighbour usable.
            const range=document.createRange();range.selectNodeContents(t);
            const spill=Math.max(0,...[...range.getClientRects()].filter(b=>b.height&&b.width)
                .map(b=>Math.max(left-b.left,b.right-right,box.left-b.left,b.right-box.right)));
            if(spill>1.5)clipped.push([id(e),t.textContent.trim(),Math.round(spill*10)/10]);
        }
    }
    return {checked:controls.length,clipped,overlaps};
}

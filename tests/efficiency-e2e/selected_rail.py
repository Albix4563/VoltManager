"""Real mouse/keyboard checks for the two power-related horizontal tab strips."""
import argparse
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from dashboard import open_context, route, wait


def geometry(tab):
    return tab.evaluate("""b => {
        const rail=b.parentElement, r=rail.getBoundingClientRect(), box=b.getBoundingClientRect(),
            left=r.left+rail.clientLeft, right=left+rail.clientWidth, range=document.createRange();
        range.selectNodeContents(b.lastElementChild);
        const text=range.getBoundingClientRect(), main=document.getElementById('main-content');
        return {clip:Math.max(0,left-text.left,text.right-right), scroll:rail.scrollLeft,
                pageY:window.scrollY,main:main.scrollTop, pageX:window.scrollX, mainX:main.scrollLeft,
                over:rail.scrollWidth-rail.clientWidth,
                edgeX:Math.min(right-2,box.right-2),startX:Math.max(left,box.left),
                y:box.top+box.height/2};
    }""")


def actual_selection(page, group, last):
    page.locator(f'#nav-list .nav-item[data-view="{group}"]').click()
    tab = page.locator(f'#vm-tab-{group}-{last}')
    first = page.locator(f'[data-vm-subnav="{group}"] [role=tab]').first
    tab.evaluate('e=>e.parentElement.scrollLeft=0')
    before = geometry(tab)
    # Click the visible sliver, not locator.click(), which would scroll first and mask the defect.
    if before['edgeX'] > before['startX']:
        page.mouse.click(before['edgeX'],before['y'])
    else:
        first.focus(); page.keyboard.press('End')
    expect(tab).to_be_focused()
    expect(tab).to_have_attribute('aria-selected','true')
    after = geometry(tab)
    assert after['clip'] <= 1, (group,last,'selected text still cut off',before,after)
    assert (after['pageY'],after['main']) == (before['pageY'],before['main'])
    page.keyboard.press('Home')
    expect(first).to_be_focused()
    assert geometry(first)['clip'] <= 1
    page.keyboard.press('End')
    expect(tab).to_be_focused()
    assert geometry(tab)['clip'] <= 1
    # Return to a remembered selection whose scroll position no longer exposes it.
    tab.evaluate('e=>e.parentElement.scrollLeft=0')
    page.locator('#nav-list .nav-item[data-view=overview]').click()
    page.locator(f'#nav-list .nav-item[data-view="{group}"]').click()
    assert geometry(tab)['clip'] <= 1
    # Tab may focus an already selected tab after the person scrolled the rail away.
    button = page.locator(f'#nav-list .nav-item[data-view="{group}"]')
    button.focus()
    tab.evaluate('e=>e.parentElement.scrollLeft=0')
    tab.evaluate('e=>e.focus({preventScroll:true})')
    assert geometry(tab)['clip'] <= 1
    return round(before['clip'],1),round(after['clip'],1)


def reflow_selection(page, group, last, field):
    def resize(width, height):
        page.set_viewport_size({'width':width, 'height':height})
        # Inspect only after Chromium has delivered resize and its coalesced layout frame.
        page.evaluate('() => new Promise(ok => requestAnimationFrame(() => requestAnimationFrame(ok)))')

    resize(1440,900)
    route(page,group)
    route(page,group,last)
    tab=page.locator(f'#vm-tab-{group}-{last}')
    control=page.locator(field)
    expect(control).to_be_visible()
    control.focus()
    toggle=page.locator('#btn-sidebar-toggle')
    expect(toggle).to_have_attribute('aria-expanded','true')
    # Advanced is tall enough to leave the tab strip above the fold: revealing
    # it with scrollIntoView would also move the content the person is editing.
    page.locator('#main-content').evaluate('e=>e.scrollTop=210')
    wide=geometry(tab)
    assert wide['clip'] <= 1 and (group!='power-plans' or wide['main']>0), wide
    resize(1000,620)
    narrow=geometry(tab)
    expect(control).to_be_focused()
    toggle.click()
    expect(toggle).to_have_attribute('aria-expanded','false')
    collapsed=geometry(tab)
    toggle.click()
    expect(toggle).to_have_attribute('aria-expanded','true')
    expanded=geometry(tab)
    expect(toggle).to_be_focused()
    expect(tab).to_have_attribute('aria-selected','true')
    states=(narrow,collapsed,expanded)
    assert all(state[key]==wide[key] for state in states for key in ('pageX','pageY','mainX','main')), (wide,states)
    clips=[round(state['clip'],1) for state in states]
    assert max(clips)<=1, (group,last,'clipped text after resize/collapse/expand',clips)
    return clips


def run(browser, wwwroot):
    for lang in ('it','es','en'):
        for width in (1000,1100):
            for motion in ('no-preference','reduce'):
                ctx,page,errors = open_context(browser,wwwroot,False,width,620,lang=lang)
                try:
                    page.emulate_media(reduced_motion=motion)
                    page.goto('https://app.local/index.html');wait(page,'window.__voltUiReorganizationLoaded')
                    page.evaluate('document.fonts.ready')
                    cases = [actual_selection(page,'automations','scheduled'),actual_selection(page,'power-plans','advanced')]
                    print(lang,width,motion,'text clipped before/after',cases)
                    if width==1000:
                        resized=[reflow_selection(page,'automations','scheduled','#scheduled-power-action'),
                                 reflow_selection(page,'power-plans','advanced','#adv-plan-select')]
                        print(lang,motion,'text clipped after resize/collapse/expand',resized)
                    assert not errors,errors
                finally:
                    ctx.close()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root',type=Path,default=Path(__file__).resolve().parents[2]/'src/VoltManager/wwwroot')
    parser.add_argument('--chromium')
    args=parser.parse_args()
    with sync_playwright() as pw,pw.chromium.launch(executable_path=args.chromium) as browser:
        run(browser,args.root.resolve())
